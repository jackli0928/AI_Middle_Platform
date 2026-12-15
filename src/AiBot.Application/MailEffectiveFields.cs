using AiBot.Domain;

namespace AiBot.Application;

public static class MailEffectiveFields
{
    public static MailAnalysis ForHistory(MailAnalysis analysis, MailReview? review) => analysis with
    {
        Category = review?.Confirmed == true ? review.Category : analysis.Category,
        Fields = analysis.Fields.Select(field => review?.ClearedFields.Contains(field.Key) == true
            ? field with { Candidates = [], RequiresReview = false }
            : review?.Fields.TryGetValue(field.Key, out var value) == true
            ? field with { Candidates = review.Confirmed && !string.IsNullOrWhiteSpace(value)
                ? [new(value, "历史人工确认", value)] : [], RequiresReview = false, ReviewEvidence = null }
            : field with { Candidates = field.HasConflict ? [] : field.Candidates.Where(c =>
                !c.Source.Contains("默认") && !c.Source.Contains("自动计算")).ToArray() }).ToArray()
    };
}
