using AiBot.Domain;

namespace AiBot.Application;

public static class MailEvidenceIndex
{
    public static MailAnalysis Apply(MailAnalysis analysis, string subject)
    {
        var sources = new Dictionary<string, string> { ["subject"] = subject, ["body"] = analysis.Body };
        for (var i = 0; i < analysis.Attachments.Count; i++) sources["attachment-" + i] = analysis.Attachments[i].Preview;
        MailCandidate Index(MailCandidate candidate)
        {
            if (candidate.SourceId is not null) return candidate;
            if (candidate.Source.Contains("默认")) return candidate with { SourceId = "default" };
            if (candidate.Source.Contains("自动计算")) return candidate with { SourceId = "derived" };
            if (candidate.SourceMailId is not null) return candidate with { SourceId = "history" };
            var preferred = candidate.Source.Contains("主题") ? "subject" : "body";
            for (var i = 0; i < analysis.Attachments.Count; i++) if (candidate.Source.Contains(analysis.Attachments[i].Name, StringComparison.Ordinal)) preferred = "attachment-" + i;
            var source = sources.OrderByDescending(s => s.Key == preferred).FirstOrDefault(s => candidate.Evidence.Length > 0 && s.Value.Contains(candidate.Evidence, StringComparison.Ordinal));
            return source.Key is null ? candidate : candidate with { SourceId = source.Key, Start = source.Value.IndexOf(candidate.Evidence, StringComparison.Ordinal),
                Length = candidate.Evidence.Length, RawValue = candidate.RawValue ?? (candidate.Evidence.Contains(candidate.Value, StringComparison.Ordinal) ? candidate.Value : null) };
        }
        return analysis with { Fields = analysis.Fields.Select(f => f with { Candidates = f.Candidates.Select(Index).ToArray() }).ToArray() };
    }
}
