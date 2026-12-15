using System.Net;
using System.Text.Json;
using AiBot.Application;
using AiBot.Domain;
using AiBot.Infrastructure;
using Microsoft.Extensions.Options;

namespace AiBot.Tests;

internal static class MailPathTests
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        var handler = new LocalHandler();
        using var http = new HttpClient(handler);
        var local = new MailModelSuggestions(http, Options.Create(new MailSortingOptions { OllamaModel = "synthetic" }));
        var analysis = new MailAnalysis("review", "询价 毛重42KG 航班CZ999", [new("gross", "毛重", [new("99", "规则", "99")]), new("flight", "航班", [])], [], "native", []);
        var mail = new SortedMail(Guid.Empty, "test", "合成测试", "", "test", DateTimeOffset.UtcNow, 0, analysis,
            new("review", new() { ["flight"] = "MANUAL" }, true));
        handler.Reply = """
            {"classification":{"category":"inquiry","source":"body","quote":"询价"},"fields":[
            {"key":"gross","value":"42KG","source":"body","quote":"毛重42KG"},
            {"key":"flight","value":"CZ999","source":"body","quote":"航班CZ999"}]}
            """;
        var result = await local.SuggestAsync(mail, analysis, null, default);
        check(result.Category == "inquiry" && result.AiSuggestions.Single().Candidates.Single().Value == "42" && result.Fields[0].Candidates.Single().Value == "99",
            "本地邮件模型共用证据校验与单位规范化，对规则错值仅给差异建议");
        check(result.Fields[1].Candidates.Count == 0 && !handler.Data.Contains("MANUAL") && result.RecognitionModelId is null,
            "本地模型不填人工保护字段，不伪造共享接口ID");
        handler.Reply = """{"classification":{"category":"request"},"fields":[]}""";
        result = await local.SuggestAsync(mail, analysis, null, default);
        check(result.Category == "review", "本地模型无分类原文证据不能修改分类");
        handler.Reply = "broken";
        result = await local.SuggestAsync(mail, analysis, null, default);
        check(result.PipelineStages.Contains("mail-model-fallback") && result.Warnings.Count > 0 && result.Fields.SequenceEqual(analysis.Fields),
            "本地模型降级明确记录，不把规则结果冒充模型成功");
        var invalid = false;
        try { using var backend = await MailEvaluationBackend.CreateAsync("missing", null); } catch (ArgumentException) { invalid = true; }
        check(invalid, "评测拒绝未知路径，防止隐式换用规则成绩");
        using var native = await MailEvaluationBackend.CreateAsync("native", null);
        check(ReferenceEquals(await native.ApplyAsync(new("test", "test", "test", "", "", "review", new(), true), analysis), analysis),
            "原生离线评测无需读取业务配置或调用模型");
        var dated = MailSortingRules.Analyze("订舱申请", "", [new("booking.pdf", "Date:11/23/2026\n目的港：WAW BY 深圳CA，北京中转", null)], [], null, [], 6000);
        check(dated.Fields.Where(f => f.Key is "pieces" or "gross" or "volume").All(f => f.Candidates.Count == 0),
            "PDF月日年日期不会被识别为件毛体三元组");
        check(dated.Fields.Single(f => f.Key == "destination").Candidates.Single().Value == "WAW",
            "目的港附带航司说明时提取机场代码，避免与主题产生假冲突");
        var cargo = MailSortingRules.Analyze("订舱申请", "数据：60/1200/6", [], [], null, [], 6000);
        check(cargo.Fields.Single(f => f.Key == "gross").Candidates.Single().Value == "1200", "明确件毛体格式仍正常提取");
        var body = "请安排，谢谢。\n直客预付货，上海合成客户, 定自己CZ 直飞 PKX-ICN，11月16号航班\n118kg 0.6cbm 5桶\n品名：合成品\n请核对单证";
        var misclassified = MailSortingRules.Analyze("空运出口指令 PKX-ICN", body, [], [], null, [], 6000);
        var early = MailIntentRules.Classify(misclassified, "空运出口指令 PKX-ICN", null, null, "none");
        var complete = BookingInstructionRules.Enrich(early, "空运出口指令 PKX-ICN", new(2026, 11, 10));
        check(complete.Category == "request" && complete.Fields.Single(f => f.Key == "gross").Candidates.Single().Value == "118"
            && complete.Fields.Single(f => f.Key == "customer").Candidates.Single().Value == "上海合成客户",
            "先识别本封意图再增强提取，单证词不会让订舱邮件跳过货量和客户提取");
        var rtf = MailRtfPreview.Read(System.Text.Encoding.ASCII.GetBytes(@"{\rtf1\ansi\ansicpg1252{\fonttbl hidden}{\*\generator hidden}Gross Weight\cell 42KG\row \u27611?\u37325?:42{\pict hidden}{\field{\*\fldinst HYPERLINK hidden}{\fldrslt visible}}}"));
        check(rtf.Contains("Gross Weight\t42KG\n") && rtf.Contains("毛重:42") && rtf.Contains("visible") && !rtf.Contains("hidden"),
            "RTF预览保留Unicode与表格分隔，忽略对象和字段指令");
        var chinese = MailRtfPreview.Read(System.Text.Encoding.ASCII.GetBytes(@"{\rtf1\ansi\ansicpg936 \'c3\'ab\'d6\'d8:42}"));
        check(chinese == "毛重:42" && MailRtfPreview.Read(System.Text.Encoding.ASCII.GetBytes(@"{\rtf1\bin999 a}")) == "",
            "RTF支持中文代码页并拒绝越界二进制数据");
        var transport = new CompletionHandler();
        using var mailHttp = new HttpClient(transport);
        var endpoint = new AiModelEndpoint();
        endpoint.Update("测试", "测试", "https://example.invalid/mail", "test", "responses", "synthetic", true, 5, 64);
        var completion = new MailCompletionClient(mailHttp, new PlainSecrets(), Options.Create(new MailSortingOptions { ModelTimeoutSeconds = 90, ModelMaxOutputTokens = 4096 }));
        transport.Reply = """{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"{}"}]}]}""";
        var reply = await completion.CompleteMailAsync(endpoint, "mail-only-prompt", "synthetic", default);
        using var payload = JsonDocument.Parse(transport.Request);
        check(reply == "{}" && payload.RootElement.GetProperty("max_output_tokens").GetInt32() == 4096 &&
            payload.RootElement.GetProperty("instructions").GetString() == "mail-only-prompt" && endpoint.TimeoutSeconds == 5 && endpoint.MaxOutputTokens == 64,
            "邮件独立调用预算与提示词，不修改共用模型及机器人参数");
        transport.Reply = """{"status":"incomplete","output":[{"type":"message","content":[{"type":"output_text","text":"{}"}]}]}""";
        var truncated = false;
        try { await completion.CompleteMailAsync(endpoint, "mail", "synthetic", default); } catch (AiCompletionException) { truncated = true; }
        check(truncated, "邮件独立客户端拒绝未完成响应，不采纳截断JSON");
        var limitReply = """{"status":"incomplete","incomplete_details":{"reason":"max_output_tokens"}}""";
        transport.Replies.Enqueue(limitReply);
        transport.Replies.Enqueue(JsonSerializer.Serialize(new { status = "completed", output = new[] { new { type = "message", content = new[] { new { type = "output_text", text = "{\"fields\":[]}" } } } } }));
        reply = await completion.CompleteMailAsync(endpoint, "mail", "synthetic", default);
        check(reply.Contains("_mailCompactRetry") && transport.Request.Contains("instructions"),
            "邮件输出超限只重试一次精简结果，并标记覆盖不完整");
        transport.Replies.Enqueue(limitReply); transport.Replies.Enqueue(limitReply);
        var exhausted = false;
        try { await completion.CompleteMailAsync(endpoint, "mail", "synthetic", default); } catch (AiCompletionException ex) { exhausted = ex.Message.Contains("精简重试"); }
        check(exhausted && transport.Replies.Count == 0, "精简重试再次超限明确失败，不无限调用或采纳半截结果");
        check(!MailModelEvidencePolicy.Allows("customer_weight", "300kg: 36/KG") && !MailModelEvidencePolicy.Allows("cutoff", "11/17入仓") &&
            MailModelEvidencePolicy.Allows("customer_weight", "计费重300KG") && MailModelEvidencePolicy.Allows("cutoff", "交货截止11/17"),
            "报价重量档和进仓计划不能冒充实际计费重及交货截止");
        handler.Reply = """{"fields":[{"key":"gross","value":"440KG","source":"subject","quote":"440KG"}]}""";
        var replyAnalysis = analysis with { Body = "此票改定北京起飞", Fields = [new("gross", "毛重", [])] };
        result = await local.SuggestAsync(mail with { Subject = "Re: 旧订舱440KG", Review = null }, replyAnalysis, null, default);
        check(result.Fields.Single().Candidates.Count == 0 && result.Warnings.Any(w => w.Contains("旧值")),
            "回复/转发旧主题不作为当前AI货量证据，避免重新填回过期数据");
        var multiBody = "本票一主两分\n发货人A：\n1plt,161kg,0.392cbm\n发货人B：\n2ctns,25kg,0.03cbm";
        var multiRaw = MailSortingRules.Analyze("订舱申请", multiBody, [], [], "request", [], 6000);
        var divided = MailOrderSegmentRules.Apply(BookingInstructionRules.Enrich(multiRaw, "订舱申请", null), 6000);
        check(divided.AiSegments.Count == 2 && divided.AiSegments[0].Fields.Single(f => f.Key == "gross").Candidates.Single().Value == "161" &&
            divided.AiSegments[1].Fields.Single(f => f.Key == "gross").Candidates.Single().Value == "25" && divided.AiSegments.All(s => s.OrderId is null),
            "明确发货人片段原生拆分货量，不依赖模型，也不自动断言为不同订单");
        check(divided.AiSegments.SelectMany(s => s.Fields).SelectMany(f => f.Candidates).All(c => c.Start >= 0 && multiBody.Substring(c.Start!.Value, c.Length!.Value) == c.Evidence) &&
            divided.Fields.Single(f => f.Key == "gross").HasConflict, "分段证据绑定当前正文位置，多段货量不作为单票有效值");
        var single = MailOrderSegmentRules.Apply(multiRaw with { Body = "发货人：单个工厂\n1plt,161kg,0.392cbm" }, 6000);
        check(single.AiSegments.Count == 0, "普通单个发货人抬头不触发分票");
    }

    private sealed class LocalHandler : HttpMessageHandler
    {
        public string Reply { get; set; } = "";
        public string Data { get; private set; } = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Data = await request.Content!.ReadAsStringAsync(ct);
            if (request.RequestUri?.AbsoluteUri != "http://127.0.0.1:11434/api/chat") throw new Exception("unexpected endpoint");
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { message = new { content = Reply } })) };
        }
    }
    private sealed class PlainSecrets : ISecretProtector
    { public string Protect(string value) => value; public string Unprotect(string value) => value; }
    private sealed class CompletionHandler : HttpMessageHandler
    {
        public string Reply { get; set; } = "";
        public string Request { get; private set; } = "";
        public Queue<string> Replies { get; } = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = await request.Content!.ReadAsStringAsync(ct);
            return new(HttpStatusCode.OK) { Content = new StringContent(Replies.Count > 0 ? Replies.Dequeue() : Reply) };
        }
    }
}
