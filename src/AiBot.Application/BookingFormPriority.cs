using System.Globalization;
using System.Text.RegularExpressions;
using AiBot.Domain;

namespace AiBot.Application;

public static class BookingFormPriority
{
    // Shared with the legacy parser bridge. Keep the expression portable between .NET and Python.
    public const string FormMarker = @"托书|订舱委托书|订舱申请表|booking[ _-]+(?:form|request)|shipping[ _-]+instruction";
    public const string NonFormMarker = @"订舱确认|booking[ _-]+confirm|取消|cancel";

    public static MailAnalysis Apply(MailAnalysis analysis, IReadOnlyList<MailField> bookingFields, decimal volumeDivisor)
    {
        if (bookingFields.Count == 0) return analysis;
        var byKey = bookingFields.GroupBy(f => f.Key).ToDictionary(g => g.Key, g => g.ToArray());
        var fields = analysis.Fields.ToDictionary(f => f.Key);
        var currentBody = Regex.Split(analysis.Body, @"(?im)^(?:>\s*|-----\s*(?:Original Message|原始邮件)|On .{1,200}wrote:|发件人[:：])", RegexOptions.None)[0];
        var changeContext = analysis.Category is "confirmation" or "exception" ||
            Regex.IsMatch(currentBody, @"改为|更正|以.{0,12}为准|附件.{0,12}(?:旧|未更新)|修订|revised|amend|replace|outdated", RegexOptions.IgnoreCase);
        foreach (var (key, forms) in byKey)
        {
            if (!fields.TryGetValue(key, out var field)) continue;
            var candidates = forms.SelectMany(f => f.Candidates).ToArray();
            var alternateEvidence = string.Join("\n", forms.Select(f => f.ReviewEvidence).OfType<string>());
            if (changeContext && candidates.Any(c => field.Candidates.Any(existing => !Equivalent(key, existing.Value, c.Value))))
            {
                fields[key] = field with { Candidates = field.Candidates.Concat(candidates).Distinct().ToArray(),
                    RequiresReview = true, ReviewEvidence = Join(field.ReviewEvidence, "变更或确认场景中正文与托书不一致，请确认有效版本。") };
                continue;
            }
            if (forms.Any(f => f.RequiresReview) || candidates.Skip(1).Any(c => !Equivalent(key, c.Value, candidates[0].Value)))
            {
                fields[key] = field with
                {
                    Candidates = field.Candidates.Concat(candidates).Distinct().ToArray(),
                    RequiresReview = true,
                    ReviewEvidence = Join(field.ReviewEvidence, alternateEvidence)
                };
                continue;
            }
            if (candidates.Length == 0) continue;

            var preferred = candidates[0];
            var rejected = field.Candidates.Where(c => !Equivalent(key, c.Value, preferred.Value));
            var differences = string.Join("\n", rejected.Select(c => $"{c.Source} · {c.Value} · {c.Evidence}"));
            fields[key] = field with
            {
                Candidates = [preferred with { Source = "托书优先 · " + preferred.Source }],
                RequiresReview = false,
                ReviewEvidence = Join(field.ReviewEvidence, differences)
            };
        }

        if (analysis.Category == "request" && (byKey.ContainsKey("gross") || byKey.ContainsKey("volume")))
            Recalculate(fields, volumeDivisor);
        return analysis with { Fields = fields.Values.ToArray() };
    }

    private static string? Join(string? prior, string extra) => string.IsNullOrWhiteSpace(extra) ? prior :
        string.IsNullOrWhiteSpace(prior) ? extra : prior + "\n" + extra;

    private static bool Equivalent(string key, string left, string right) =>
        BookingInstructionRules.Equivalent(key, BookingInstructionRules.CanonicalValue(key, left),
            BookingInstructionRules.CanonicalValue(key, right)) ||
        (key is "customer_weight" or "cost_weight" or "volume_weight" or "cost_rate") &&
        decimal.TryParse(left, NumberStyles.Number, CultureInfo.InvariantCulture, out var a) &&
        decimal.TryParse(right, NumberStyles.Number, CultureInfo.InvariantCulture, out var b) && a == b;

    private static void Recalculate(Dictionary<string, MailField> fields, decimal divisor)
    {
        decimal? Number(string key) => fields.TryGetValue(key, out var f) && !f.HasConflict &&
            decimal.TryParse(f.Candidates.FirstOrDefault()?.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) &&
            n is > 0 and <= 1_000_000_000_000 ? n : null;

        void Derived(string key, decimal? amount, string formula)
        {
            if (!fields.TryGetValue(key, out var field) || field.HasConflict ||
                field.Candidates.Any(c => !c.Source.Contains("自动计算") && !c.Evidence.Contains("自动计算")))
                return;
            fields[key] = field with { Candidates = amount is { } value
                ? [new(value.ToString("0.###", CultureInfo.InvariantCulture), "自动计算", formula)] : [] };
        }

        var dimensional = Number("volume") * 1_000_000 / divisor;
        Derived("volume_weight", dimensional, "按确认来源的体积和体积重除数计算");
        var volumeWeight = Number("volume_weight");
        var gross = Number("gross");
        var billable = gross is { } a && volumeWeight is { } b ? Math.Max(a, b) : (decimal?)null;
        Derived("customer_weight", billable, "取有效毛重与体积重较大值");
        Derived("cost_weight", billable, "取有效毛重与体积重较大值");
    }
}
