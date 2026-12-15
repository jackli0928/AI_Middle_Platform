using System.Net;
using System.Text;
using AiBot.Application;
using AiBot.Domain;
using AiBot.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MimeKit;

namespace AiBot.Tests;

internal static class MailAdvancedTests
{
    public static async Task RunAsync(BotDbContext db, Action<bool, string> check)
    {
        var opts = Options.Create(new MailSortingOptions()); using var http = new HttpClient();
        var local = new MailModelSuggestions(http, opts);
        var sorting = new PostgresMailSorting(db, opts, local);
        var orders = new PostgresMailOrders(db, sorting);
        async Task<SortedMail> Import(string body) => (await sorting.FindAsync(await sorting.ImportAsync(Encoding.UTF8.GetBytes(
            $"From: test@example.invalid\r\nTo: test@example.invalid\r\nSubject: 订舱申请\r\nMessage-ID: <{Guid.NewGuid():N}@example.invalid>\r\nContent-Type: text/plain; charset=utf-8\r\n\r\n{body}"), "test", "test", null, default), default))!;
        var source = await Import("客户参考号: MATCH-1\n订舱参考号: BK-A\n毛重: 300");
        var a = await orders.CreateAsync("匹配客户A", "订单A", "test", default);
        var b = await orders.CreateAsync("匹配客户B", "订单B", "test", default);
        foreach (var id in new[] { a, b })
        {
            var e = await orders.ProposeAsync(id, 0, source.Id, 0, "票1", "测试来源", "supplement", new Dictionary<string, string> { ["reference"] = "MATCH-1", ["booking"] = "BK-A", ["gross"] = "300" }, "test", default);
            await orders.DecideAsync(id, e, 0, true, "test", default);
        }
        var incoming = await Import("客户参考号: MATCH-1\n订舱参考号: BK-B\n毛重: 320");
        var candidates = await orders.SuggestAsync(incoming.Id, "匹配客户A", default);
        check(candidates.Count == 1 && candidates[0].OrderId == a && candidates[0].ConflictingKeys.Contains("booking"), "无回复头按客户范围与编号提出候选，同时揭示冲突且不跨客户匹配");
        check(!(await orders.FindAsync(a, default))!.Links.Any(l => l.MailId == incoming.Id), "候选检索不自动建立关联");
        var weak = await Import("起运港: PVG\n目的港: LAX\n毛重: 300");
        check((await orders.SuggestAsync(weak.Id, "匹配客户A", default)).Count == 0, "相同航线货量不能单独生成编号关联候选");
        var follow = await Import("客户参考号: MATCH-1\n毛重: 320");
        await orders.SetLinkAsync(a, 1, follow.Id, 0, "票1", true, "人工核对同票", "reviewer", default);
        await sorting.ReanalyzeAsync(follow, "reviewer", default);
        follow = (await sorting.FindAsync(follow.Id, default))!;
        check(follow.Analysis.OrderContext.Single().OrderId == a && follow.Analysis.OrderContext.Single().Fields["gross"].Value == "300"
            && follow.Analysis.Fields.Single(f => f.Key == "gross").Candidates.Single().Value == "320", "人工确认关联后加载版本化订单上下文，不将历史值覆盖当前邮件");
        await orders.SetLinkAsync(a, 2, follow.Id, follow.Revision, "票1", false, "纠正关联", "reviewer", default);
        await sorting.ReanalyzeAsync(follow, "reviewer", default); follow = (await sorting.FindAsync(follow.Id, default))!;
        check(follow.Analysis.OrderContext.Count == 0 && (await orders.FindAsync(a, default))!.Links.Single(l => l.MailId == follow.Id).Active == false,
            "解除关联后停止提供上下文，并保留关联历史");
        var r = await orders.CreateAsync("补偿客户", "撤销测试", "test", default);
        var first = await orders.ProposeAsync(r, 0, source.Id, 0, "票1", "初始重量", "supplement", new Dictionary<string, string> { ["gross"] = "300" }, "test", default);
        await orders.DecideAsync(r, first, 0, true, "test", default);
        var change = await orders.ProposeAsync(r, 1, follow.Id, follow.Revision, "票1", "重量变更", "change", new Dictionary<string, string> { ["gross"] = "320" }, "test", default);
        await orders.DecideAsync(r, change, 1, true, "test", default);
        var compensation = await orders.RevertAsync(r, change, 2, "纠错", "reviewer", default);
        var reverted = (await orders.FindAsync(r, default))!;
        check(reverted.Draft.Fields["gross"].Value == "300" && reverted.Draft.Fields["gross"].SourceMailId == source.Id
            && reverted.Events.Single(e => e.Id == change).Status == "applied" && reverted.Events.Single(e => e.Id == compensation).Kind == "revert",
            "撤销生成补偿事件，恢复原值和来源，保留原应用事件");
        check(await orders.RevertAsync(r, change, 2, "重试", "reviewer", default) == compensation && (await orders.FindAsync(r, default))!.Draft.Revision == 3,
            "补偿重试幂等，不重复修改草稿");
        var refused = false;
        try { await orders.RevertAsync(r, first, 3, "不能跨越后续修改", "test", default); } catch (InvalidMailException) { refused = true; }
        check(refused, "不能直接撤销已被后续事件改变的旧快照");
        var mergeSource = await orders.CreateAsync("合并客户", "合并来源", "test", default);
        var mergeTarget = await orders.CreateAsync("合并客户", "合并目标", "test", default);
        var mergeMail = await Import("毛重: 300\n体积: 2");
        var sourceEvent = await orders.ProposeAsync(mergeSource, 0, mergeMail.Id, 0, "票1", "来源", "supplement", new Dictionary<string, string> { ["gross"] = "300" }, "test", default);
        var targetEvent = await orders.ProposeAsync(mergeTarget, 0, mergeMail.Id, 0, "票1", "目标", "supplement", new Dictionary<string, string> { ["volume"] = "2" }, "test", default);
        await orders.DecideAsync(mergeSource, sourceEvent, 0, true, "test", default); await orders.DecideAsync(mergeTarget, targetEvent, 0, true, "test", default);
        var mergeId = await orders.MergeAsync(mergeSource, 1, mergeTarget, 1, "人工核对同票", "reviewer", default);
        var combined = (await orders.FindAsync(mergeTarget, default))!;
        check(combined.Draft.Fields["gross"].Value == "300" && combined.Draft.Fields["volume"].Value == "2"
            && (await orders.FindAsync(mergeSource, default))!.Draft.Status == "merged" && combined.Merges.Single().Id == mergeId,
            "同客户无冲突草稿可合并，保留来源草稿与快照");
        check(await orders.MergeAsync(mergeSource, 1, mergeTarget, 1, "重试", "reviewer", default) == mergeId, "相同版本合并重试不重复执行");
        check(await orders.UndoMergeAsync(mergeId, 2, 2, "撤销误合并", "reviewer", default)
            && (await orders.FindAsync(mergeSource, default))!.Draft.Status == "draft" && !(await orders.FindAsync(mergeTarget, default))!.Draft.Fields.ContainsKey("gross"),
            "撤销合并恢复双方字段和关联状态，合并记录仍保留");
        var secondMerge = await orders.MergeAsync(mergeSource, 3, mergeTarget, 3, "再次核对", "reviewer", default);
        var afterMerge = await orders.ProposeAsync(mergeTarget, 4, follow.Id, follow.Revision, "票1", "合并后的变更", "change", new Dictionary<string, string> { ["gross"] = "320" }, "test", default);
        await orders.DecideAsync(mergeTarget, afterMerge, 4, true, "test", default);
        var blockedMergeUndo = false;
        try { await orders.UndoMergeAsync(secondMerge, 4, 4, "旧快照", "test", default); } catch (InvalidMailException) { blockedMergeUndo = true; }
        check(blockedMergeUndo && (await orders.FindAsync(mergeTarget, default))!.Draft.Fields["gross"].Value == "320", "合并后的新修改阻止旧快照回滚");
        var conflictSource = await orders.CreateAsync("合并客户", "冲突来源", "test", default);
        var conflictEvent = await orders.ProposeAsync(conflictSource, 0, mergeMail.Id, 0, "票1", "冲突反例", "supplement", new Dictionary<string, string> { ["gross"] = "300" }, "test", default);
        await orders.DecideAsync(conflictSource, conflictEvent, 0, true, "test", default);
        var conflictBlocked = false;
        try { await orders.MergeAsync(conflictSource, 1, mergeTarget, 5, "不能自动覆盖", "test", default); } catch (InvalidMailException) { conflictBlocked = true; }
        check(conflictBlocked && (await orders.FindAsync(mergeTarget, default))!.Draft.Fields["gross"].Value == "320", "合并遇字段冲突时拒绝自动选择覆盖值");
        var otherScope = await orders.CreateAsync("另一合并客户", "不同范围", "test", default);
        var scopeBlocked = false;
        try { await orders.MergeAsync(otherScope, 0, mergeTarget, 5, "不能跨客户", "test", default); } catch (InvalidMailException) { scopeBlocked = true; }
        check(scopeBlocked, "人工合并也不能跨客户业务范围");
        await CheckSegmentsAsync(db, opts, local, Import, check);
        await CheckOcrAsync(db, opts, local, check);
    }

