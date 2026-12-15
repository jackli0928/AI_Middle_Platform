using AiBot.Domain;

namespace AiBot.Application;

public sealed record MailLabelEvidence(string SourceId, string RawValue, string Quote, bool Derived = false, string? DerivationNote = null);

public sealed record MailLabeledCase(string Id, string ThreadId, string Split, string Subject, string Body,
    string ExpectedCategory, Dictionary<string, string> ExpectedFields, bool FullyAnnotated,
    MailAttachment[]? Attachments = null, DateOnly? MailDate = null)
{
    public string? ReviewedBy { get; init; }
    public DateTimeOffset? ReviewedAt { get; init; }
    public int AnnotationRevision { get; init; }
    public bool GroupingReviewed { get; init; }
    public bool AttachmentsReviewed { get; init; }
    public IReadOnlyList<string> ShipmentGroupIds { get; init; } = [];
    public IReadOnlyDictionary<string, MailLabelEvidence> Evidence { get; init; } = new Dictionary<string, MailLabelEvidence>();
    public string? SuggestedCategory { get; init; }
    public IReadOnlyDictionary<string, string> SuggestedFields { get; init; } = new Dictionary<string, string>();
    public IReadOnlyList<MailOrderContext> ConfirmedContext { get; init; } = [];
    public string? ContextReviewedBy { get; init; }
    public DateTimeOffset? ContextReviewedAt { get; init; }
}

public static class MailLabelValidation
{
    public static void Validate(IReadOnlyList<MailLabeledCase> cases, bool requireReview)
    {
        if (cases.Count == 0 || cases.Count > 10000) throw new ArgumentException("标注集需包含1到10000条样本。");
        var definitions = MailFieldCatalog.Fields.ToDictionary(f => f.Key);
        foreach (var item in cases)
        {
            if (string.IsNullOrWhiteSpace(item.Id) || item.Id.Length > 200 || string.IsNullOrWhiteSpace(item.ThreadId) || item.ThreadId.Length > 200 ||
                item.Split is not ("train" or "dev" or "test") || item.Subject is null || item.Subject.Length > 1000 || item.Body is null || item.Body.Length > 120000 ||
                !item.FullyAnnotated || string.IsNullOrWhiteSpace(item.ExpectedCategory) || !MailSorting.Categories.ContainsKey(item.ExpectedCategory) || item.ExpectedFields is null || item.Evidence is null || item.ShipmentGroupIds is null)
                throw new ArgumentException("样本需要唯一ID、线程、有效分区、完整标注及有效分类。");
            if (item.Attachments is { } attachments && (attachments.Length > 64 || attachments.Any(a => a is null || a.Name is null || a.Preview is null || a.Preview.Length > 24000)))
                throw new ArgumentException($"样本{item.Id}附件超出处理边界。");
            if (item.ExpectedFields.Any(f => !definitions.TryGetValue(f.Key, out var def) || def.Kind == "fixed" || string.IsNullOrWhiteSpace(f.Value) || f.Value.Length > 1500))
                throw new ArgumentException($"样本{item.Id}含未知、固定或空字段；默认服务项不作为原文事实标注。");
            if (item.ConfirmedContext is null || item.ConfirmedContext.Count > 5 || item.ConfirmedContext.Any(c => c is null ||
                c.OrderId == Guid.Empty || c.Revision < 0 || string.IsNullOrWhiteSpace(c.Scope) || c.Scope.Length > 200 || c.Status is not ("draft" or "confirmed") || c.Fields is null || c.Fields.Count > 80 ||
                c.Fields.Any(f => !definitions.ContainsKey(f.Key) || f.Value is null || f.Value.Value is null || f.Value.Value.Length > 1500 || f.Value.SourceMailId == Guid.Empty || f.Value.SourceRevision < 0)))
                throw new ArgumentException($"样本{item.Id}上下文快照无效。");
            if (item.ConfirmedContext.Count > 0 && (string.IsNullOrWhiteSpace(item.ContextReviewedBy) || item.ContextReviewedAt is null || item.ContextReviewedAt > DateTimeOffset.UtcNow.AddMinutes(5)))
                throw new ArgumentException($"样本{item.Id}上下文需独立核对，不能把目标答案当历史输入。");
            if (!requireReview) continue;
            if (string.IsNullOrWhiteSpace(item.ReviewedBy) || item.ReviewedBy.Length > 80 || item.ReviewedAt is null || item.ReviewedAt > DateTimeOffset.UtcNow.AddMinutes(5) ||
                item.AnnotationRevision < 1 || !item.GroupingReviewed || (item.Attachments?.Length > 0 && !item.AttachmentsReviewed))
                throw new ArgumentException($"样本{item.Id}缺少审阅人、时间、分组核对或附件核对记录。");
            if (item.ShipmentGroupIds is null || item.ShipmentGroupIds.Any(g => string.IsNullOrWhiteSpace(g) || g.Length > 200) ||
                item.ExpectedCategory is "request" or "confirmation" or "exception" or "documents" && item.ShipmentGroupIds.Count == 0)
                throw new ArgumentException($"样本{item.Id}需明确客户/订单分组，防止同票跨分区。");
            var sources = new Dictionary<string, string> { ["subject"] = item.Subject, ["body"] = item.Body };
            for (var i = 0; i < (item.Attachments?.Length ?? 0); i++) sources["attachment-" + i] = item.Attachments![i].Preview;
            foreach (var (key, expected) in item.ExpectedFields)
            {
                if (item.Evidence is null || !item.Evidence.TryGetValue(key, out var proof) || proof is null || string.IsNullOrWhiteSpace(proof.RawValue) ||
                    proof.Quote is null || proof.Quote.Length is 0 or > 1000 || !sources.TryGetValue(proof.SourceId ?? "", out var source) ||
                    !source.Contains(proof.Quote, StringComparison.Ordinal) || !proof.Quote.Contains(proof.RawValue, StringComparison.Ordinal))
                    throw new ArgumentException($"样本{item.Id}字段{key}缺少可验证的来源、原文值或证据。");
                var definition = definitions[key]; var normalized = MailValueNormalizer.NormalizeField(definition, expected);
                if (!MailValueNormalizer.IsValid(definition, normalized)) throw new ArgumentException($"样本{item.Id}字段{key}标准值格式无效。");
                if (proof.Derived)
                {
                    if (string.IsNullOrWhiteSpace(proof.DerivationNote)) throw new ArgumentException($"样本{item.Id}字段{key}需记录推导依据。");
                }
                else if (!MailValueNormalizer.Equivalent(key, normalized, MailValueNormalizer.NormalizeField(definition, proof.RawValue)))
                    throw new ArgumentException($"样本{item.Id}字段{key}标准值与原文不一致，需要纠正或明确标记推导。");
            }
        }
        if (cases.GroupBy(c => c.Id, StringComparer.Ordinal).Any(g => g.Count() > 1)) throw new ArgumentException("发现重复样本ID。");
        var groups = cases.SelectMany(c => new[] { (Group: "thread:" + c.ThreadId.Trim().ToUpperInvariant(), c.Split) }
            .Concat((c.ShipmentGroupIds ?? []).Select(g => (Group: "order:" + g.Trim().ToUpperInvariant(), c.Split)))
            .Concat(c.ConfirmedContext.Select(g => (Group: "context-order:" + g.OrderId, c.Split))));
        if (groups.GroupBy(g => g.Group).Any(g => g.Select(x => x.Split).Distinct().Count() > 1)) throw new ArgumentException("同线程或同订单跨数据分区，存在评测泄漏。");
    }
}
