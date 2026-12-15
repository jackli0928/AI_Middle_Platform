using System.Text.Json;
using AiBot.Application;
using AiBot.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace AiBot.Infrastructure;

public sealed partial class PostgresMailOrders
{
    private async Task<MailOrderLink[]> AllLinksAsync(Guid id, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("SELECT mail_id,segment,reason,operator,active,confirmed FROM ai_bot.mail_order_link WHERE order_id=@id ORDER BY mail_id,segment", Connection, transaction);
        command.Parameters.AddWithValue("id", id); await using var reader = await command.ExecuteReaderAsync(ct); var rows = new List<MailOrderLink>();
        while (await reader.ReadAsync(ct)) rows.Add(new(id, reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetBoolean(4), reader.GetBoolean(5)));
        return rows.ToArray();
    }

    public async Task<Guid> MergeAsync(Guid sourceId, int sourceRevision, Guid targetId, int targetRevision, string reason, string actor, CancellationToken ct)
    {
        reason = (reason ?? "").Trim();
        if (sourceId == targetId || reason.Length is 0 or > 1000) throw new InvalidMailException("请选择不同草稿并填写合并依据。");
        await db.Database.OpenConnectionAsync(ct); await using var transaction = await Connection.BeginTransactionAsync(ct);
        var drafts = new Dictionary<Guid, MailOrderDraft>();
        foreach (var id in new[] { sourceId, targetId }.Order()) drafts[id] = await LoadAsync(id, transaction, true, ct) ?? throw new InvalidMailException("草稿不存在。");
        await using (var duplicate = new NpgsqlCommand("SELECT id FROM ai_bot.mail_order_merge WHERE source_id=@source AND source_revision=@sr AND target_id=@target AND target_revision=@tr", Connection, transaction))
        {
            duplicate.Parameters.AddWithValue("source", sourceId); duplicate.Parameters.AddWithValue("target", targetId); duplicate.Parameters.AddWithValue("sr", sourceRevision); duplicate.Parameters.AddWithValue("tr", targetRevision);
            if (await duplicate.ExecuteScalarAsync(ct) is Guid existing) return existing;
        }
        var source = drafts[sourceId]; var target = drafts[targetId];
        if (source.Revision != sourceRevision || target.Revision != targetRevision || source.Scope != target.Scope || source.Status is "merged" or "cancelled" || target.Status is "merged" or "cancelled")
            throw new InvalidMailException("只允许同客户/业务范围且版本未变化的有效草稿合并。");
        if (source.Fields.Any(f => target.Fields.TryGetValue(f.Key, out var value) && !MailValueNormalizer.Equivalent(f.Key, f.Value.Value, value.Value)))
            throw new InvalidMailException("草稿字段存在冲突，请先依据原邮件更正，再合并；不会自动选取覆盖值。");
        var sourceLinks = await AllLinksAsync(sourceId, transaction, ct); var targetLinks = await AllLinksAsync(targetId, transaction, ct);
        var fields = target.Fields.ToDictionary(x => x.Key, x => x.Value); foreach (var item in source.Fields) fields.TryAdd(item.Key, item.Value);
        var mergeId = Guid.NewGuid();
        await using (var command = new NpgsqlCommand("""
            INSERT INTO ai_bot.mail_order_merge(id,source_id,target_id,source_revision,target_revision,source_before,target_before,source_links,target_links,reason,operator)
            VALUES(@id,@source,@target,@sr,@tr,@sb,@tb,@sl,@tl,@reason,@actor)
            """, Connection, transaction))
        {
            command.Parameters.AddWithValue("id", mergeId); command.Parameters.AddWithValue("source", sourceId); command.Parameters.AddWithValue("target", targetId);
            command.Parameters.AddWithValue("sr", sourceRevision); command.Parameters.AddWithValue("tr", targetRevision);
            command.Parameters.AddWithValue("sb", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(source, Json)); command.Parameters.AddWithValue("tb", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(target, Json));
            command.Parameters.AddWithValue("sl", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(sourceLinks, Json)); command.Parameters.AddWithValue("tl", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(targetLinks, Json));
            command.Parameters.AddWithValue("reason", reason); command.Parameters.AddWithValue("actor", actor); await command.ExecuteNonQueryAsync(ct);
        }
        await using (var links = new NpgsqlCommand("""
            INSERT INTO ai_bot.mail_order_link(order_id,mail_id,segment,reason,operator,active,confirmed)
            SELECT @target,mail_id,segment,reason,operator,active,confirmed FROM ai_bot.mail_order_link WHERE order_id=@source AND active
            ON CONFLICT(order_id,mail_id,segment) DO NOTHING;
            UPDATE ai_bot.mail_order_link SET active=false WHERE order_id=@source;
            UPDATE ai_bot.mail_order_draft SET status='merged',revision=revision+1,updated_at=now() WHERE id=@source;
            UPDATE ai_bot.mail_order_draft SET fields=@fields,status='draft',revision=revision+1,updated_at=now() WHERE id=@target;
            """, Connection, transaction))
        {
            links.Parameters.AddWithValue("source", sourceId); links.Parameters.AddWithValue("target", targetId); links.Parameters.AddWithValue("fields", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(fields, Json));
            await links.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct); return mergeId;
    }

