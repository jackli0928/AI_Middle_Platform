using System.Text.Json;
using System.Security.Cryptography;
using AiBot.Application;
using AiBot.Domain;

namespace AiBot.Tests;

internal static class MailEvaluationRunner
{
    public static async Task RunAsync(string path, string? rulesPath = null, string? manifestPath = null)
    {
        using var inputGuard = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var rulesGuard = rulesPath is null ? null : new FileStream(rulesPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (manifestPath is not null) await MailDatasetTools.VerifyAsync(path, manifestPath);
        var snapshot = rulesPath is null ? null : MailRuleSnapshot.Load(rulesPath);
        var divisor = snapshot?.VolumeDivisor ?? 6000;
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        var cases = await MailDatasetTools.ReadAsync(path);
        MailLabelValidation.Validate(cases, requireReview: false);
        var inputCount = cases.Count;
        cases = cases.Where(c => c.Split == "test").ToList();
        if (cases.Count == 0) throw new ArgumentException("至少需要一个独立test样本；不把训练或开发集指标混作测试成绩。");
        var rows = new List<object>();
        var confusion = new Dictionary<string, int>();
        var fieldCounts = new Dictionary<string, int[]>(); // correct, emitted, expected
        var derivedCounts = new Dictionary<string, int[]>();
        var categoryCounts = MailSorting.Categories.Keys.ToDictionary(k => k, _ => new int[3]);
        var correctCategories = 0; var abstentions = 0;
        foreach (var item in cases)
        {
            var raw = MailSortingRules.Analyze(item.Subject, item.Body, item.Attachments ?? [], [], null, [], divisor, snapshot);
            var enriched = BookingInstructionRules.Enrich(raw, item.Subject, item.MailDate);
            var resolved = BookingFormPriority.Apply(enriched, MailSortingRules.ExtractBookingForms((item.Attachments ?? []).Where(a => a.IsDirect)), divisor);
            var result = MailIntentRules.Classify(resolved, item.Subject, null, null, "none");
            var values = MailEffectiveFields.Resolve(result, null).Where(x => !x.Value.Source.Contains("默认") && !x.Value.Source.Contains("自动计算"))
                .ToDictionary(x => x.Key, x => x.Value.Value);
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
            rows.Add(new { item.Id, item.ThreadId, item.Split, expected = item.ExpectedCategory, actual = result.Category, fieldErrors = errors,
                conflicts = result.Fields.Where(f => f.HasConflict).Select(f => f.Key).ToArray() });
        }
        Console.WriteLine(JsonSerializer.Serialize(new { pipeline = "native-rules-v2; no-python/no-ai/no-database", inputSamples = inputCount, evaluatedSplit = "test",
            frozenManifestVerified = manifestPath is not null, ruleVersion = snapshot?.Version,
            rulesHash = rulesPath is null ? null : Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(rulesPath))),
            datasetHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path))),
            note = "指标仅对应提供的数据集；示例合成数据不代表生产准确率。", samples = cases.Count,
            categoryCorrect = correctCategories, categoryAccuracy = (double)correctCategories / cases.Count,
            categoryAccuracy95 = MailEvaluationStatistics.Wilson(correctCategories, cases.Count), abstentions, confusion,
            categoryMetrics = categoryCounts.ToDictionary(x => x.Key, x => Metric(x.Value)),
            fields = fieldCounts.ToDictionary(x => x.Key, x => Metric(x.Value)),
            derivedFields = derivedCounts.ToDictionary(x => x.Key, x => Metric(x.Value)), cases = rows }, json));
    }

    private static object Metric(int[] count) => new { correct = count[0], emitted = count[1], expected = count[2],
        precision = count[1] == 0 ? (double?)null : (double)count[0] / count[1], recall = count[2] == 0 ? (double?)null : (double)count[0] / count[2],
        precision95 = MailEvaluationStatistics.Wilson(count[0], count[1]), recall95 = MailEvaluationStatistics.Wilson(count[0], count[2]) };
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
