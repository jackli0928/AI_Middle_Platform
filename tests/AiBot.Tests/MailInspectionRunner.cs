using System.Text.Json;
using AiBot.Application;
using AiBot.Domain;
using AiBot.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Hosting;

namespace AiBot.Tests;

internal static class MailInspectionRunner
{
    public static async Task RefreshAsync(Guid id, int expectedRevision, string directory)
    {
        using var config = JsonDocument.Parse(await File.ReadAllTextAsync("src/AiBot.Web/appsettings.Local.json"));
        var connection = config.RootElement.GetProperty("ConnectionStrings").GetProperty("Postgres").GetString()!;
        var options = Options.Create(config.RootElement.TryGetProperty("MailSorting", out var section)
            ? JsonSerializer.Deserialize<MailSortingOptions>(section.GetRawText(), MailDatasetTools.Json) ?? new() : new MailSortingOptions());
        await using var db = new BotDbContext(new DbContextOptionsBuilder<BotDbContext>().UseNpgsql(connection).Options);
        using var http = new HttpClient();
        var rules = new PostgresMailRuleSettings(db, new LegacyMailRuleSource(options, Host.CreateApplicationBuilder().Environment), options);
        var sorting = new PostgresMailSorting(db, options, new MailModelSuggestions(http, options), ruleSettings: rules);
        var mail = await sorting.FindAsync(id, default) ?? throw new ArgumentException("邮件不存在。");
        if (mail.Revision != expectedRevision || mail.Review?.Confirmed == true) throw new ArgumentException("邮件版本或复核状态已变化，拒绝静默重分析。");
        if (!await sorting.ReanalyzeAsync(mail, "邮件识别改进验证", default)) throw new ArgumentException("邮件已并发更新。");
        var updated = (await sorting.FindAsync(id, default))!;
        Directory.CreateDirectory(directory);
        await using var file = new FileStream(Path.Combine(directory, $"refreshed-{id}-r{updated.Revision}.json"), FileMode.CreateNew, FileAccess.Write);
        await JsonSerializer.SerializeAsync(file, updated, new JsonSerializerOptions(MailDatasetTools.Json) { WriteIndented = true });
        Console.WriteLine(JsonSerializer.Serialize(new { id, previousRevision = expectedRevision, updated.Revision,
            fields = MailEffectiveFields.Resolve(updated.Analysis, updated.Review).ToDictionary(f => f.Key, f => f.Value.Value) }, MailDatasetTools.Json));
    }

    public static async Task RunAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        using var config = JsonDocument.Parse(await File.ReadAllTextAsync("src/AiBot.Web/appsettings.Local.json"));
        var connection = config.RootElement.GetProperty("ConnectionStrings").GetProperty("Postgres").GetString()!;
        await using var db = new BotDbContext(new DbContextOptionsBuilder<BotDbContext>().UseNpgsql(connection).Options);
        await db.Database.OpenConnectionAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY");
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = "SELECT id,subject,received_at,revision,original,analysis::text,review::text FROM ai_bot.sorted_mail ORDER BY received_at DESC LIMIT 10";
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var id = reader.GetGuid(0); var subject = reader.GetString(1); var raw = (byte[])reader.GetValue(4);
            var analysis = JsonSerializer.Deserialize<MailAnalysis>(reader.GetString(5), MailDatasetTools.Json)!;
            var review = reader.IsDBNull(6) ? null : JsonSerializer.Deserialize<MailReview>(reader.GetString(6), MailDatasetTools.Json);
            await File.WriteAllBytesAsync(Path.Combine(directory, id + ".eml"), raw);
            await File.WriteAllTextAsync(Path.Combine(directory, id + ".json"), JsonSerializer.Serialize(new {
                id, subject, revision = reader.GetInt32(3), analysis, review
            }, new JsonSerializerOptions(MailDatasetTools.Json) { WriteIndented = true }));
            Console.WriteLine(JsonSerializer.Serialize(new { id, subject, receivedAt = reader.GetFieldValue<DateTimeOffset>(2),
                revision = reader.GetInt32(3), analysis.Engine, attachments = analysis.Attachments.Select(a => new { a.Name, length = a.Preview.Length, a.Note }),
                effectiveKeys = MailEffectiveFields.Resolve(analysis, review).Keys }, MailDatasetTools.Json));
        }
    }
}