    private static async Task CheckSegmentsAsync(BotDbContext db, IOptions<MailSortingOptions> opts, MailModelSuggestions local, Func<string, Task<SortedMail>> import, Action<bool, string> check)
    {
        var repo = new MemoryAutomationRepository(new MemoryRepository()); var model = new AiModelEndpoint();
        model.Update("mail", "test", "https://example.invalid/mail", "mail", "chat", "fake", true, 5, 1024); repo.Add(model);
        var rules = new Rules(MailRuleSnapshot.BuiltIn(6000) with { RecognitionModelId = model.Id });
        var ai = new FakeMailAi();
        var sorting = new PostgresMailSorting(db, opts, local, ruleSettings: rules, configuredModel: new ConfiguredMailModel(repo, ai));
        var source = await import("毛重:300\n毛重:400");
        await sorting.ReanalyzeAsync(source, "test", default, useConfiguredModel: true);
        source = (await sorting.FindAsync(source.Id, default))!;
        check(source.Analysis.AiSegments.Count == 2 && source.Analysis.AiSegments.All(s => s.Fields.All(f => f.RequiresReview)), "AI多票建议逐段验证原文证据并保持人工确认");
        var orders = new PostgresMailOrders(db, sorting); var orderId = await orders.CreateAsync("分票客户", "AI分票", "test", default);
        var blocked = false;
        try { await orders.ProposeAsync(orderId, 0, source.Id, source.Revision, "票A", "跨票反例", "supplement", new Dictionary<string, string> { ["gross"] = "400" }, "test", default); }
        catch (InvalidMailException) { blocked = true; }
        check(blocked, "即使原邮件有另一票候选，也不能复制到选定AI票段");
        var e = await orders.ProposeAsync(orderId, 0, source.Id, source.Revision, "票A", "人工核对票A", "supplement", new Dictionary<string, string> { ["gross"] = "300" }, "test", default);
        check(await orders.DecideAsync(orderId, e, 0, true, "reviewer", default), "证据有效的AI票段可经人工应用到草稿");
    }