    public async Task<bool> UndoMergeAsync(Guid mergeId, int sourceRevision, int targetRevision, string reason, string actor, CancellationToken ct)
    {
        reason = (reason ?? "").Trim(); if (reason.Length is 0 or > 1000) throw new InvalidMailException("请填写撤销合并依据。");
        await db.Database.OpenConnectionAsync(ct);
        Guid sourceId, targetId;
        await using (var lookup = new NpgsqlCommand("SELECT source_id,target_id FROM ai_bot.mail_order_merge WHERE id=@id", Connection))
        {
            lookup.Parameters.AddWithValue("id", mergeId); await using var reader = await lookup.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return false; sourceId = reader.GetGuid(0); targetId = reader.GetGuid(1);
        }
        await using var transaction = await Connection.BeginTransactionAsync(ct); var drafts = new Dictionary<Guid, MailOrderDraft>();
        foreach (var id in new[] { sourceId, targetId }.Order()) drafts[id] = await LoadAsync(id, transaction, true, ct) ?? throw new InvalidMailException("草稿不存在。");
        MailOrderDraft sourceBefore, targetBefore; MailOrderLink[] sourceLinks, targetLinks;
        await using (var command = new NpgsqlCommand("SELECT source_before::text,target_before::text,source_links::text,target_links::text,reverted_at FROM ai_bot.mail_order_merge WHERE id=@id FOR UPDATE", Connection, transaction))
        {
            command.Parameters.AddWithValue("id", mergeId); await using var reader = await command.ExecuteReaderAsync(ct); await reader.ReadAsync(ct);
            if (!reader.IsDBNull(4)) return true;
            sourceBefore = JsonSerializer.Deserialize<MailOrderDraft>(reader.GetString(0), Json)!; targetBefore = JsonSerializer.Deserialize<MailOrderDraft>(reader.GetString(1), Json)!;
            sourceLinks = JsonSerializer.Deserialize<MailOrderLink[]>(reader.GetString(2), Json)!; targetLinks = JsonSerializer.Deserialize<MailOrderLink[]>(reader.GetString(3), Json)!;
        }
        if (drafts[sourceId].Revision != sourceRevision || drafts[targetId].Revision != targetRevision || sourceRevision != sourceBefore.Revision + 1 || targetRevision != targetBefore.Revision + 1)
            throw new InvalidMailException("合并后已有其他操作，不能回滚旧快照，请人工补偿更正。");
        foreach (var before in new[] { sourceBefore, targetBefore })
        {
            await using var restore = new NpgsqlCommand("UPDATE ai_bot.mail_order_draft SET fields=@fields,status=@status,revision=revision+1,updated_at=now() WHERE id=@id; UPDATE ai_bot.mail_order_link SET active=false WHERE order_id=@id", Connection, transaction);
            restore.Parameters.AddWithValue("fields", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(before.Fields, Json)); restore.Parameters.AddWithValue("status", before.Status); restore.Parameters.AddWithValue("id", before.Id);
            await restore.ExecuteNonQueryAsync(ct);
        }
        foreach (var link in sourceLinks.Concat(targetLinks))
        {
            await using var restore = new NpgsqlCommand("UPDATE ai_bot.mail_order_link SET active=@active,confirmed=@confirmed,reason=@reason,operator=@actor WHERE order_id=@order AND mail_id=@mail AND segment=@segment", Connection, transaction);
            restore.Parameters.AddWithValue("active", link.Active); restore.Parameters.AddWithValue("confirmed", link.Confirmed); restore.Parameters.AddWithValue("reason", link.Reason); restore.Parameters.AddWithValue("actor", link.Operator);
            restore.Parameters.AddWithValue("order", link.OrderId); restore.Parameters.AddWithValue("mail", link.MailId); restore.Parameters.AddWithValue("segment", link.Segment); await restore.ExecuteNonQueryAsync(ct);
        }
        await using (var audit = new NpgsqlCommand("UPDATE ai_bot.mail_order_merge SET reverted_at=now(),reverted_by=@actor,revert_reason=@reason WHERE id=@id", Connection, transaction))
        { audit.Parameters.AddWithValue("id", mergeId); audit.Parameters.AddWithValue("actor", actor); audit.Parameters.AddWithValue("reason", reason); await audit.ExecuteNonQueryAsync(ct); }
        await transaction.CommitAsync(ct); return true;
    }
}
