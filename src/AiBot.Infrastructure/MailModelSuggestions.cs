using System.Net.Http.Json;
using System.Text.Json;
using AiBot.Application;
using AiBot.Domain;
using Microsoft.Extensions.Options;

namespace AiBot.Infrastructure;

public sealed class MailModelSuggestions(HttpClient http, IOptions<MailSortingOptions> options)
{
    public Task<MailAnalysis> SuggestAsync(string subject, MailAnalysis analysis, string? fixedCategory, CancellationToken ct) =>
        SuggestAsync(new SortedMail(Guid.Empty, "local", subject, "", "local", DateTimeOffset.UtcNow, 0, analysis, null), analysis, fixedCategory, ct);

    public async Task<MailAnalysis> SuggestAsync(SortedMail mail, MailAnalysis analysis, string? fixedCategory, CancellationToken ct)
    {
        var name = options.Value.OllamaModel.Trim();
        if (name.Length == 0) return analysis;
        var endpoint = new AiModelEndpoint();
        endpoint.Update("本地邮件模型", "Ollama", "http://127.0.0.1:11434/api/chat", name, "chat", null, false, 15, 4096);
        var result = await ConfiguredMailModel.SuggestWithClientAsync(endpoint, new LocalClient(http), mail, analysis, fixedCategory, ct);
        return result with { RecognitionModelId = null, ModelConfigUpdatedAt = null, PipelineStages = result.PipelineStages.Append("local-mail-model").ToArray() };
    }

    private sealed class LocalClient(HttpClient http) : IMailAiCompletionClient
    {
        public async Task<string> CompleteMailAsync(AiModelEndpoint model, string prompt, string data, CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(model.TimeoutSeconds));
            try
            {
                using var response = await http.PostAsJsonAsync(model.Endpoint, new {
                    model = model.ModelId, stream = false, format = "json",
                    messages = new[] { new { role = "system", content = prompt }, new { role = "user", content = data } }
                }, timeout.Token);
                response.EnsureSuccessStatusCode();
                await response.Content.LoadIntoBufferAsync(512 * 1024, timeout.Token);
                using var envelope = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
                return envelope.RootElement.GetProperty("message").GetProperty("content").GetString() ?? throw new JsonException();
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or KeyNotFoundException or InvalidOperationException)
            { throw new AiCompletionException("本地邮件模型不可用或响应无效。"); }
        }
    }
}
