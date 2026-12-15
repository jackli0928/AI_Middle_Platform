using AiBot.Domain;

namespace AiBot.Application;

public static class MailEffectiveFields
{
    public static IReadOnlyDictionary<string, MailCandidate> Resolve(MailAnalysis analysis, MailReview? review, bool confirmedOnly = false)
    {
        var result = new Dictionary<string, MailCandidate>(StringComparer.Ordinal);
        foreach (var field in analysis.Fields)
        {
            if (review?.ClearedFields.Contains(field.Key) == true) continue;
            if (review?.Fields.TryGetValue(field.Key, out var manual) == true)
            {
                if ((!confirmedOnly || review.Confirmed) && !string.IsNullOrWhiteSpace(manual))
                    result[field.Key] = new(manual, review.Confirmed ? "人工确认" : "人工编辑待确认", manual);
                continue;
            }
            if (!field.HasConflict && field.Candidates.FirstOrDefault() is { } candidate) result[field.Key] = candidate;
        }
        return result;
    }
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
