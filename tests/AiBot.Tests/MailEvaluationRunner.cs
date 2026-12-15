using System.Text.Json;
using System.Security.Cryptography;
using AiBot.Application;
using AiBot.Domain;

namespace AiBot.Tests;

internal sealed record MailEvaluationCase(string Id, string ThreadId, string Split, string Subject, string Body,
    string ExpectedCategory, Dictionary<string, string> ExpectedFields, bool FullyAnnotated,
    MailAttachment[]? Attachments = null, DateOnly? MailDate = null);

internal static class MailEvaluationRunner
{
    public static async Task RunAsync(string path, string? rulesPath = null)
    {
        var snapshot = rulesPath is null ? null : MailRuleSnapshot.Load(rulesPath);
        var divisor = snapshot?.VolumeDivisor ?? 6000;
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        var cases = new List<MailEvaluationCase>();
        foreach (var line in await File.ReadAllLinesAsync(path))
            if (!string.IsNullOrWhiteSpace(line)) cases.Add(JsonSerializer.Deserialize<MailEvaluationCase>(line, json) ?? throw new ArgumentException("无效标注行。"));
        if (cases.Count == 0 || cases.Any(c => string.IsNullOrWhiteSpace(c.Id) || string.IsNullOrWhiteSpace(c.ThreadId) ||
            c.Split is not ("train" or "dev" or "test") || c.Subject is null || c.Body is null || c.ExpectedFields is null ||
            !c.FullyAnnotated || string.IsNullOrWhiteSpace(c.ExpectedCategory) || !MailSorting.Categories.ContainsKey(c.ExpectedCategory)))
            throw new ArgumentException("样本需要唯一id、线程id、train/dev/test分组、完整字段标注及有效分类。");
        if (cases.GroupBy(c => c.Id).Any(g => g.Count() > 1) || cases.GroupBy(c => c.ThreadId).Any(g => g.Select(c => c.Split).Distinct().Count() > 1))
            throw new ArgumentException("发现重复样本或同线程跨训练/测试集泄漏。");
        if (cases.Any(c => c.ExpectedFields.Any(f => !MailFieldCatalog.Fields.Any(d => d.Key == f.Key) || string.IsNullOrWhiteSpace(f.Value))))
            throw new ArgumentException("标准字段必须来自字段目录，缺失字段应省略，不能写空值。");
        var inputCount = cases.Count;
        cases = cases.Where(c => c.Split == "test").ToList();
        if (cases.Count == 0) throw new ArgumentException("至少需要一个独立test样本；不把训练或开发集指标混作测试成绩。");
        var rows = new List<object>();
        var confusion = new Dictionary<string, int>();
        var fieldCounts = new Dictionary<string, int[]>(); // correct, emitted, expected
        var correctCategories = 0; var abstentions = 0;
        foreach (var item in cases)
        {
            var raw = MailSortingRules.Analyze(item.Subject, item.Body, item.Attachments ?? [], [], null, [], divisor, snapshot);
            var enriched = BookingInstructionRules.Enrich(raw, item.Subject, item.MailDate);
            var resolved = BookingFormPriority.Apply(enriched, MailSortingRules.ExtractBookingForms(item.Attachments ?? []), divisor);
            var result = MailIntentRules.Classify(resolved, item.Subject, null, null, "none");
            var values = MailEffectiveFields.Resolve(result, null).Where(x => !x.Value.Source.Contains("默认") && !x.Value.Source.Contains("自动计算"))
                .ToDictionary(x => x.Key, x => x.Value.Value);
            if (result.Category == item.ExpectedCategory) correctCategories++;
            if (result.Category == "review") abstentions++;
            var pair = item.ExpectedCategory + " -> " + result.Category;
            confusion[pair] = confusion.GetValueOrDefault(pair) + 1;
            var errors = new List<string>();
            foreach (var key in item.ExpectedFields.Keys.Concat(values.Keys).Distinct())
            {
                if (!fieldCounts.TryGetValue(key, out var count)) fieldCounts[key] = count = new int[3];
                var emitted = values.TryGetValue(key, out var actual); var expected = item.ExpectedFields.TryGetValue(key, out var answer);
                if (emitted) count[1]++; if (expected) count[2]++;
                if (emitted && expected && MailValueNormalizer.Equivalent(key, actual!, answer!)) count[0]++;
                else errors.Add(key);
            }
            rows.Add(new { item.Id, item.ThreadId, item.Split, expected = item.ExpectedCategory, actual = result.Category, fieldErrors = errors,
                conflicts = result.Fields.Where(f => f.HasConflict).Select(f => f.Key).ToArray() });
        }
        Console.WriteLine(JsonSerializer.Serialize(new { pipeline = "native-rules-v2; no-python/no-ai/no-database", inputSamples = inputCount, evaluatedSplit = "test",
            ruleVersion = snapshot?.Version, rulesHash = rulesPath is null ? null : Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(rulesPath))),
            datasetHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path))),
            note = "指标仅对应提供的数据集；示例合成数据不代表生产准确率。", samples = cases.Count,
            categoryCorrect = correctCategories, categoryAccuracy = (double)correctCategories / cases.Count, abstentions, confusion,
            fields = fieldCounts.ToDictionary(x => x.Key, x => new { correct = x.Value[0], emitted = x.Value[1], expected = x.Value[2],
                precision = x.Value[1] == 0 ? (double?)null : (double)x.Value[0] / x.Value[1], recall = x.Value[2] == 0 ? (double?)null : (double)x.Value[0] / x.Value[2] }),
            cases = rows }, json));
    }
}
