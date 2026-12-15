using AiBot.Domain;

namespace AiBot.Application;

public static class MailParserMerge
{
    public static MailAnalysis Apply(MailAnalysis native, MailAnalysis legacy)
    {
        var definitions = MailFieldCatalog.Fields.ToDictionary(f => f.Key);
        var sources = new Dictionary<string, string> { ["body"] = native.Body };
        for (var i = 0; i < native.Attachments.Count; i++) sources["attachment-" + i] = native.Attachments[i].Preview;
        var fields = native.Fields.Select(field =>
        {
            var additional = legacy.Fields.FirstOrDefault(f => f.Key == field.Key);
            if (additional is null || !definitions.TryGetValue(field.Key, out var definition)) return field;
            var candidates = field.Candidates.ToList(); var review = field.RequiresReview || additional.RequiresReview;
            foreach (var candidate in additional.Candidates.Where(c => !c.Source.StartsWith("历史往来", StringComparison.Ordinal)))
            {
                if (candidates.Any(c => MailValueNormalizer.Equivalent(field.Key, c.Value, candidate.Value))) continue;
                var normalized = MailValueNormalizer.Normalize(definition.Kind, candidate.Value);
                var source = sources.FirstOrDefault(s => candidate.Evidence.Length > 0 && s.Value.Contains(candidate.Evidence, StringComparison.Ordinal));
                var proven = source.Key is not null && candidate.Evidence.Contains(candidate.Value, StringComparison.Ordinal);
                review |= !proven || !MailValueNormalizer.IsValid(definition, normalized);
                candidates.Add(candidate with { Value = normalized, RawValue = candidate.Value, SourceId = source.Key,
                    Start = proven ? source.Value.IndexOf(candidate.Evidence, StringComparison.Ordinal) : null, Length = proven ? candidate.Evidence.Length : null });
            }
            return field with { Candidates = candidates.Take(8).ToArray(), RequiresReview = review || candidates.Count > 8,
                ReviewEvidence = additional.ReviewEvidence ?? field.ReviewEvidence };
        }).ToArray();
        return native with { Fields = fields, Engine = legacy.Engine + " · 合并原生候选",
            BookingFormFields = legacy.BookingFormFields, Warnings = native.Warnings.Concat(legacy.Warnings).Distinct().ToArray() };
    }
}
