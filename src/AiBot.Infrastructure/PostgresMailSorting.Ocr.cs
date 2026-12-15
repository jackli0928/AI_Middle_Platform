using AiBot.Application;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using System.Text.Json;

namespace AiBot.Infrastructure;

public sealed partial class PostgresMailSorting
{
    public async Task<MailOcrResult> RecognizeAttachmentAsync(Guid mailId, int revision, int attachmentIndex, string actor, CancellationToken ct)
    {
        var mail = await FindAsync(mailId, ct) ?? throw new InvalidMailException("邮件不存在。");
        if (mail.Revision != revision) throw new InvalidMailException("邮件已更新，请重新载入。");
        var settings = await ReadRulesAsync(ct);
        if (settings?.OcrModelId is not { } modelId || models is null || ocrClient is null) throw new InvalidMailException("请先在邮件规则中选择支持图片/PDF的OCR模型。");
        var endpoint = await models.ModelByIdAsync(modelId, ct) ?? throw new InvalidMailException("OCR模型已删除。");
        var attachment = await AttachmentAsync(mailId, attachmentIndex, ct) ?? throw new InvalidMailException("附件不存在。");
        var regions = await ocrClient.RecognizeAsync(endpoint, attachment.Data, ct);
        var id = Guid.NewGuid();
        await using var transaction = await Connection.BeginTransactionAsync(ct);
        await using (var guard = new NpgsqlCommand("SELECT revision FROM ai_bot.sorted_mail WHERE id=@id FOR SHARE", Connection, transaction))
        {
            guard.Parameters.AddWithValue("id", mailId);
            if (await guard.ExecuteScalarAsync(ct) is not int current || current != revision) throw new InvalidMailException("OCR期间邮件已更新，请重新核对来源。");
        }
        await using (var command = new NpgsqlCommand("INSERT INTO ai_bot.mail_ocr_result(id,mail_id,mail_revision,attachment_index,model_id,regions,operator) VALUES(@id,@mail,@revision,@index,@model,@regions,@actor)", Connection, transaction))
        {
            command.Parameters.AddWithValue("id", id); command.Parameters.AddWithValue("mail", mailId); command.Parameters.AddWithValue("revision", revision);
            command.Parameters.AddWithValue("index", attachmentIndex); command.Parameters.AddWithValue("model", modelId);
            command.Parameters.AddWithValue("regions", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(regions, Json)); command.Parameters.AddWithValue("actor", actor);
            await command.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return new(id, mailId, revision, attachmentIndex, modelId, regions, DateTimeOffset.UtcNow);
    }

    public async Task<IReadOnlyList<MailOcrResult>> OcrResultsAsync(Guid mailId, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand("SELECT id,mail_revision,attachment_index,model_id,regions::text,created_at FROM ai_bot.mail_ocr_result WHERE mail_id=@id ORDER BY created_at DESC LIMIT 20", Connection);
        command.Parameters.AddWithValue("id", mailId); await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<MailOcrResult>();
        while (await reader.ReadAsync(ct)) rows.Add(new(reader.GetGuid(0), mailId, reader.GetInt32(1), reader.GetInt32(2), reader.GetGuid(3),
            JsonSerializer.Deserialize<MailOcrRegion[]>(reader.GetString(4), Json)!, reader.GetFieldValue<DateTimeOffset>(5)));
        return rows;
    }
}
