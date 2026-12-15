using System.Text;
using System.Text.Json;
using AiBot.Application;

namespace AiBot.Tests;

// Diagnostic replay of unlabelled mail. Never emits accuracy or writes business records.
internal static class MailAssistanceRunner
{
    public static async Task RunAsync(string input, string output, string path)
    {
        if (path is not ("native" or "selected" or "local")) throw new ArgumentException("诊断仅支持native、selected或local。");
        var rows = await MailDatasetTools.ReadAsync(input);
        if (rows.Count is < 1 or > 100 || rows.Any(r => r.Subject is null || r.Body is null || r.Body.Length > 120000) || rows.Select(r => r.Id).Distinct().Count() != rows.Count)
            throw new ArgumentException("诊断包需包含1到100条唯一且有效的样本。");
        using var backend = await MailEvaluationBackend.CreateAsync(path, null);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        await using var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        await using var writer = new StreamWriter(file, new UTF8Encoding(false));
        using var writeGate = new SemaphoreSlim(1);
        await Parallel.ForEachAsync(rows, new ParallelOptions { MaxDegreeOfParallelism = path == "native" ? 1 : 2 }, async (row, ct) => {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var divisor = backend.Rules?.VolumeDivisor ?? 6000;
            var raw = MailSortingRules.Analyze(row.Subject, row.Body, row.Attachments ?? [], [], null, [], divisor, backend.Rules);
            var classified = MailIntentRules.Classify(raw, row.Subject, null, null, "none");
            var enriched = BookingInstructionRules.Enrich(classified, row.Subject, row.MailDate);
            var baseline = MailOrderSegmentRules.Apply(BookingFormPriority.Apply(enriched, MailSortingRules.ExtractBookingForms((row.Attachments ?? []).Where(a => a.IsDirect)), divisor), divisor, backend.Rules);
            baseline = MailAttachmentFacts.Apply(baseline, row.Subject);
            var result = await backend.ApplyAsync(row, baseline);
            var before = MailEffectiveFields.Resolve(baseline, null);
            var after = MailEffectiveFields.Resolve(result, null);
            var diagnostic = new {
                row.Id, row.Subject, path, elapsedMs = timer.ElapsedMilliseconds, goldAvailable = false,
                result.Category, result.Engine, result.RecognitionModelName, result.ModelConfigUpdatedAt, result.PromptVersion,
                fallback = result.PipelineStages.Contains("mail-model-fallback"), result.Warnings,
                addedFields = after.Keys.Except(before.Keys).ToArray(),
                fields = result.Fields, result.AiSuggestions, result.AiSegments,
                missingBookingFields = MailFieldCatalog.Fields.Where(f => f.RequiredForBooking && !after.ContainsKey(f.Key)).Select(f => f.Key).ToArray(),
                unreadableAttachments = result.Attachments.Where(a => a.Note is not null).Select(a => new { a.Name, a.Note }).ToArray(),
                note = "未标注诊断；字段新增不代表正确，差异及多票建议仍需人工核对。"
            };
            await writeGate.WaitAsync(ct);
            try { await writer.WriteLineAsync(JsonSerializer.Serialize(diagnostic, MailDatasetTools.Json)); await writer.FlushAsync(); }
            finally { writeGate.Release(); }
            Console.WriteLine($"{row.Id}: diagnostic saved ({timer.ElapsedMilliseconds}ms)");
        });
    }
}
