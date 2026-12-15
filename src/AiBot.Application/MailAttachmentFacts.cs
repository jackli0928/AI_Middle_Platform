using System.Globalization;
using System.Text.RegularExpressions;
using AiBot.Domain;

namespace AiBot.Application;

public static class MailAttachmentFacts
{
    public static MailAnalysis Apply(MailAnalysis analysis, string subject)
    {
        var fields = analysis.Fields.ToDictionary(f => f.Key);
        void Add(string key, string value, string quote, int index)
        {
            if (!fields.TryGetValue(key, out var field)) return;
            if (field.Candidates.Any(c => MailValueNormalizer.Equivalent(key, c.Value, value))) return;
            var retained = field.Candidates.Where(c => !(key is "document_shipper" or "document_consignee" && c.Value.Length >= 4 &&
                value.StartsWith(c.Value + " ", StringComparison.OrdinalIgnoreCase))).ToArray();
            fields[key] = field with { Candidates = retained.Append(new MailCandidate(value, "附件版面 · " + analysis.Attachments[index].Name, quote) {
                RawValue = value, SourceId = "attachment-" + index, Start = analysis.Attachments[index].Preview.IndexOf(quote, StringComparison.Ordinal), Length = quote.Length
            }).Take(8).ToArray() };
        }
        var dates = new List<(DateOnly Date, string Raw, int Index)>();
        for (var i = 0; i < analysis.Attachments.Count; i++)
        {
            var attachment = analysis.Attachments[i]; if (!attachment.IsDirect) continue;
            var lines = attachment.Preview.Replace("\r", "").Split('\n');
            for (var n = 0; n < lines.Length; n++)
            {
                var line = lines[n].Trim();
                var role = Regex.Match(line, @"^(?<role>Shipper|Consignee|发货人|托运人|收货人)(?:\s*/[^:：]{1,30})?\s*[:：]", RegexOptions.IgnoreCase);
                if (role.Success)
                {
                    var block = new List<string> { line[role.Length..] };
                    for (var next = n + 1; next < Math.Min(lines.Length, n + 6); next++)
                    {
                        if (Regex.IsMatch(lines[next], @"^\s*(?:Consignee|Shipper|Notify Party|发货人|收货人|通知人)\s*[/：:]", RegexOptions.IgnoreCase)) break;
                        block.Add(lines[next].Trim());
                    }
                    var name = block.SelectMany(l => Regex.Matches(l, @"[\p{IsCJKUnifiedIdeographs}A-Za-z0-9（）()·]{4,70}(?:有限责任公司|股份有限公司|有限公司)").Select(m => m.Value)).Distinct().ToArray();
                    var key = Regex.IsMatch(role.Groups["role"].Value, @"Consignee|收货人", RegexOptions.IgnoreCase) ? "document_consignee" : "document_shipper";
                    if (name.Length == 1) Add(key, name[0], name[0], i);
                    else if (name.Length == 0)
                    {
                        var english = block.SelectMany(l => l.Split('\t')).Select(l => l.Trim()).Where(l => Regex.IsMatch(l, @"^(?:TO ORDER|[A-Z][A-Z0-9 &.,'()/-]{3,100}\b(?:LIMITED|LTD\.?|INC\.?|CORPORATION))$", RegexOptions.IgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                        if (english.Length == 1) Add(key, english[0], english[0], i);
                    }
                }
                foreach (Match dimension in Regex.Matches(line, @"(?<![\d.])\d+(?:\.\d+)?\s*[*x×]\s*\d+(?:\.\d+)?\s*[*x×]\s*\d+(?:\.\d+)?\s*(?:cm|mm)\b", RegexOptions.IgnoreCase))
                    Add("dimensions", dimension.Value, dimension.Value, i);
                if (Regex.IsMatch(line, @"^预计(?:今天|今日|明天|次日|\d{1,2}[/.月]\d{1,2}).{0,12}(?:进仓|交仓|交货)")) Add("cargo_handover", line, line, i);
            }
            foreach (Match full in Regex.Matches(attachment.Preview, @"(?<!\d)(?<a>\d{1,2})/(?<b>\d{1,2})/(?<y>20\d{2})(?!\d)"))
            {
                var a = int.Parse(full.Groups["a"].Value); var b = int.Parse(full.Groups["b"].Value); var year = int.Parse(full.Groups["y"].Value);
                var us = b > 12 || Regex.IsMatch(attachment.Preview, @"Month\s*/\s*Day\s*/\s*Year", RegexOptions.IgnoreCase);
                var month = us ? a : a > 12 ? b : 0; var day = us ? b : a;
                if (month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month)) dates.Add((new(year, month, day), full.Value, i));
            }
        }
        foreach (var definition in MailFieldCatalog.Fields.Where(f => f.Kind == "date"))
        {
            if (!fields.TryGetValue(definition.Key, out var field)) continue;
            var proofs = new List<string>();
            var candidates = field.Candidates.Select(candidate => {
                var partial = Regex.Match(candidate.Value.Trim(), @"^(?<m>\d{1,2})[./月](?<d>\d{1,2})(?:日|号)?$");
                if (!partial.Success) return candidate;
                var matching = dates.Where(d => d.Date.Month == int.Parse(partial.Groups["m"].Value) && d.Date.Day == int.Parse(partial.Groups["d"].Value)).DistinctBy(d => d.Date).ToArray();
                if (matching.Length != 1) return candidate;
                proofs.Add($"日期规范化：{candidate.Value} → {matching[0].Date:yyyy-MM-dd}；年份依据：{analysis.Attachments[matching[0].Index].Name} · {matching[0].Raw}");
                return candidate with { Value = matching[0].Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), RawValue = candidate.RawValue ?? candidate.Value,
                    Source = candidate.Source + " · 年份经附件完整日期核对" };
            }).ToArray();
            fields[definition.Key] = field with { Candidates = candidates, ReviewEvidence = proofs.Count == 0 ? field.ReviewEvidence :
                string.Join("\n", new[] { field.ReviewEvidence }.Where(p => !string.IsNullOrWhiteSpace(p)).Concat(proofs)) };
        }
        return MailCustomerIdentity.Apply(analysis with { Fields = fields.Values.ToArray(), PipelineStages = analysis.PipelineStages.Append("attachment-layout-facts").Distinct().ToArray() }, subject);
    }
}
