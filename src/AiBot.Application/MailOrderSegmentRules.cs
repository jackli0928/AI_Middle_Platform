using System.Text.RegularExpressions;
using AiBot.Domain;

namespace AiBot.Application;

public static class MailOrderSegmentRules
{
    private static readonly HashSet<string> Scoped = ["pieces", "gross", "volume", "dimensions", "hs_code", "commodity_cn", "commodity_en", "packaging"];

    public static MailAnalysis Apply(MailAnalysis analysis, int divisor, MailRuleSnapshot? snapshot = null)
    {
        var current = MailIntentRules.CurrentBody(analysis.Body);
        var headings = Regex.Matches(current, @"(?im)^\s*(?<heading>(?:票段|发货人)\s*(?:[A-J]|[1-9]|10))\s*[:：]").Cast<Match>().ToArray();
        if (headings.Length is < 2 or > 10 || headings.Select(h => h.Groups["heading"].Value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != headings.Length) return analysis;
        var segments = new List<MailOrderSegment>();
        for (var i = 0; i < headings.Length; i++)
        {
            var start = headings[i].Index;
            var end = i + 1 < headings.Length ? headings[i + 1].Index : current.Length;
            var body = current[start..end];
            var raw = MailSortingRules.Analyze("", body, [], [], "request", [], divisor, snapshot);
            var parsed = BookingInstructionRules.Enrich(raw, "", null, categoryLocked: true);
            var fields = parsed.Fields.Where(f => Scoped.Contains(f.Key)).Select(f => f with {
                Candidates = f.Candidates.Where(c => c.Evidence.Length > 0 && body.Contains(c.Evidence, StringComparison.Ordinal))
                    .Select(c => c with { SourceId = "body", Start = current.IndexOf(c.Evidence, start, end - start, StringComparison.Ordinal), Length = c.Evidence.Length }).ToArray(),
                RequiresReview = true
            }).Where(f => f.Candidates.Count > 0).ToArray();
            if (fields.Length > 0) segments.Add(new(headings[i].Groups["heading"].Value.Trim(), null, fields));
        }
        if (segments.Count < 2) return analysis;
        return analysis with {
            AiSegments = analysis.AiSegments.Count >= 2 ? analysis.AiSegments : segments,
            Fields = analysis.Fields.Select(f => f.Candidates.Count > 0 && (Scoped.Contains(f.Key) || f.Key is "customer_weight" or "cost_weight" or "volume_weight")
                ? f with { RequiresReview = true, ReviewEvidence = "当前正文包含明确分票/发货人片段，不能将片段值作为单票总值。" } : f).ToArray(),
            Warnings = analysis.Warnings.Append("检测到明确分票/发货人片段；已分段提取，不代表已确认不同订单。请逐段核对并关联。").Distinct().ToArray(),
            PipelineStages = analysis.PipelineStages.Append("explicit-shipment-segments").ToArray()
        };
    }
}
