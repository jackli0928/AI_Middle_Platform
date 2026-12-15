using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AiBot.Application;

namespace AiBot.Tests;

internal sealed record MailFrozenManifest(string Format, string DatasetHash, string InputHash, int Samples,
    IReadOnlyDictionary<string, int> Splits, DateTimeOffset FrozenAt);

internal static class MailDatasetTools
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static async Task<List<MailLabeledCase>> ReadAsync(string path)
    {
        var rows = new List<MailLabeledCase>();
        foreach (var line in await File.ReadAllLinesAsync(path))
            if (!string.IsNullOrWhiteSpace(line)) rows.Add(JsonSerializer.Deserialize<MailLabeledCase>(line, Json) ?? throw new ArgumentException("无效JSONL行。"));
        return rows;
    }

    public static async Task FreezeAsync(string input, string output)
    {
        if (File.Exists(output) || File.Exists(output + ".manifest.json")) throw new ArgumentException("冻结输出已存在，请使用新文件名；不覆盖旧基线。");
        using var inputGuard = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
        var rows = await ReadAsync(input); MailLabelValidation.Validate(rows, requireReview: true);
        var frozen = rows.OrderBy(c => c.Id, StringComparer.Ordinal).Select(c => c with {
            ExpectedFields = c.ExpectedFields.OrderBy(f => f.Key, StringComparer.Ordinal).ToDictionary(f => f.Key,
                f => MailValueNormalizer.NormalizeField(MailFieldCatalog.Fields.First(d => d.Key == f.Key), f.Value)),
            SuggestedCategory = null, SuggestedFields = new Dictionary<string, string>() }).ToArray();
        var bytes = Encoding.UTF8.GetBytes(string.Join('\n', frozen.Select(c => JsonSerializer.Serialize(c, Json))) + "\n");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        await using (var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None)) await file.WriteAsync(bytes);
        var manifest = new MailFrozenManifest("mail-frozen-dataset-v1", Convert.ToHexString(SHA256.HashData(bytes)),
            Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(input))), frozen.Length,
            frozen.GroupBy(c => c.Split).ToDictionary(g => g.Key, g => g.Count()), DateTimeOffset.UtcNow);
        await using (var file = new FileStream(output + ".manifest.json", FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await JsonSerializer.SerializeAsync(file, manifest, new JsonSerializerOptions(Json) { WriteIndented = true });
        Console.WriteLine(JsonSerializer.Serialize(manifest, new JsonSerializerOptions(Json) { WriteIndented = true }));
    }

    public static async Task VerifyAsync(string input, string manifestPath)
    {
        using var inputGuard = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
        var manifest = JsonSerializer.Deserialize<MailFrozenManifest>(await File.ReadAllTextAsync(manifestPath), Json) ?? throw new ArgumentException("无效冻结清单。");
        var hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(input)));
        if (manifest.Format != "mail-frozen-dataset-v1" || manifest.DatasetHash != hash || manifest.Splits is null) throw new ArgumentException("冻结数据哈希不符，不能沿用旧基线。");
        var rows = await ReadAsync(input); MailLabelValidation.Validate(rows, requireReview: true);
        if (rows.Count != manifest.Samples || rows.GroupBy(c => c.Split).Any(g => !manifest.Splits.TryGetValue(g.Key, out var count) || count != g.Count()))
            throw new ArgumentException("冻结清单样本数或分区不一致。");
    }

    public static async Task WorkbenchAsync(string input, string output)
    {
        var rows = await ReadAsync(input);
        if (rows.Count == 0 || rows.GroupBy(c => c.Id).Any(g => string.IsNullOrWhiteSpace(g.Key) || g.Count() > 1)) throw new ArgumentException("审阅包为空或ID重复。");
        var template = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "mail-annotation-workbench.html"));
        // Default JSON encoder escapes HTML-sensitive characters. Email content is rendered with textContent only.
        var html = template.Replace("__CATALOG__", JsonSerializer.Serialize(MailFieldCatalog.Fields.Where(f => f.Kind != "fixed").Select(f => new { f.Key, f.Label, f.Kind }), Json))
            .Replace("__CATEGORIES__", JsonSerializer.Serialize(MailSorting.Categories, Json))
            .Replace("__DATA__", JsonSerializer.Serialize(rows, Json));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        await using (var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None)) await file.WriteAsync(Encoding.UTF8.GetBytes(html));
        Console.WriteLine($"已生成{rows.Count}条样本的离线审阅页；原文仅保存在所选本地输出中。");
    }
}
