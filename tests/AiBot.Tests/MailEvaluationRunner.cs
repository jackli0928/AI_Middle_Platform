using System.Text.Json;
using System.Security.Cryptography;
using AiBot.Application;
using AiBot.Domain;

namespace AiBot.Tests;

internal static class MailEvaluationRunner
{
    public static async Task RunAsync(string path, string? rulesPath = null, string? manifestPath = null, string evaluationPath = "native", int repeat = 1, string? originalsPath = null, bool includeContext = false)
    {
        if (repeat is < 1 or > 5) throw new ArgumentException("重复评测次数须为1到5。");
        if (includeContext && evaluationPath is not ("selected" or "local")) throw new ArgumentException("上下文对照仅适用于邮件模型路径。");
        using var inputGuard = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var rulesGuard = rulesPath is null ? null : new FileStream(rulesPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (manifestPath is not null) await MailDatasetTools.VerifyAsync(path, manifestPath);
        var snapshot = rulesPath is null ? null : MailRuleSnapshot.Load(rulesPath);
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        var cases = await MailDatasetTools.ReadAsync(path);
        MailLabelValidation.Validate(cases, requireReview: false);
        var inputCount = cases.Count;
        cases = cases.Where(c => c.Split == "test").ToList();
        if (cases.Count == 0) throw new ArgumentException("至少需要一个独立test样本；不把训练或开发集指标混作测试成绩。");
        if (includeContext && cases.All(c => c.ConfirmedContext.Count == 0)) throw new ArgumentException("没有已核对历史快照，不能报告有上下文路径。");
        using var backend = await MailEvaluationBackend.CreateAsync(evaluationPath, snapshot, originalsPath, includeContext);
        snapshot = backend.Rules;
        var divisor = snapshot?.VolumeDivisor ?? 6000;
        var rows = new List<object>();
        var confusion = new Dictionary<string, int>();
        var fieldCounts = new Dictionary<string, int[]>(); // correct, emitted, expected
        var derivedCounts = new Dictionary<string, int[]>();
        var categoryCounts = MailSorting.Categories.Keys.ToDictionary(k => k, _ => new int[3]);
        var variations = new Dictionary<string, HashSet<string>>();
        var correctCategories = 0; var abstentions = 0; var fallbacks = 0;
        for (var iteration = 1; iteration <= repeat; iteration++)
        foreach (var item in cases)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var raw = MailSortingRules.Analyze(item.Subject, item.Body, item.Attachments ?? [], [], null, [], divisor, snapshot);
            raw = MailIntentRules.Classify(raw, item.Subject, null, null, "none");
            var parsed = await backend.ParseAsync(item, raw);
            var enriched = BookingInstructionRules.Enrich(parsed, item.Subject, item.MailDate);
            var resolved = BookingFormPriority.Apply(enriched, evaluationPath == "python" ? parsed.BookingFormFields : MailSortingRules.ExtractBookingForms((item.Attachments ?? []).Where(a => a.IsDirect)), divisor);
            resolved = MailAttachmentFacts.Apply(resolved, item.Subject);
            var classified = MailOrderSegmentRules.Apply(MailIntentRules.Classify(resolved, item.Subject, null, null, "none"), divisor, snapshot);
            var result = await backend.ApplyAsync(item, classified);
            timer.Stop();
            var fallback = result.PipelineStages.Contains("mail-model-fallback");
            if (fallback) fallbacks++;
            var values = MailEffectiveFields.Resolve(result, null).Where(x => !x.Value.Source.Contains("默认") && !x.Value.Source.Contains("自动计算"))
                .ToDictionary(x => x.Key, x => x.Value.Value);
            if (!variations.TryGetValue(item.Id, out var signatures)) variations[item.Id] = signatures = [];
            signatures.Add(JsonSerializer.Serialize(new { result.Category, values = values.OrderBy(v => v.Key), result.AiSegments }, MailDatasetTools.Json));
            if (result.Category == item.ExpectedCategory) correctCategories++;
            categoryCounts[item.ExpectedCategory][2]++; categoryCounts[result.Category][1]++;
            if (result.Category == item.ExpectedCategory) categoryCounts[result.Category][0]++;
            if (result.Category == "review") abstentions++;
            var pair = item.ExpectedCategory + " -> " + result.Category;
            confusion[pair] = confusion.GetValueOrDefault(pair) + 1;
            var errors = new List<string>();
            foreach (var key in item.ExpectedFields.Keys.Concat(values.Keys).Distinct())
            {
                var target = item.Evidence.TryGetValue(key, out var proof) && proof.Derived ? derivedCounts : fieldCounts;
                if (!target.TryGetValue(key, out var count)) target[key] = count = new int[3];
                var emitted = values.TryGetValue(key, out var actual); var expected = item.ExpectedFields.TryGetValue(key, out var answer);
                if (emitted) count[1]++; if (expected) count[2]++;
                if (emitted && expected && MailValueNormalizer.Equivalent(key, actual!, answer!)) count[0]++;
                else errors.Add(key);
            }
            rows.Add(new { item.Id, item.ThreadId, item.Split, iteration, elapsedMs = timer.ElapsedMilliseconds, fallback, result.Engine,
                result.RecognitionModelName, result.ModelConfigUpdatedAt, result.PromptVersion, result.Warnings, result.PipelineStages,
                expected = item.ExpectedCategory, actual = result.Category, fieldErrors = errors,
                conflicts = result.Fields.Where(f => f.HasConflict).Select(f => f.Key).ToArray() });
        }
        Console.WriteLine(JsonSerializer.Serialize(new { pipeline = evaluationPath, includeContext, contextualSamples = includeContext ? cases.Count(c => c.ConfirmedContext.Count > 0) : 0, repeat, observations = cases.Count * repeat,
            independentSamples = cases.Count, fallbacks, allRequestedPathsSucceeded = fallbacks == 0,
            varyingSamples = variations.Where(v => v.Value.Count > 1).ToDictionary(v => v.Key, v => v.Value.Count),
            parserVersion = typeof(MailSortingRules).Assembly.GetName().Version?.ToString(), inputSamples = inputCount, evaluatedSplit = "test",
            implementationHashes = new[] { typeof(MailSortingRules).Assembly, typeof(AiBot.Infrastructure.ConfiguredMailModel).Assembly }
                .ToDictionary(a => a.GetName().Name!, a => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(a.Location)))),
            frozenManifestVerified = manifestPath is not null, ruleVersion = snapshot?.Version,
            rulesHash = snapshot is null ? null : Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(snapshot, MailDatasetTools.Json))),
            datasetHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path))),
            note = "指标仅对应提供的数据集；示例合成数据不代表生产准确率。", samples = cases.Count,
            categoryCorrect = correctCategories, categoryAccuracy = (double)correctCategories / (cases.Count * repeat),
            categoryAccuracy95 = repeat == 1 ? MailEvaluationStatistics.Wilson(correctCategories, cases.Count) : null, abstentions, confusion,
            categoryMetrics = categoryCounts.ToDictionary(x => x.Key, x => Metric(x.Value, repeat == 1)),
            fields = fieldCounts.ToDictionary(x => x.Key, x => Metric(x.Value, repeat == 1)),
            derivedFields = derivedCounts.ToDictionary(x => x.Key, x => Metric(x.Value, repeat == 1)), cases = rows }, json));
    }

    private static object Metric(int[] count, bool independent) => new { correct = count[0], emitted = count[1], expected = count[2],
        precision = count[1] == 0 ? (double?)null : (double)count[0] / count[1], recall = count[2] == 0 ? (double?)null : (double)count[0] / count[2],
        precision95 = independent ? MailEvaluationStatistics.Wilson(count[0], count[1]) : null, recall95 = independent ? MailEvaluationStatistics.Wilson(count[0], count[2]) : null };
}

internal sealed record MailRateInterval(double Lower, double Upper, int N);
internal static class MailEvaluationStatistics
{
    public static MailRateInterval? Wilson(int correct, int total)
    {
        if (total == 0) return null;
        const double z = 1.959963984540054;
        var p = (double)correct / total; var denominator = 1 + z * z / total;
        var center = (p + z * z / (2 * total)) / denominator;
        var width = z * Math.Sqrt(p * (1 - p) / total + z * z / (4.0 * total * total)) / denominator;
        return new(Math.Max(0, center - width), Math.Min(1, center + width), total);
    }
}
