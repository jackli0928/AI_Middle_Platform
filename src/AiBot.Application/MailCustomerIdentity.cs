using System.Text.RegularExpressions;
using AiBot.Domain;

namespace AiBot.Application;

public static class MailCustomerIdentity
{
    public static MailAnalysis Apply(MailAnalysis analysis, string subject)
    {
        var customer = analysis.Fields.FirstOrDefault(f => f.Key == "customer");
        if (customer is null) return analysis;
        var aliases = customer.Candidates.Select(c => c.Value.Trim()).Where(UsableAlias).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!Regex.IsMatch(subject, @"^\s*(?:re|fw|fwd|回复|转发)\s*[:：]", RegexOptions.IgnoreCase))
        {
            var title = Regex.Match(subject, @"(?:客服订舱|新订舱|订舱申请)\s*[:：]\s*(?<alias>[\p{IsCJKUnifiedIdeographs}A-Za-z0-9（）()· ]{4,40}?)(?=\s*[/／]|\s+Booking\b|\s*[，,])", RegexOptions.IgnoreCase);
            if (title.Success && UsableAlias(title.Groups["alias"].Value.Trim())) aliases.Add(title.Groups["alias"].Value.Trim());
        }
        if (aliases.Count == 0) return analysis;
        var matches = new List<(string Name, int Index, string? English)>();
        for (var i = 0; i < analysis.Attachments.Count; i++)
        {
            var attachment = analysis.Attachments[i]; if (!attachment.IsDirect) continue;
            var lines = attachment.Preview.Replace("\r", "").Split('\n');
            for (var n = 0; n < lines.Length; n++)
            {
                foreach (Match company in Regex.Matches(lines[n], @"[\p{IsCJKUnifiedIdeographs}A-Za-z0-9（）()·]{4,70}(?:有限责任公司|股份有限公司|有限公司)"))
                {
                    var name = company.Value;
                    if (!aliases.Any(a => name.StartsWith(a, StringComparison.OrdinalIgnoreCase))) continue;
                    string? english = null;
                    for (var next = n + 1; next < Math.Min(lines.Length, n + 4); next++)
                    {
                        if (Regex.IsMatch(lines[next], @"^\s*(?:Consignee|Shipper|Notify|收货人|发货人|通知人)\b", RegexOptions.IgnoreCase)) break;
                        if (Regex.IsMatch(lines[next].Trim(), @"^[A-Z][A-Z0-9 &.,'()/-]{3,100}\b(?:LIMITED|LTD\.?|INC\.?|CORPORATION|CO\.)$", RegexOptions.IgnoreCase)) { english = lines[next].Trim(); break; }
                    }
                    matches.Add((name, i, english));
                }
            }
        }
        var distinct = matches.DistinctBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        if (distinct.Length == 0) return analysis;
        var candidates = distinct.Select(m => new MailCandidate(m.Name, "附件公司与客户简称核对 · " + analysis.Attachments[m.Index].Name, m.Name) {
            RawValue = m.Name, SourceId = "attachment-" + m.Index, Start = analysis.Attachments[m.Index].Preview.IndexOf(m.Name, StringComparison.Ordinal), Length = m.Name.Length
        }).ToArray();
        var retained = customer.Candidates.Where(c => !distinct.Any(m => m.Name.StartsWith(c.Value.Trim(), StringComparison.OrdinalIgnoreCase))).ToArray();
        var fields = analysis.Fields.Select(f => f.Key == "customer" ? f with { Candidates = retained.Concat(candidates).ToArray(),
            RequiresReview = f.RequiresReview || distinct.Length > 1 || retained.Length > 0,
            ReviewEvidence = "客户简称与直接附件中的公司全称一致；未将任意发货人、收货人或邮件签名当作委托客户。" } : f).ToList();
        if (distinct.Length == 1 && distinct[0].English is { } en)
        {
            var match = distinct[0];
            var english = new MailCandidate(en, "同一客户公司双语署名 · " + analysis.Attachments[match.Index].Name, en) { RawValue = en, SourceId = "attachment-" + match.Index,
                Start = analysis.Attachments[match.Index].Preview.IndexOf(en, StringComparison.Ordinal), Length = en.Length };
            var field = fields.FirstOrDefault(f => f.Key == "customer_en") ?? new MailField("customer_en", "委托客户英文名称", []);
            fields.RemoveAll(f => f.Key == "customer_en"); fields.Add(field with { Candidates = field.Candidates.Append(english).Distinct().ToArray() });
        }
        return analysis with { Fields = fields, PipelineStages = analysis.PipelineStages.Append("customer-company-identity").Distinct().ToArray() };
    }

    private static bool UsableAlias(string text) => text.Length is >= 4 and <= 70 && !Regex.IsMatch(text, @"^(?:客户|公司|物流|国际|后补|待定)$");
}
