using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AiBot.Application;
using AiBot.Domain;
using Microsoft.Extensions.Options;

namespace AiBot.Infrastructure;

// Mail has a separate call budget and protocol parser; robot request settings stay unchanged.
public sealed class MailCompletionClient(HttpClient http, ISecretProtector secrets, IOptions<MailSortingOptions> options) : IMailAiCompletionClient
{
    public async Task<string> CompleteMailAsync(AiModelEndpoint model, string prompt, string data, CancellationToken ct)
    {
        try { return await SendAsync(model, prompt, data, ct); }
        catch (MailOutputLimitException)
        {
            // One bounded retry requests a smaller answer; never accept a truncated first answer.
            try
            {
                var reply = await SendAsync(model, prompt + "\n本次使用精简结果：根fields最多8项；多票每段最多3项，仅保留订单编号、毛重、体积。quote必须短且完整含value。不要输出其他字段、解释、空项或重复信息。", data, ct);
                var document = System.Text.Json.Nodes.JsonNode.Parse(reply) as System.Text.Json.Nodes.JsonObject
                    ?? throw new AiCompletionException("邮件精简重试未返回JSON对象。");
                document["_mailCompactRetry"] = true;
                return document.ToJsonString();
            }
            catch (MailOutputLimitException) { throw new AiCompletionException("邮件模型精简重试仍达到输出上限，未采纳不完整结果。"); }
            catch (JsonException) { throw new AiCompletionException("邮件精简重试输出无效。"); }
        }
    }

    private async Task<string> SendAsync(AiModelEndpoint model, string prompt, string data, CancellationToken ct)
    {
        var seconds = Math.Clamp(options.Value.ModelTimeoutSeconds, 5, 180);
        var tokens = Math.Clamp(options.Value.ModelMaxOutputTokens, 512, 8192);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        using var request = new HttpRequestMessage(HttpMethod.Post, model.Endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secrets.Unprotect(model.ProtectedApiKey));
        request.Content = model.ApiStyle == "responses"
            ? JsonContent.Create(new { model = model.ModelId, instructions = prompt, input = data, max_output_tokens = tokens, store = false })
            : JsonContent.Create(new { model = model.ModelId, messages = new[] { new ChatTurn("system", prompt), new ChatTurn("user", data) }, max_tokens = tokens, stream = false });
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode) throw new AiCompletionException($"邮件接口返回HTTP {(int)response.StatusCode}。");
            await response.Content.LoadIntoBufferAsync(1024 * 1024, timeout.Token);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            var root = json.RootElement;
            if (model.ApiStyle == "responses")
            {
                if (root.TryGetProperty("status", out var status) && status.GetString() != "completed")
                {
                    var limited = root.TryGetProperty("incomplete_details", out var details) && details.ValueKind == JsonValueKind.Object &&
                        details.TryGetProperty("reason", out var reason) && reason.ValueKind == JsonValueKind.String && reason.GetString() == "max_output_tokens";
                    if (limited) throw new MailOutputLimitException();
                    throw new AiCompletionException("邮件模型生成未完成，未采纳不完整结果。");
                }
                if (root.TryGetProperty("output", out var output) && output.ValueKind == JsonValueKind.Array)
                {
                    var texts = output.EnumerateArray().Where(x => x.TryGetProperty("type", out var type) && type.GetString() == "message" && x.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.Array)
                        .SelectMany(x => x.GetProperty("content").EnumerateArray()).Where(x => x.TryGetProperty("type", out var type) && type.GetString() == "output_text" && x.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                        .Select(x => x.GetProperty("text").GetString());
                    var result = string.Join("\n", texts);
                    if (!string.IsNullOrWhiteSpace(result)) return result;
                }
            }
            else if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
            {
                var choice = choices[0];
                if (choice.TryGetProperty("finish_reason", out var finish) && finish.GetString() is "length") throw new MailOutputLimitException();
                if (choice.TryGetProperty("finish_reason", out finish) && finish.GetString() is "content_filter") throw new AiCompletionException("邮件模型输出被过滤。");
                if (choice.TryGetProperty("message", out var message) && message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(content.GetString())) return content.GetString()!;
            }
            throw new AiCompletionException("邮件模型未返回有效文本。");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeout.IsCancellationRequested)
        { throw new AiCompletionException($"邮件模型超过{seconds}秒超时。"); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException)
        { throw new AiCompletionException("邮件接口连接或响应格式异常。"); }
    }

    private sealed class MailOutputLimitException : Exception;
}