    private static async Task CheckOcrAsync(BotDbContext db, IOptions<MailSortingOptions> opts, MailModelSuggestions local, Action<bool, string> check)
    {
        var secrets = new SecretProtector(new EphemeralDataProtectionProvider());
        var model = new AiModelEndpoint(); model.Update("ocr", "test", "https://example.invalid/ocr", "ocr", "chat", secrets.Protect("fake-key"), true, 5, 1024);
        var repo = new MemoryAutomationRepository(new MemoryRepository()); repo.Add(model);
        var handler = new OcrHandler(); using var http = new HttpClient(handler); var ocr = new MailOcrClient(http, secrets);
        var rules = new Rules(MailRuleSnapshot.BuiltIn(6000) with { OcrModelId = model.Id, RecognitionModelId = model.Id });
        var sorting = new PostgresMailSorting(db, opts, local, ruleSettings: rules, ocrClient: ocr, models: repo,
            configuredModel: new ConfiguredMailModel(repo, new OcrFieldAi()));
        using var message = new MimeMessage(); message.From.Add(MailboxAddress.Parse("test@example.invalid")); message.To.Add(MailboxAddress.Parse("test@example.invalid"));
        message.Subject = "订舱申请"; message.MessageId = Guid.NewGuid() + "@example.invalid";
        var image = new MimePart("image", "jpeg") { FileName = "test.jpg", ContentDisposition = new ContentDisposition("attachment"), ContentTransferEncoding = ContentEncoding.Base64,
            Content = new MimeContent(new MemoryStream([255,216,255,0])) };
        message.Body = new Multipart("mixed") { new TextPart("plain") { Text = "毛重:42" }, image };
        using var bytes = new MemoryStream(); message.WriteTo(bytes);
        var id = await sorting.ImportAsync(bytes.ToArray(), "test", "test", null, default);
        var result = await sorting.RecognizeAttachmentAsync(id, 0, 0, "reviewer", default);
        check(result.Regions.Single().Handwritten && (await sorting.OcrResultsAsync(id, default)).Count == 1
            && (await sorting.FindAsync(id, default))!.Analysis.Fields.Single(f => f.Key == "gross").Candidates.Single().Value == "42",
            "OCR结果按页与区域单独保存，手写需人工核对且不自动覆盖字段");
        check(handler.Payload.Contains("image_url") && !handler.Payload.Contains("企业微信"), "OCR使用独立邮件请求，不包含机器人提示词");
        handler.Responses = true; model.Update("ocr", "test", "https://example.invalid/ocr", "ocr", "responses", null, true, 5, 1024);
        var pdf = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "booking-cargo-column.pdf"));
        var pdfRegions = await ocr.RecognizeAsync(model, pdf, default);
        check(pdfRegions.Count == 1 && handler.Payload.Contains("input_file") && handler.Payload.Contains("file_data"), "PDF OCR使用Responses文件输入并校验完整输出");
        handler.Responses = false; model.Update("ocr", "test", "https://example.invalid/ocr", "ocr", "chat", null, true, 5, 1024);
        handler.Output = "{\"regions\":[{\"page\":2,\"text\":\"bad\",\"box\":null,\"handwritten\":false}]}";
        var invalid = false; try { await sorting.RecognizeAttachmentAsync(id, 0, 0, "test", default); } catch (AiCompletionException) { invalid = true; }
        check(invalid && (await sorting.OcrResultsAsync(id, default)).Count == 1, "OCR越界页码拒绝入库，不污染已有结果");
        handler.Output = "{\"regions\":[{\"page\":1,\"text\":\"客户：合成OCR客户\",\"box\":null,\"handwritten\":false}]}";
        var verified = await sorting.RecognizeAttachmentAsync(id, 0, 0, "reviewer", default);
        var unverifiedRejected = false;
        try { await sorting.SuggestFromOcrAsync(id, 0, verified.Id, false, "reviewer", default); } catch (InvalidMailException) { unverifiedRejected = true; }
        check(unverifiedRejected, "OCR未经原件核对不能进入字段建议链");
        check(await sorting.SuggestFromOcrAsync(id, 0, verified.Id, true, "reviewer", default) &&
            (await sorting.FindAsync(id, default))!.Analysis.Fields.Single(f => f.Key == "customer").HasConflict &&
            !MailEffectiveFields.Resolve((await sorting.FindAsync(id, default))!.Analysis, null).ContainsKey("customer"),
            "已核对OCR可生成带来源的字段候选，但仍需字段复核，不自动应用到订单");
        var staleRejected = false;
        try { await sorting.SuggestFromOcrAsync(id, 1, verified.Id, true, "reviewer", default); } catch (InvalidMailException) { staleRejected = true; }
        check(staleRejected, "OCR来源版本过期不能在新版本继续使用");
        var mail = (await sorting.FindAsync(id, default))!;
        await sorting.ReviewAsync(mail, new("request", new() { ["gross"] = "42", ["customer"] = "人工另行补充的客户" }, true), "reviewer", default);
        var review = (await sorting.TrainingReviewCasesAsync(default)).Single(r => r.Id == id.ToString("N"));
        check(!review.FullyAnnotated && review.EligibleExtractionFields["gross"].Value == "42" && !review.EligibleExtractionFields.ContainsKey("customer")
            && !review.EligibleExtractionFields.ContainsKey("sell_currency"), "训练审阅导出排除无原文补录及默认值，不冒充完整标准答案");
    }

    private sealed class Rules(MailRuleSnapshot snapshot) : IMailRuleSettings
    {
        public Task<MailRuleSettings> ReadAsync(CancellationToken ct) => Task.FromResult(new MailRuleSettings(snapshot, 1));
        public Task<bool> SaveAsync(MailRuleSnapshot s, int expectedRevision, CancellationToken ct) => Task.FromResult(false);
    }
    private sealed class OcrFieldAi : IMailAiCompletionClient
    {
        public Task<string> CompleteMailAsync(AiModelEndpoint model, string prompt, string data, CancellationToken ct) => Task.FromResult("""
            {"fields":[{"key":"customer","value":"合成OCR客户","source":"attachment-0","quote":"客户：合成OCR客户"}]}
            """);
    }
    private sealed class FakeMailAi : IMailAiCompletionClient
    {
        public Task<string> CompleteMailAsync(AiModelEndpoint model, string prompt, string data, CancellationToken ct) => Task.FromResult("""
            {"fields":[],"segments":[{"label":"票A","orderId":null,"fields":[{"key":"gross","value":"300","source":"body","quote":"毛重:300"}]},
            {"label":"票B","orderId":null,"fields":[{"key":"gross","value":"400","source":"body","quote":"毛重:400"}]}]}
            """);
    }
    private sealed class OcrHandler : HttpMessageHandler
    {
        public bool Responses { get; set; }
        public string Payload { get; private set; } = "";
        public string Output { get; set; } = "{\"regions\":[{\"page\":1,\"text\":\"手写123\",\"box\":[0.1,0.2,0.3,0.4],\"handwritten\":true}]}";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Payload = await request.Content!.ReadAsStringAsync(cancellationToken);
            object envelope = Responses ? (object)new { status = "completed", output = new[] { new { type = "message", content = new[] { new { type = "output_text", text = Output } } } } }
                : new { choices = new[] { new { finish_reason = "stop", message = new { content = Output } } } };
            return new(HttpStatusCode.OK) { Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(envelope), Encoding.UTF8, "application/json") };
        }
    }
}
