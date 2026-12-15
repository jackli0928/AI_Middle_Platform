using AiBot.Domain;

namespace AiBot.Application;

public sealed record MailAiInput(IReadOnlyDictionary<string, string> Sources,
    IReadOnlyDictionary<string, string> Labels, IReadOnlyList<string> Warnings);

public static class MailAiContextBuilder
{
    public static MailAiInput Build(string subject, MailAnalysis analysis, IReadOnlySet<string> keys)
    {
        var terms = MailFieldCatalog.Fields.Where(f => keys.Contains(f.Key))
            .SelectMany(f => f.Aliases.Prepend(f.Label).Prepend(f.Key)).Where(t => t.Length >= 2).Distinct().ToArray();
        var sources = new Dictionary<string, string> { ["subject"] = Select(subject, 600, terms), ["body"] = Select(MailIntentRules.CurrentBody(analysis.Body), 6000, terms) };
        var labels = new Dictionary<string, string> { ["subject"] = "主题", ["body"] = "当前正文" };
        var warnings = analysis.Warnings.ToList();
        if (System.Text.RegularExpressions.Regex.IsMatch(subject, @"^\s*(?:re|fw|fwd|回复|转发)\s*[:：]", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            sources["subject"] = "";
            warnings.Add("回复/转发主题可能保留旧值，不作为本封AI字段事实来源；请通过已确认订单关联核对历史。");
        }
        if (analysis.Body != MailIntentRules.CurrentBody(analysis.Body)) warnings.Add("AI 字段来源仅使用当前正文；历史引用不作为当前已确认事实。");
        var readable = analysis.Attachments.Select((a, i) => new { Attachment = a, Index = i, Score = Score(a.Preview, terms) })
            .Where(x => !string.IsNullOrWhiteSpace(x.Attachment.Preview)).OrderByDescending(x => x.Score).ThenBy(x => x.Index).Take(6).ToArray();
        foreach (var item in readable)
        {
            var id = "attachment-" + item.Index;
            sources[id] = Select(item.Attachment.Preview, 4000, terms);
            labels[id] = item.Attachment.Name;
        }
        if (subject.Length > 600 || MailIntentRules.CurrentBody(analysis.Body).Length > 6000 || analysis.Attachments.Count > readable.Length || readable.Any(x => x.Attachment.Preview.Length > 4000))
            warnings.Add("AI 输入按字段相关性选取片段，未覆盖完整邮件或所有附件，请核对原件。");
        if (analysis.Attachments.Any(a => a.Note is not null)) warnings.Add("部分附件不可完整读取，请核对原件。");
        return new(sources, labels, warnings.Distinct().ToArray());
    }

    private static int Score(string text, string[] terms) => terms.Count(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));

    private static string Select(string text, int limit, string[] terms)
    {
        if (text.Length <= limit) return text;
        // Overlapping original windows retain local context. Return windows in original order.
        var windows = Enumerable.Range(0, (text.Length + 319) / 320).Select(i => new { Start = i * 320,
            Text = text.Substring(i * 320, Math.Min(400, text.Length - i * 320)) }).ToArray();
        var selected = new SortedDictionary<int, string>();
        var length = 0;
        foreach (var window in windows.OrderByDescending(w => Score(w.Text, terms)).ThenBy(w => w.Start))
        {
            if (length + window.Text.Length + 7 > limit) continue;
            selected[window.Start] = window.Text;
            length += window.Text.Length + 7;
        }
        return string.Join("\n[…]\n", selected.Values);
    }
}
