using System.Text.Json;
using AiBot.Application;
using AiBot.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AiBot.Infrastructure;

public sealed class PostgresMailRevisions(BotDbContext db) : IMailRevisions
{
    public async Task<IReadOnlyList<MailRevision>> ListAsync(Guid mailId, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT revision, analysis::text, review::text, action, operator, at
            FROM ai_bot.mail_sorting_revision WHERE mail_id = @id ORDER BY revision DESC LIMIT 100
            """, (NpgsqlConnection)db.Database.GetDbConnection());
        command.Parameters.AddWithValue("id", mailId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var rows = new List<MailRevision>();
        while (await reader.ReadAsync(ct)) rows.Add(new(reader.GetInt32(0), JsonSerializer.Deserialize<MailAnalysis>(reader.GetString(1), json)!,
            reader.IsDBNull(2) ? null : JsonSerializer.Deserialize<MailReview>(reader.GetString(2), json), reader.GetString(3), reader.GetString(4), reader.GetFieldValue<DateTimeOffset>(5)));
        return rows;
    }
}
