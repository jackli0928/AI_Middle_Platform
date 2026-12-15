using System.Net;
using System.Text;
using System.Text.Json;
using AiBot.Domain;

namespace AiBot.Tests;

internal static class MailDiagnosticReport
{
    public static async Task WriteAsync(string input, string output)
    {
        var rows = (await File.ReadAllLinesAsync(input)).Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => JsonDocument.Parse(l)).ToArray();
        try
        {
            string H(string? s) => WebUtility.HtmlEncode(s ?? "");
            string S(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            var html = new StringBuilder("<!doctype html><html lang=zh-CN><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'><meta http-equiv=Content-Security-Policy content=\"default-src 'none'; style-src 'unsafe-inline'\"><title>邮件识别诊断报告</title><style>body{font:15px/1.6 system-ui;margin:28px;color:#18263b;background:#f5f7fa}main{max-width:1400px;margin:auto}section{background:white;padding:20px;margin:20px 0;border:1px solid #ccd6e2;border-radius:8px}table{border-collapse:collapse;width:100%;table-layout:fixed}td,th{border:1px solid #ccd6e2;padding:8px;text-align:left;vertical-align:top;overflow-wrap:anywhere}pre{white-space:pre-wrap;overflow-wrap:anywhere}summary{cursor:pointer;font-weight:600}.warning{color:#973d36}.note{background:#fff4d6;padding:14px}</style><main><h1>邮件识别诊断报告</h1>");
            var failures = rows.Count(r => r.RootElement.TryGetProperty("fallback", out var f) && f.ValueKind == JsonValueKind.True);
            html.Append($"<p>已诊断 {rows.Length} 封；模型降级 {failures} 封。</p><p class=note>这是逐封提取与问题诊断，没有人工标准答案，不能作为准确率报告。新增字段仍须核对含义、所属订单和业务状态；差异与多票建议不自动应用。</p>");
            foreach (var document in rows)
            {
                var row = document.RootElement;
                html.Append($"<section><h2>{H(S(row, "subject"))}</h2><p>{H(S(row, "id"))}</p><p>{H(S(row, "engine"))} · {H(S(row, "recognitionModelName"))} · {H(S(row, "promptVersion"))}</p>");
                foreach (var warning in row.GetProperty("warnings").EnumerateArray()) html.Append($"<p class=warning>{H(warning.GetString())}</p>");
                html.Append($"<p>新增字段：{H(string.Join("、", row.GetProperty("addedFields").EnumerateArray().Select(v => v.GetString())))}</p>");
                html.Append($"<p>仍缺订舱字段：{H(string.Join("、", row.GetProperty("missingBookingFields").EnumerateArray().Select(v => v.GetString())))}</p>");
                void Fields(string heading, string property)
                {
                    var fields = JsonSerializer.Deserialize<MailField[]>(row.GetProperty(property), MailDatasetTools.Json) ?? [];
                    Render(heading, fields);
                }
                void Render(string heading, IReadOnlyList<MailField> fields)
                {
                    html.Append($"<details open><summary>{H(heading)}</summary><table><tr><th style='width:18%'>字段</th><th style='width:25%'>值 / 来源</th><th>原文依据</th></tr>");
                    foreach (var field in fields.Where(f => f.Candidates.Count > 0 || f.HasConflict))
                    {
                        html.Append($"<tr><td>{H(field.Label)} ({H(field.Key)}){(field.HasConflict ? "<p class=warning>待核对</p>" : "")}</td><td>");
                        foreach (var candidate in field.Candidates) html.Append($"<p>{H(candidate.Value)}<br>{H(candidate.Source)}</p>");
                        html.Append("</td><td>");
                        foreach (var candidate in field.Candidates) html.Append($"<pre>{H(candidate.Evidence)}</pre>");
                        html.Append("</td></tr>");
                    }
                    html.Append("</table></details>");
                }
                Fields("当前提取候选", "fields"); Fields("与已有值不同的AI建议（未应用）", "aiSuggestions");
                var segments = JsonSerializer.Deserialize<MailOrderSegment[]>(row.GetProperty("aiSegments"), MailDatasetTools.Json) ?? [];
                foreach (var segment in segments) Render("独立票段建议：" + segment.Label, segment.Fields);
                html.Append("</section>");
            }
            html.Append("</main></html>");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            await using var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await file.WriteAsync(Encoding.UTF8.GetBytes(html.ToString()));
        }
        finally { foreach (var row in rows) row.Dispose(); }
    }
}
