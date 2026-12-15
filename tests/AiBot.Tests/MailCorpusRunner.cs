using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AiBot.Application;
using AiBot.Infrastructure;
using MimeKit;

namespace AiBot.Tests;

internal static class MailCorpusRunner
{
    public static void Run(string directory, string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var seen = new HashSet<string>();
        var inventory = new List<object>();
        var labels = new List<object>();
        var transitions = new Dictionary<string, int>();
        var categories = new Dictionary<string, int>();
        var occurrences = 0; var oversized = 0; var replayed = 0; var unreadableAttachments = 0; var changed = 0;
        void Process(Stream input, long size, string source)
        {
            occurrences++;
            if (size > MailSorting.MaxMailBytes)
            {
                var largeId = Convert.ToHexString(SHA256.HashData(input));
                if (seen.Add(largeId)) { oversized++; inventory.Add(new { id = largeId, source, size, status = "oversize" }); }
                return;
            }
            using var buffer = new MemoryStream(); input.CopyTo(buffer);
            var bytes = buffer.ToArray(); var id = Convert.ToHexString(SHA256.HashData(bytes));
            if (!seen.Add(id)) return;
            try
            {
                var (before, current) = MailOfflineAnalyzer.Analyze(bytes);
                using var mailStream = new MemoryStream(bytes);
                var mime = MimeMessage.Load(mailStream);
                var subject = mime.Subject ?? "";
                var normalizedSubject = Regex.Replace(subject, @"^(?:\s*(?:re|fw|fwd|回复|转发)\s*[:：])+", "", RegexOptions.IgnoreCase).Trim().ToLowerInvariant();
                var threadId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedSubject)));
                var suggestions = MailEffectiveFields.Resolve(current, null).ToDictionary(x => x.Key, x => x.Value.Value);
                replayed++; unreadableAttachments += current.Attachments.Count(a => a.Note is not null);
                categories[current.Category] = categories.GetValueOrDefault(current.Category) + 1;
                if (before.Category != current.Category) changed++;
                var transition = before.Category + " -> " + current.Category;
                transitions[transition] = transitions.GetValueOrDefault(transition) + 1;
                // Private local files contain original text; never add these to version control.
                inventory.Add(new { id, source, size, subject, beforeCategory = before.Category, currentCategory = current.Category,
                    currentBody = MailIntentRules.CurrentBody(current.Body), fields = current.Fields, attachments = current.Attachments.Select(a => new { a.Name, a.Note }) });
                labels.Add(new { id, threadId, split = "test", subject, body = current.Body, mailDate = mime.Date == DateTimeOffset.MinValue ? (string?)null : mime.Date.ToString("yyyy-MM-dd"),
                    attachments = current.Attachments, expectedCategory = (string?)null, expectedFields = new Dictionary<string, string>(), fullyAnnotated = false,
                    suggestedCategory = current.Category, suggestedFields = suggestions });
            }
            catch (InvalidMailException ex) { inventory.Add(new { id, source, size, status = "invalid", error = ex.Message }); }
        }
        void Zip(Stream input, string source, int depth)
        {
            if (depth > 4) throw new InvalidDataException("嵌套压缩包超过4层。");
            using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
            if (archive.Entries.Count > 512) throw new InvalidDataException("压缩包条目超过512。");
            foreach (var entry in archive.Entries)
            {
                if (entry.FullName.EndsWith(".eml", StringComparison.OrdinalIgnoreCase)) { using var stream = entry.Open(); Process(stream, entry.Length, source + "!" + entry.FullName); }
                else if (entry.FullName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    if (entry.Length > 64 * 1024 * 1024) throw new InvalidDataException("嵌套压缩包超过64MB。");
                    using var stream = entry.Open(); using var nested = new MemoryStream(); stream.CopyTo(nested); nested.Position = 0;
                    Zip(nested, source + "!" + entry.FullName, depth + 1);
                }
            }
        }
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
        {
            var extension = Path.GetExtension(file);
            if (extension.Equals(".eml", StringComparison.OrdinalIgnoreCase)) { using var stream = File.OpenRead(file); Process(stream, stream.Length, file); }
            else if (extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)) { using var stream = File.OpenRead(file); Zip(stream, file, 0); }
        }
        File.WriteAllLines(Path.Combine(outputDirectory, "private-inventory.jsonl"), inventory.Select(row => JsonSerializer.Serialize(row, json)));
        File.WriteAllLines(Path.Combine(outputDirectory, "private-labeling-template.jsonl"), labels.Select(row => JsonSerializer.Serialize(row, json)));
        var summary = JsonSerializer.Serialize(new { pipeline = "native-only; no-ai/no-database", occurrences, unique = seen.Count, replayed, oversized,
            unreadableAttachments, categoryChanges = changed, categories, transitions, note = "无人工标准答案；分类分布和变化不代表准确率。" }, new JsonSerializerOptions(json) { WriteIndented = true });
        File.WriteAllText(Path.Combine(outputDirectory, "summary.json"), summary);
        Console.WriteLine(summary);
    }
}
