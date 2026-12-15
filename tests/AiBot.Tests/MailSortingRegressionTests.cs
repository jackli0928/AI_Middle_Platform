using System.Text.Json;
using AiBot.Application;
using AiBot.Domain;
using AiBot.Web.Models;
using AiBot.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Microsoft.Extensions.Options;
using System.Text;

namespace AiBot.Tests;

internal static class MailSortingRegressionTests
{
    public static async Task RunDatabaseAsync(Action<bool, string> check)
    {
        // This runner only migrates a fresh disposable database, never the configured application database.
        using var config = JsonDocument.Parse(await File.ReadAllTextAsync("src/AiBot.Web/appsettings.Local.json"));
        var settings = new NpgsqlConnectionStringBuilder(config.RootElement.GetProperty("ConnectionStrings").GetProperty("Postgres").GetString()!)
            { Database = "postgres", Pooling = false };
        await using var admin = new NpgsqlConnection(settings.ConnectionString);
        await admin.OpenAsync();
        var name = "aibot_mail_verify_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", admin)) await create.ExecuteNonQueryAsync();
        try
        {
            settings.Database = name;
            var options = new DbContextOptionsBuilder<BotDbContext>().UseNpgsql(settings.ConnectionString,
                p => p.MigrationsHistoryTable("__EFMigrationsHistory", "ai_bot")).Options;
            await using var db = new BotDbContext(options);
            await db.Database.MigrateAsync();
            await MailSortingTests.RunPostgresAsync(db, options, check);
            await CheckSelectedModelAsync(db, check);
            await MailOrderTests.RunDatabaseAsync(db, options, check);
            await MailJobTests.RunAsync(db, options, check);
            await MailAdvancedTests.RunAsync(db, check);
            await MailPollerTests.RunAsync(options, check);
            await using var revisions = new NpgsqlCommand("SELECT count(*) FROM ai_bot.mail_sorting_revision", (NpgsqlConnection)db.Database.GetDbConnection());
            await db.Database.OpenConnectionAsync();
            check((long)(await revisions.ExecuteScalarAsync())! > 0, "邮件操作在同一事务保存可追溯版本快照");
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var drop = new NpgsqlCommand($"DROP DATABASE \"{name}\" WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task CheckSelectedModelAsync(BotDbContext db, Action<bool, string> check)
    {
        var repository = new MemoryAutomationRepository(new MemoryRepository());
        var robotModel = new AiModelEndpoint();
        robotModel.Update("机器人模型", "test", "https://example.invalid/robot", "robot", "chat", "fake", true, 5, 512);
        var mailModel = new AiModelEndpoint();
        mailModel.Update("邮件模型", "test", "https://example.invalid/mail", "mail", "chat", "fake", true, 5, 512);
        repository.Add(robotModel);
        repository.Add(mailModel);
        var client = new RecordingMailClient();
        var rules = new TestRules(MailRuleSnapshot.BuiltIn(6000) with {
            RecognitionModelId = mailModel.Id, AutoUseRecognitionModel = true, RouteAsHint = true,
            Routes = new() { ["booking@example.invalid"] = "request" } });
        var opts = Options.Create(new MailSortingOptions());
        using var http = new HttpClient();
        var sorting = new PostgresMailSorting(db, opts, new MailModelSuggestions(http, opts), ruleSettings: rules,
            configuredModel: new ConfiguredMailModel(repository, client));
        byte[] Raw() => Encoding.UTF8.GetBytes($"From: test@example.invalid\r\nTo: booking@example.invalid\r\nSubject: 取消订舱\r\nMessage-ID: <{Guid.NewGuid():N}@example.invalid>\r\nContent-Type: text/plain; charset=utf-8\r\n\r\n取消订舱\r\n18 件");
        var first = (await sorting.FindAsync(await sorting.ImportAsync(Raw(), "test", "test", null, default), default))!;
        check(first.Analysis.Category == "exception", "内容分类模式不被订舱邮箱路由锁定");
        check(client.Calls == 1 && client.Endpoint == mailModel.Endpoint && first.Analysis.RecognitionModelId == mailModel.Id,
            "自动邮件识别独立选择共用接口库中的邮件模型，不调用机器人模型");
        mailModel.Update("邮件模型", "test", "https://example.invalid/mail", "mail", "chat", null, false, 5, 512);
        var second = (await sorting.FindAsync(await sorting.ImportAsync(Raw(), "test", "test", null, default), default))!;
        check(client.Calls == 1 && second.Analysis.Engine.Contains("自动 AI 不可用") && second.Analysis.Category == "exception",
            "选定模型停用时仍保存邮件规则结果，不切换机器人或本地模型");
        rules.Snapshot = rules.Snapshot with { AutoUseRecognitionModel = false };
        await sorting.ImportAsync(Raw(), "test", "test", null, default);
        check(client.Calls == 1, "关闭自动调用后新邮件不调用所选接口");
        rules.Snapshot = rules.Snapshot with { RouteAsHint = false };
        var locked = (await sorting.FindAsync(await sorting.ImportAsync(Raw(), "test", "test", null, default), default))!;
        check(locked.Analysis.Category == "request" && locked.Analysis.Classification?.ContentCategory == "exception", "旧路由锁定保留行为但展示真实内容意图");
        await sorting.ReviewAsync(locked, new("request", new(), true), "reviewer", default);
        locked = (await sorting.FindAsync(locked.Id, default))!;
        check(await sorting.ReanalyzeAsync(locked, "reviewer", default, unlockClassification: true)
            && (await sorting.FindAsync(locked.Id, default)) is { Review.Category: "exception", Analysis.Category: "exception" },
            "显式解除旧分类锁定时同步更新复核分类并保留版本记录");
    }

    private sealed class TestRules(MailRuleSnapshot snapshot) : IMailRuleSettings
    {
        public MailRuleSnapshot Snapshot { get; set; } = snapshot;
        public Task<MailRuleSettings> ReadAsync(CancellationToken ct) => Task.FromResult(new MailRuleSettings(Snapshot, 1));
        public Task<bool> SaveAsync(MailRuleSnapshot value, int expectedRevision, CancellationToken ct) { Snapshot = value; return Task.FromResult(true); }
    }

    private sealed class RecordingMailClient : IMailAiCompletionClient
    {
        public int Calls { get; private set; }
        public string Endpoint { get; private set; } = "";
        public Task<string> CompleteMailAsync(AiModelEndpoint model, string prompt, string data, CancellationToken ct)
        {
            Calls++;
            Endpoint = model.Endpoint;
            return Task.FromResult("{\"fields\":[{\"key\":\"pieces\",\"value\":\"18\",\"quote\":\"18 件\",\"source\":\"body\"}]}");
        }
    }

    public static void Run(Action<bool, string> check)
    {
        var native = new MailAnalysis("request", "毛重:300", [new("gross", "毛重", [new("300", "正文", "毛重:300")])], [], "native", []);
        var legacy = native with { Fields = [new("gross", "毛重", [new("400", "旧解析器", "没有来源的400")])] };
        var merged = MailParserMerge.Apply(native, legacy);
        check(merged.Fields.Single().HasConflict && merged.Fields.Single().Candidates.Count == 2, "Python适配候选不会静默替换原生结果，无证据值必须复核");
        check(MailParserMerge.Apply(native, legacy with { Fields = [new("gross", "毛重", [])] }).Fields.Single().Candidates.Single().Value == "300",
            "兼容解析器漏字段时保留原生有效候选");
        var initial = new MailAnalysis("request", "取消订舱，同时补充装箱单", [], [], "规则", []);
        var classified = MailIntentRules.Classify(initial, "Re: 订舱申请", "request", "request", "route");
        check(classified.Category == "request" && classified.Classification!.ContentCategory == "exception" &&
            classified.Classification.Intents.Contains("documents") && classified.Classification.LockSource == "route",
            "地址路由、内容多意图与固定分类分别保存");
        check(MailIntentRules.Classify(initial with { Body = "是否取消订舱？" }, "Re: 订舱申请", null, null, "none").Category == "review",
            "条件取消不作为确定取消或继承旧申请主题");
        check(MailIntentRules.Classify(initial with { Body = "请报价" }, "询价PVG-LAX", null, null, "none").Category == "inquiry",
            "询价单独分类，不直接变成订舱申请");
        check(MailIntentRules.Classify(initial with { Body = "请帮忙订舱。成本：代理报价35/KG，卖价后补。" }, "新订舱 PVG-LAX", null, null, "none").Category == "request" &&
            MailIntentRules.Classify(initial with { Body = "已占舱，成本：代理报价35/KG" }, "Re: 订舱申请", null, null, "none").Classification!.Intents.Contains("inquiry") == false,
            "实际指令中的成本报价或运价事实不误判为询价动作");
        check(MailIntentRules.Classify(initial with { Body = "请确认是否可以订舱" }, "Re: 订舱申请", null, null, "none").Category == "review",
            "询问是否可订舱不能视为确定订舱指令");
        check(MailIntentRules.Classify(initial with { Category = "documents", Body = "请核对单证。\n" + new string('x', 300) + "\nIf you don't want these mails click UNSUBSCRIBE" },
            "文件检查", null, null, "none").Category == "documents", "业务邮件尾部退订页脚不使单证邮件变成其他邮件");
        var relevant = MailAiContextBuilder.Build("test", initial with { Body = new string('x', 9000) + "\n主运单：123-12345678" }, new HashSet<string> { "mawb" });
        check(relevant.Sources["body"].Contains("123-12345678") && relevant.Warnings.Count > 0,
            "AI按字段相关性读取长正文尾部并提示片段不完整");
        MailAnalysis Analyze(string body, params MailAnalysis[] history) => MailSortingRules.Analyze("Re: 订舱申请", body,
            [], [], null, history, 6000);
        var previous = Analyze("订舱申请\n客户参考号: REF-1\n毛重: 300\n体积: 2");
        var confirmed = MailEffectiveFields.ForHistory(previous, new("request", new() { ["gross"] = "320" }, true));
        var same = Analyze("订舱确认\n客户参考号: REF-1", confirmed);
        check(same.Fields.Single(f => f.Key == "gross").Candidates.Single().Value == "320", "历史补齐使用人工确认值");
        check(Analyze("订舱确认", confirmed).Fields.Single(f => f.Key == "gross").Candidates.Count == 0,
            "仅回复线程没有同票标识时不继承货量");
        check(Analyze("订舱确认\n客户参考号: REF-2", confirmed).Fields.Single(f => f.Key == "gross").Candidates.Count == 0,
            "不同业务参考号不串票");
        var draft = MailEffectiveFields.ForHistory(previous, new("request", new() { ["gross"] = "320" }, false));
        check(draft.Fields.Single(f => f.Key == "gross").Candidates.Count == 0, "未确认人工编辑不作为历史事实");
        var clearedReview = new MailReview("request", new(), true) { ClearedFields = ["gross"] };
        check(MailEffectiveFields.ForHistory(previous, clearedReview).Fields.Single(f => f.Key == "gross").Candidates.Count == 0,
            "人工清空不会退回旧分析值供历史继承");
        var mail = new SortedMail(Guid.NewGuid(), "test", "test", "test", "test", DateTimeOffset.UtcNow, 0, previous, clearedReview);
        check(MailReviewField.Create(mail, "request").Single(f => f.Field.Key == "gross").RecognizedValue is null,
            "复核页面明确清空后不展示自动占位值");
        var change = previous with { Body = "附件未更新，毛重改为320KG", Fields = [new("gross", "毛重", [new("320", "正文", "毛重改为320KG")])] };
        var resolved = BookingFormPriority.Apply(change, [new("gross", "毛重", [new("300", "托书.xlsx", "300")])], 6000);
        check(resolved.Fields.Single().HasConflict && resolved.Fields.Single().Candidates.Count == 2,
            "明确变更与旧托书冲突时保持人工复核");
        check(MailValueNormalizer.Normalize("date", "2026年12月15日") == "2026-12-15" &&
            MailValueNormalizer.Normalize("date", "12/15") == "12/15", "日期只对完整确定格式规范化，不猜年份");
        var settings = MailRuleSnapshot.BuiltIn(6000) with { RouteAsHint = true, AutoUseRecognitionModel = true, RecognitionModelId = Guid.NewGuid() };
        var restored = JsonSerializer.Deserialize<MailRuleSnapshot>(JsonSerializer.Serialize(settings))!;
        var editor = MailRuleEditor.From(new(restored, 1));
        var errors = new List<string>();
        var edited = editor.CreateSnapshot(2, errors);
        check(errors.Count == 0 && edited.RouteAsHint && edited.AutoUseRecognitionModel && edited.RecognitionModelId == settings.RecognitionModelId,
            "邮件独立模型选择和调用模式兼容规则存储与编辑");
        check(JsonSerializer.Deserialize<MailReview>("{\"Category\":\"request\",\"Fields\":{},\"Confirmed\":true}")!.ClearedFields.Count == 0,
            "旧复核 JSON 无需修改即可读取");
    }
}
