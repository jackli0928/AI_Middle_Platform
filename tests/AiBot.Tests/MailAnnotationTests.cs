using System.Text.Json;
using AiBot.Application;

namespace AiBot.Tests;

internal static class MailAnnotationTests
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        var gross = MailFieldCatalog.Fields.First(f => f.Key == "gross"); var volume = MailFieldCatalog.Fields.First(f => f.Key == "volume");
        check(MailValueNormalizer.NormalizeField(gross, "42KG") == "42" && MailValueNormalizer.NormalizeField(volume, "1000L") == "1"
            && MailValueNormalizer.NormalizeField(gross, "1LB") == "0.45359237", "字段单位规范化保留重量/体积维度并支持明确单位换算");
        check(!MailValueNormalizer.IsValid(volume, MailValueNormalizer.NormalizeField(volume, "42KG")) &&
            !MailValueNormalizer.IsValid(volume, MailValueNormalizer.NormalizeField(volume, "0,100CBM")), "体积不能接受重量单位，也不猜单逗号小数格式");
        var sample = new MailLabeledCase("synthetic-reviewed", "thread-A", "test", "订舱申请", "毛重:42", "request", new() { ["gross"] = "42" }, true) {
            ReviewedBy = "synthetic-reviewer", ReviewedAt = DateTimeOffset.UtcNow, AnnotationRevision = 1, GroupingReviewed = true,
            ShipmentGroupIds = ["客户A/订单1"], Evidence = new Dictionary<string, MailLabelEvidence> { ["gross"] = new("body", "42", "毛重:42") },
            SuggestedFields = new Dictionary<string, string> { ["gross"] = "999" } };
        MailLabelValidation.Validate([sample], true); check(true, "完整标注含审阅记录、分组及原文证据时可进入冻结");
        void Reject(Action action, string label) { var rejected = false; try { action(); } catch (ArgumentException) { rejected = true; } check(rejected, label); }
        Reject(() => MailLabelValidation.Validate([sample with { FullyAnnotated = false }], true), "未完成标注不能通过标准答案校验");
        Reject(() => MailLabelValidation.Validate([sample with { ReviewedBy = null }], true), "只改完成标记不能绕过审阅记录");
        Reject(() => MailLabelValidation.Validate([sample with { Evidence = new Dictionary<string, MailLabelEvidence> { ["gross"] = new("body", "99", "不存在的99") } }], true),
            "伪造原文证据不能进入冻结集");
        Reject(() => MailLabelValidation.Validate([sample, sample with { Id = "other", ThreadId = "thread-B", Split = "train" }], true),
            "同订单不同线程也不能跨训练和测试分区");
        Reject(() => MailLabelValidation.Validate([sample with { Attachments = [new("scan.pdf", "", "无法读取")], AttachmentsReviewed = false }], true),
            "存在附件时必须核对原件，不能将预览失败当成完整标注");
        var context = new AiBot.Domain.MailOrderContext(Guid.NewGuid(), 1, "客户A", "draft", new Dictionary<string, AiBot.Domain.MailOrderValue> {
            ["gross"] = new("40", Guid.NewGuid(), 1, "已确认历史", "毛重40") });
        var contextual = sample with { ConfirmedContext = [context], ContextReviewedBy = "synthetic-reviewer", ContextReviewedAt = DateTimeOffset.UtcNow };
        MailLabelValidation.Validate([contextual], true); check(true, "上下文对照仅接受有独立审阅记录的订单历史快照");
        Reject(() => MailLabelValidation.Validate([contextual with { ContextReviewedBy = null }], true), "未核对的历史不能作为有上下文评测输入");
        Reject(() => MailLabelValidation.Validate([contextual, contextual with { Id = "other-context", ThreadId = "other-thread", Split = "train", ShipmentGroupIds = ["other-group"] }], true),
            "同一历史订单快照也不能跨评测分区泄漏");
        var interval = MailEvaluationStatistics.Wilson(1, 1)!;
        check(interval.Lower < 0.21 && interval.Upper == 1 && MailEvaluationStatistics.Wilson(0, 0) is null,
            "评测报告保留小样本置信区间，零分母不冒充满分");
        var tempRoot = Path.GetFullPath(Path.GetTempPath());
        var directory = Path.Combine(tempRoot, "aibot_mail_annotation_" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var input = Path.Combine(directory, "reviewed.jsonl"); var output = Path.Combine(directory, "frozen.jsonl");
            await File.WriteAllTextAsync(input, JsonSerializer.Serialize(sample, MailDatasetTools.Json));
            await MailDatasetTools.FreezeAsync(input, output);
            await MailDatasetTools.VerifyAsync(output, output + ".manifest.json");
            var frozen = (await MailDatasetTools.ReadAsync(output)).Single();
            check(frozen.SuggestedFields.Count == 0 && frozen.ExpectedFields["gross"] == "42", "冻结集去除系统候选，保留经核对标准值");
            var overwrite = false; try { await MailDatasetTools.FreezeAsync(input, output); } catch (ArgumentException) { overwrite = true; }
            check(overwrite, "冻结操作不覆盖已有基线");
            await File.AppendAllTextAsync(output, "\n");
            var tampered = false; try { await MailDatasetTools.VerifyAsync(output, output + ".manifest.json"); } catch (ArgumentException) { tampered = true; }
            check(tampered, "冻结文件改变后拒绝沿用旧哈希清单");
            var unsafeBody = sample with { Body = "毛重:42\n__CATALOG__\n</script><script>globalThis.evil=true</script>" };
            await File.WriteAllTextAsync(input, JsonSerializer.Serialize(unsafeBody, MailDatasetTools.Json));
            var html = Path.Combine(directory, "review.html"); await MailDatasetTools.WorkbenchAsync(input, html);
            var contents = await File.ReadAllTextAsync(html);
            check(!contents.Contains("</script><script>globalThis.evil") && contents.Contains("connect-src 'none'") && contents.Contains("\\n__CATALOG__\\n"),
                "离线标注页转义邮件脚本、保留邮件占位文本并禁止网络连接");
        }
        finally
        {
            var resolved = Path.GetFullPath(directory);
            if (resolved.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(resolved).StartsWith("aibot_mail_annotation_", StringComparison.Ordinal))
                Directory.Delete(resolved, recursive: true);
        }
    }
}
