using System.Data;
using System.Text.Json;
using AiBot.Application;
using AiBot.Domain;
using AiBot.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging.Abstractions;

namespace AiBot.Tests;

internal sealed class MailEvaluationBackend : IDisposable
{
    private readonly HttpClient http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(190) };
    private Func<MailLabeledCase, MailAnalysis, Task<MailAnalysis>> apply = (_, a) => Task.FromResult(a);
    private Func<MailLabeledCase, MailAnalysis, Task<MailAnalysis>> parse = (_, a) => Task.FromResult(a);
    public string Path { get; private set; } = "native";
    public MailRuleSnapshot? Rules { get; private set; }
    public Task<MailAnalysis> ApplyAsync(MailLabeledCase item, MailAnalysis analysis) => apply(item, analysis);
    public Task<MailAnalysis> ParseAsync(MailLabeledCase item, MailAnalysis analysis) => parse(item, analysis);
    public void Dispose() => http.Dispose();

    public static async Task<MailEvaluationBackend> CreateAsync(string path, MailRuleSnapshot? rules, string? originalsPath = null, bool includeContext = false)
    {
        if (path is not ("native" or "local" or "selected" or "python")) throw new ArgumentException("评测路径必须为native、local、selected或python；不可用路径不能冒充原生路径成绩。");
        var backend = new MailEvaluationBackend { Path = path, Rules = rules };
        try
        {
            if (path == "native") return backend;
            using var config = JsonDocument.Parse(await File.ReadAllTextAsync("src/AiBot.Web/appsettings.Local.json"));
            if (path is "local" or "python")
            {
                var options = config.RootElement.TryGetProperty("MailSorting", out var section)
                    ? JsonSerializer.Deserialize<MailSortingOptions>(section.GetRawText(), MailDatasetTools.Json) ?? new() : new MailSortingOptions();
                if (path == "python")
                {
                    if (!File.Exists(options.PythonExecutable) || !Directory.Exists(options.PythonParserDirectory)) throw new ArgumentException("Python或旧解析器不存在，此路径未测。");
                    if (originalsPath is null) throw new ArgumentException("Python路径需要--mail-originals提供ID到原始EML路径的JSON映射，不伪造附件或原件。");
                    var originals = JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllTextAsync(originalsPath), MailDatasetTools.Json)
                        ?? throw new ArgumentException("原件映射无效。");
                    var parser = new LegacyMailAnalyzer(Options.Create(options), NullLogger<LegacyMailAnalyzer>.Instance);
                    backend.parse = async (item, analysis) => {
                        if (!originals.TryGetValue(item.Id, out var file)) throw new ArgumentException("缺少样本原件：" + item.Id);
                        var raw = await File.ReadAllBytesAsync(System.IO.Path.GetFullPath(file, System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(originalsPath))!));
                        var mime = MailMessageReader.Read(raw);
                        var previews = MailMessageReader.Previews(mime);
                        if (MailMessageReader.Trim(mime.Subject, 1000) != item.Subject || MailMessageReader.Body(mime) != item.Body ||
                            !previews.SequenceEqual(item.Attachments ?? [])) throw new ArgumentException("原件与冻结文本/附件不一致：" + item.Id);
                        var parsed = await parser.AnalyzeAsync(raw, analysis, null, default, null, rules, allowOllama: false);
                        if (parsed is null) throw new ArgumentException("Python解析失败，此路径未测：" + item.Id);
                        return MailParserMerge.Apply(analysis, parsed);
                    };
                    return backend;
                }
                if (string.IsNullOrWhiteSpace(options.OllamaModel)) throw new ArgumentException("本地邮件模型未配置，此路径未测。");
                var client = new MailModelSuggestions(backend.http, Options.Create(options));
                backend.apply = (item, analysis) => {
                    var prepared = analysis with { OrderContext = includeContext ? item.ConfirmedContext : [] };
                    return client.SuggestAsync(Mail(item, prepared), prepared, null, default);
                };
                return backend;
            }
            var connection = config.RootElement.GetProperty("ConnectionStrings").GetProperty("Postgres").GetString()!;
            await using var db = new BotDbContext(new DbContextOptionsBuilder<BotDbContext>().UseNpgsql(connection).Options);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead);
            await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY");
            if (backend.Rules is null)
            {
                var json = await db.Database.SqlQueryRaw<string>("SELECT settings::text AS \"Value\" FROM ai_bot.mail_rule_settings WHERE id=1").SingleOrDefaultAsync();
                backend.Rules = json is null ? null : JsonSerializer.Deserialize<MailRuleSnapshot>(json, MailDatasetTools.Json);
            }
            var modelId = backend.Rules?.RecognitionModelId ?? throw new ArgumentException("尚未选择邮件识别模型，此路径未测。");
            var model = await new AutomationRepository(db).ModelByIdAsync(modelId, default);
            if (model is null || !model.Enabled || string.IsNullOrWhiteSpace(model.ProtectedApiKey)) throw new ArgumentException("邮件识别模型不可用，此路径未测。");
            await transaction.CommitAsync();
            var provider = DataProtectionProvider.Create(new DirectoryInfo(System.IO.Path.GetFullPath("src/AiBot.Web/App_Data/keys")),
                b => b.SetApplicationName("Li.AiBot").DisableAutomaticKeyGeneration());
            var secrets = new SecretProtector(provider);
            _ = secrets.Unprotect(model.ProtectedApiKey); // Fail before evaluating if the current process cannot decrypt.
            var mailOptions = config.RootElement.TryGetProperty("MailSorting", out var mailSection)
                ? JsonSerializer.Deserialize<MailSortingOptions>(mailSection.GetRawText(), MailDatasetTools.Json) ?? new() : new MailSortingOptions();
            var completion = new MailCompletionClient(backend.http, secrets, Options.Create(mailOptions));
            backend.apply = (item, analysis) => {
                var prepared = analysis with { OrderContext = includeContext ? item.ConfirmedContext : [] };
                return ConfiguredMailModel.SuggestWithClientAsync(model, completion, Mail(item, prepared), prepared, null, default);
            };
            return backend;
        }
        catch { backend.Dispose(); throw; }
    }

    private static SortedMail Mail(MailLabeledCase item, MailAnalysis analysis) =>
        new(Guid.Empty, item.Id, item.Subject, "", "offline-evaluation", DateTimeOffset.UnixEpoch, 0, analysis, null);
}
