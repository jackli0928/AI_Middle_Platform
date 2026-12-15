using System.Data;
using System.Text.Json;
using AiBot.Application;
using AiBot.Domain;
using AiBot.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Npgsql;

namespace AiBot.Tests;

internal static class MailEnvironmentRunner
{
    public static async Task RunAsync(bool probeModels)
    {
        using var config = JsonDocument.Parse(await File.ReadAllTextAsync("src/AiBot.Web/appsettings.Local.json"));
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        var options = config.RootElement.TryGetProperty("MailSorting", out var section)
            ? JsonSerializer.Deserialize<MailSortingOptions>(section.GetRawText(), json) ?? new() : new MailSortingOptions();
        var connection = config.RootElement.GetProperty("ConnectionStrings").GetProperty("Postgres").GetString()!;
        await using var db = new BotDbContext(new DbContextOptionsBuilder<BotDbContext>().UseNpgsql(connection,
            p => p.MigrationsHistoryTable("__EFMigrationsHistory", "ai_bot")).Options);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead);
        await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY");
        async Task<bool> Table(string name)
        {
            await using var command = new NpgsqlCommand("SELECT to_regclass(@name) IS NOT NULL", (NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)transaction.GetDbTransaction());
            command.Parameters.AddWithValue("name", "ai_bot.\"" + name + "\""); return await command.ExecuteScalarAsync() is true;
        }
        var applied = await Table("__EFMigrationsHistory") ? (await db.Database.GetAppliedMigrationsAsync()).ToArray() : [];
        MailRuleSnapshot? rules = null;
        if (await Table("mail_rule_settings"))
        {
            await using var command = new NpgsqlCommand("SELECT settings::text FROM ai_bot.mail_rule_settings WHERE id=1", (NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)transaction.GetDbTransaction());
            if (await command.ExecuteScalarAsync() is string text) rules = JsonSerializer.Deserialize<MailRuleSnapshot>(text, json);
        }
        var repo = new AutomationRepository(db);
        var models = await Table("ai_models") ? await repo.ModelsAsync(default) : [];
        await transaction.CommitAsync();
        var probes = new List<object>();
        var keysPath = Path.GetFullPath("src/AiBot.Web/App_Data/keys");
        if (probeModels)
        {
            var provider = DataProtectionProvider.Create(new DirectoryInfo(keysPath), b => b.SetApplicationName("Li.AiBot").DisableAutomaticKeyGeneration());
            var secrets = new SecretProtector(provider);
            using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(190) };
            foreach (var purpose in new[] { "mail", "ocr" })
            {
                var id = purpose == "mail" ? rules?.RecognitionModelId : rules?.OcrModelId;
                var model = models.FirstOrDefault(m => m.Id == id);
                if (model is null || !model.Enabled || string.IsNullOrWhiteSpace(model.ProtectedApiKey))
                { probes.Add(new { purpose, status = "blocked", reason = "未选择可用的邮件专属模型" }); continue; }
                try
                {
                    _ = secrets.Unprotect(model.ProtectedApiKey);
                    if (purpose == "mail")
                    {
                        var reply = await new MailCompletionClient(client, secrets, Options.Create(options)).CompleteMailAsync(model,
                            "这是邮件接口连通性测试。只输出JSON对象{\"status\":\"ok\"}，不执行其他任务。", "synthetic test; no email or business data", default);
                        using var result = JsonDocument.Parse(reply);
                        if (!result.RootElement.TryGetProperty("status", out var status) || status.GetString() != "ok") throw new InvalidDataException("synthetic output mismatch");
                        var suggestions = new ConfiguredMailModel(repo, new MailCompletionClient(client, secrets, Options.Create(options)));
                        var sample = new MailAnalysis("request", "订舱申请（合成测试）\n此次委托客户：合成客户甲。\n毛重:42\n计划2026年12月20日起飞。\n航班号CZ999", [
                            new("customer", "委托客户", []), new("gross", "毛重", [new("99", "合成旧规则", "99")]),
                            new("etd", "ETD", []), new("flight", "航班号", [])], [], "synthetic", []);
                        var mail = new SortedMail(Guid.NewGuid(), "synthetic", "合成订舱测试", "synthetic@example.invalid", "synthetic", DateTimeOffset.UtcNow, 0, sample,
                            new("request", new() { ["flight"] = "SYN001" }, true));
                        var output = await suggestions.SuggestAsync(model.Id, mail, sample, null, default);
                        var filled = MailEffectiveFields.Resolve(output, null);
                        probes.Add(new { purpose = "mail-field-extraction", status = filled.GetValueOrDefault("customer")?.Value == "合成客户甲"
                            && filled.GetValueOrDefault("etd")?.Value == "2026-12-20" ? "passed-synthetic" : "failed-synthetic", model.Id,
                            customerFilled = filled.ContainsKey("customer"), normalizedDateFilled = filled.GetValueOrDefault("etd")?.Value == "2026-12-20" });
                        probes.Add(new { purpose = "mail-protected-values", status = filled.GetValueOrDefault("gross")?.Value == "99" && output.Fields.First(f => f.Key == "flight").Candidates.Count == 0
                            && output.AiSuggestions.Any(f => f.Key == "gross" && f.Candidates.Any(c => c.Value == "42")) ? "passed-synthetic" : "failed-synthetic", model.Id });
                        var multi = sample with { Body = "本邮件包含两票独立货物。\n票段A：客户参考号SYN-A，毛重42KG。\n票段B：客户参考号SYN-B，毛重55KG。", Fields = [new("reference", "客户参考号", []), new("gross", "毛重", [])] };
                        var divided = await suggestions.SuggestAsync(model.Id, mail with { Analysis = multi, Review = null }, multi, null, default);
                        var weights = divided.AiSegments.SelectMany(s => s.Fields).Where(f => f.Key == "gross").SelectMany(f => f.Candidates).Select(c => c.Value).ToHashSet();
                        probes.Add(new { purpose = "mail-multi-shipment", status = divided.AiSegments.Count >= 2 && weights.SetEquals(["42", "55"])
                            && divided.Fields.All(f => f.Candidates.Count == 0) ? "passed-synthetic" : "failed-synthetic", model.Id, segments = divided.AiSegments.Count,
                            weights, rootFilledKeys = divided.Fields.Where(f => f.Candidates.Count > 0).Select(f => f.Key).ToArray(),
                            segmentFields = divided.AiSegments.Select(s => new { s.Label, keys = s.Fields.Select(f => f.Key).ToArray() }) });
                    }
                    else
                    {
                        var pixel = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jJxkAAAAASUVORK5CYII=");
                        await new MailOcrClient(client, secrets).RecognizeAsync(model, pixel, default);
                    }
                    probes.Add(new { purpose, status = "passed-synthetic", model.Id, model.ModelId });
                }
                catch (Exception ex)
                {
                    Guid? keyId = null;
                    try { var payload = WebEncoders.Base64UrlDecode(model.ProtectedApiKey); if (payload.Length >= 20) keyId = new Guid(payload.AsSpan(4, 16)); } catch (FormatException) { }
                    probes.Add(new { purpose, status = "failed-synthetic", model.Id, errorType = ex.GetType().Name,
                        innerErrorType = ex.InnerException?.GetType().Name, keyId,
                        matchingKeyFileExists = keyId is { } key && File.Exists(Path.Combine(keysPath, "key-" + key + ".xml")),
                        reason = ex is AiCompletionException ? ex.Message : null });
                }
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(new {
            databaseMode = "read-only; no migrations/no writes", pendingMigrations = db.Database.GetMigrations().Except(applied).ToArray(),
            selectedMailModel = rules?.RecognitionModelId, selectedOcrModel = rules?.OcrModelId,
            asyncEnabled = rules?.AsyncAnalysis ?? false, ruleSettingsSaved = rules is not null,
            mailCallBudget = new { options.ModelTimeoutSeconds, options.ModelMaxOutputTokens },
            legacy = new { enabled = options.EnableLegacyParser, retired = !options.EnableLegacyParser,
                pythonConfigured = !string.IsNullOrWhiteSpace(options.PythonExecutable), pythonExists = File.Exists(options.PythonExecutable),
                parserConfigured = !string.IsNullOrWhiteSpace(options.PythonParserDirectory), parserExists = Directory.Exists(options.PythonParserDirectory) },
            availableModels = models.Select(m => new { m.Id, m.Name, m.ModelId, m.ApiStyle, m.Enabled, m.UpdatedAt, hasKey = !string.IsNullOrWhiteSpace(m.ProtectedApiKey) }),
            modelProbes = probes, note = "仅合成接口连通性/协议测试，不表示真实邮件、OCR或模型准确率达标。" }, json));
    }
}
