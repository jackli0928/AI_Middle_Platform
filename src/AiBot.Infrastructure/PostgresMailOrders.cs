using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AiBot.Application;
using AiBot.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace AiBot.Infrastructure;

public sealed partial class PostgresMailOrders(BotDbContext db, IMailSorting sorting) : IMailOrders
{
    private NpgsqlConnection Connection => (NpgsqlConnection)db.Database.GetDbConnection();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string Columns = "id, scope, title, revision, status, fields::text, updated_at";

    private static MailOrderDraft ReadDraft(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetInt32(3),
        r.GetString(4), JsonSerializer.Deserialize<Dictionary<string, MailOrderValue>>(r.GetString(5), Json)!, r.GetFieldValue<DateTimeOffset>(6));

    public async Task<IReadOnlyList<MailOrderDraft>> ListAsync(string? scope, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand($"SELECT {Columns} FROM ai_bot.mail_order_draft WHERE @scope = '' OR scope = @scope ORDER BY updated_at DESC, id LIMIT 100", Connection);
        command.Parameters.AddWithValue("scope", (scope ?? "").Trim());
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<MailOrderDraft>();
        while (await reader.ReadAsync(ct)) rows.Add(ReadDraft(reader));
        return rows;
    }

    private async Task<MailOrderDraft?> LoadAsync(Guid id, NpgsqlTransaction? transaction, bool locked, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand($"SELECT {Columns} FROM ai_bot.mail_order_draft WHERE id = @id" + (locked ? " FOR UPDATE" : ""), Connection, transaction);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadDraft(reader) : null;
    }

    public async Task<MailOrderDetails?> FindAsync(Guid id, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        var draft = await LoadAsync(id, null, false, ct);
        if (draft is null) return null;
        var events = new List<MailOrderEvent>();
        await using (var command = new NpgsqlCommand("""
            SELECT id, mail_id, mail_revision, segment, kind, status, expected_revision, changes::text, operator, created_at, applied_by, decided_at, applied_revision, reverts_event
            FROM ai_bot.mail_order_event WHERE order_id = @id ORDER BY created_at DESC, id LIMIT 200
            """, Connection))
        {
            command.Parameters.AddWithValue("id", id);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) events.Add(new(reader.GetGuid(0), id, reader.GetGuid(1), reader.GetInt32(2), reader.GetString(3), reader.GetString(4),
                reader.GetString(5), reader.GetInt32(6), JsonSerializer.Deserialize<MailOrderChange[]>(reader.GetString(7), Json)!, reader.GetString(8),
                reader.GetFieldValue<DateTimeOffset>(9), reader.IsDBNull(10) ? null : reader.GetString(10), reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11),
                reader.IsDBNull(12) ? null : reader.GetInt32(12), reader.IsDBNull(13) ? null : reader.GetGuid(13)));
        }
        var links = new List<MailOrderLink>();
        await using (var command = new NpgsqlCommand("SELECT mail_id, segment, reason, operator,active,confirmed FROM ai_bot.mail_order_link WHERE order_id = @id ORDER BY mail_id, segment LIMIT 200", Connection))
        {
            command.Parameters.AddWithValue("id", id);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) links.Add(new(id, reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetBoolean(4), reader.GetBoolean(5)));
        }
        var merges = new List<MailOrderMerge>();
        await using (var command = new NpgsqlCommand("SELECT id,source_id,target_id,source_revision+1,target_revision+1,reason,operator,reverted_at IS NOT NULL FROM ai_bot.mail_order_merge WHERE source_id=@id OR target_id=@id ORDER BY created_at DESC LIMIT 20", Connection))
        {
            command.Parameters.AddWithValue("id", id); await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) merges.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetInt32(3), reader.GetInt32(4), reader.GetString(5), reader.GetString(6), reader.GetBoolean(7)));
        }
        return new(draft, events, links) { Merges = merges,
            MergeTargets = (await ListAsync(draft.Scope, ct)).Where(d => d.Id != id && d.Status is not ("cancelled" or "merged")).ToArray() };
    }

    public async Task<Guid> CreateAsync(string scope, string title, string actor, CancellationToken ct, Guid? creationKey = null)
    {
        scope = (scope ?? "").Trim(); title = (title ?? "").Trim();
        if (scope.Length is 0 or > 150 || title.Length is 0 or > 200) throw new InvalidMailException("请填写客户/业务范围（最多150字）和草稿名称（最多200字）。");
        await db.Database.OpenConnectionAsync(ct);
        var id = Guid.NewGuid();
        var key = creationKey ?? Guid.NewGuid();
        await using var command = new NpgsqlCommand("INSERT INTO ai_bot.mail_order_draft(id, creation_key, created_by, scope, title) VALUES (@id, @key, @actor, @scope, @title) ON CONFLICT(creation_key) DO NOTHING", Connection);
        command.Parameters.AddWithValue("id", id); command.Parameters.AddWithValue("scope", scope); command.Parameters.AddWithValue("title", title);
        command.Parameters.AddWithValue("key", key); command.Parameters.AddWithValue("actor", actor);
        await command.ExecuteNonQueryAsync(ct);
        await using var find = new NpgsqlCommand("SELECT id FROM ai_bot.mail_order_draft WHERE creation_key=@key", Connection);
        find.Parameters.AddWithValue("key", key);
        return (Guid)(await find.ExecuteScalarAsync(ct))!;
    }

    public async Task<Guid> ProposeAsync(Guid orderId, int expectedRevision, Guid mailId, int mailRevision, string segment,
        string reason, string kind, IReadOnlyDictionary<string, string> selected, string actor, CancellationToken ct)
    {
        segment = (segment ?? "").Trim(); reason = (reason ?? "").Trim();
        if (segment.Length is 0 or > 80 || reason.Length is 0 or > 1000) throw new InvalidMailException("请填写票段标识和关联依据；多票邮件应为每票分别填写标识和字段。");
        if (kind is not ("supplement" or "change" or "confirm" or "cancel")) throw new InvalidMailException("无效的订单动作。");
        if (kind is "cancel" or "confirm" && selected.Count > 0) throw new InvalidMailException("确认或取消动作不同时修改字段，请单独提交变更。");
        var mail = await sorting.FindAsync(mailId, ct) ?? throw new InvalidMailException("邮件不存在。");
        if (mail.Revision != mailRevision) throw new InvalidMailException("来源邮件已更新，请重新载入。");
        var chosen = new Dictionary<string, MailOrderValue>(StringComparer.Ordinal);
        foreach (var (key, raw) in selected.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            var definition = MailFieldCatalog.Fields.SingleOrDefault(f => f.Key == key);
            if (definition is null || raw.Length is 0 or > 1500 || mail.Review?.ClearedFields.Contains(key) == true)
                throw new InvalidMailException("存在无效或已清空的来源字段。");
            MailCandidate? evidence = null;
            var aiSegment = mail.Analysis.AiSegments.FirstOrDefault(s => s.Label == segment);
            if (aiSegment is not null)
            {
                if (aiSegment.OrderId is { } target && target != orderId) throw new InvalidMailException("AI票段指向另一已关联订单，请先人工核对。");
                evidence = aiSegment.Fields.FirstOrDefault(f => f.Key == key)?.Candidates.FirstOrDefault(c => MailValueNormalizer.Equivalent(key, c.Value, raw));
                if (evidence is null) throw new InvalidMailException("字段不属于当前AI票段，不能跨票复制。");
            }
            if (mail.Review?.Confirmed == true && mail.Review.Fields.TryGetValue(key, out var manual) && manual == raw)
                evidence = new(raw, "人工确认", manual);
            evidence ??= mail.Analysis.Fields.FirstOrDefault(f => f.Key == key)?.Candidates.FirstOrDefault(c => MailValueNormalizer.Equivalent(key, c.Value, raw));
            if (evidence is null) throw new InvalidMailException($"{definition.Label}必须从邮件候选或已确认人工值中选择。");
            var value = MailValueNormalizer.NormalizeField(definition, raw);
            if (!MailValueNormalizer.IsValid(definition, value)) throw new InvalidMailException($"{definition.Label}格式无效。");
            chosen[key] = new(value, mailId, mailRevision, evidence.Source, evidence.Evidence);
        }
        if (kind is "change" or "supplement" && chosen.Count == 0) throw new InvalidMailException("至少选择一个有证据的字段。");
        var payload = JsonSerializer.Serialize(new { kind, expectedRevision, reason, chosen }, Json);
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
        await using var transaction = await Connection.BeginTransactionAsync(ct);
        var draft = await LoadAsync(orderId, transaction, true, ct) ?? throw new InvalidMailException("订单草稿不存在。");
        // Retry of the same proposal returns its original event even after it has been applied.
        await using (var duplicate = new NpgsqlCommand("""
            SELECT id FROM ai_bot.mail_order_event WHERE order_id=@order AND mail_id=@mail AND mail_revision=@mailRevision AND segment=@segment AND fingerprint=@fingerprint
            """, Connection, transaction))
        {
            duplicate.Parameters.AddWithValue("order", orderId); duplicate.Parameters.AddWithValue("mail", mailId);
            duplicate.Parameters.AddWithValue("mailRevision", mailRevision); duplicate.Parameters.AddWithValue("segment", segment); duplicate.Parameters.AddWithValue("fingerprint", fingerprint);
            if (await duplicate.ExecuteScalarAsync(ct) is Guid existing) { await transaction.CommitAsync(ct); return existing; }
        }
        if (draft.Revision != expectedRevision || draft.Status is "cancelled" or "merged") throw new InvalidMailException("草稿已更新、合并或取消，请重新载入。");
        await EnsureMailRevisionAsync(mailId, mailRevision, transaction, ct);
        var changes = chosen.Select(x => new MailOrderChange(x.Key, draft.Fields.GetValueOrDefault(x.Key)?.Value, x.Value)).ToArray();
        if (kind == "supplement" && changes.Any(c => c.Before is not null && c.Before != c.After!.Value))
            throw new InvalidMailException("补充动作不能覆盖已有值，请选择变更并核对差异。");
        await using (var link = new NpgsqlCommand("""
            INSERT INTO ai_bot.mail_order_link(order_id,mail_id,segment,reason,operator) VALUES(@order,@mail,@segment,@reason,@actor)
            ON CONFLICT(order_id,mail_id,segment) DO NOTHING
            """, Connection, transaction))
        {
            link.Parameters.AddWithValue("order", orderId); link.Parameters.AddWithValue("mail", mailId); link.Parameters.AddWithValue("segment", segment);
            link.Parameters.AddWithValue("reason", reason); link.Parameters.AddWithValue("actor", actor); await link.ExecuteNonQueryAsync(ct);
        }
        var eventId = Guid.NewGuid();
        await using (var command = new NpgsqlCommand("""
            INSERT INTO ai_bot.mail_order_event(id,order_id,mail_id,mail_revision,segment,kind,expected_revision,changes,fingerprint,operator)
            VALUES(@id,@order,@mail,@mailRevision,@segment,@kind,@revision,@changes,@fingerprint,@actor)
            """, Connection, transaction))
        {
            command.Parameters.AddWithValue("id", eventId); command.Parameters.AddWithValue("order", orderId); command.Parameters.AddWithValue("mail", mailId);
            command.Parameters.AddWithValue("mailRevision", mailRevision); command.Parameters.AddWithValue("segment", segment); command.Parameters.AddWithValue("kind", kind);
            command.Parameters.AddWithValue("revision", expectedRevision); command.Parameters.AddWithValue("changes", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(changes, Json));
            command.Parameters.AddWithValue("fingerprint", fingerprint); command.Parameters.AddWithValue("actor", actor); await command.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return eventId;
    }

    private async Task EnsureMailRevisionAsync(Guid mailId, int revision, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("SELECT revision FROM ai_bot.sorted_mail WHERE id=@id FOR SHARE", Connection, transaction);
        command.Parameters.AddWithValue("id", mailId);
        if (await command.ExecuteScalarAsync(ct) is not int current || current != revision) throw new InvalidMailException("来源邮件已更新，请重新生成建议。");
    }

    public async Task<bool> DecideAsync(Guid orderId, Guid eventId, int expectedRevision, bool apply, string actor, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        await using var transaction = await Connection.BeginTransactionAsync(ct);
        var draft = await LoadAsync(orderId, transaction, true, ct);
        if (draft is null) return false;
        string status, kind; int revision, mailRevision; Guid mailId; MailOrderChange[] changes;
        await using (var command = new NpgsqlCommand("SELECT status,kind,expected_revision,mail_id,mail_revision,changes::text FROM ai_bot.mail_order_event WHERE id=@id AND order_id=@order FOR UPDATE", Connection, transaction))
        {
            command.Parameters.AddWithValue("id", eventId); command.Parameters.AddWithValue("order", orderId);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return false;
            status = reader.GetString(0); kind = reader.GetString(1); revision = reader.GetInt32(2); mailId = reader.GetGuid(3); mailRevision = reader.GetInt32(4);
            changes = JsonSerializer.Deserialize<MailOrderChange[]>(reader.GetString(5), Json)!;
        }
        if (status != "proposed") return status == (apply ? "applied" : "rejected");
        if (apply)
        {
            if (draft.Revision != expectedRevision || revision != expectedRevision || draft.Status is "cancelled" or "merged") return false;
            await using (var link = new NpgsqlCommand("SELECT active FROM ai_bot.mail_order_link WHERE order_id=@order AND mail_id=@mail AND segment=(SELECT segment FROM ai_bot.mail_order_event WHERE id=@event)", Connection, transaction))
            {
                link.Parameters.AddWithValue("order", orderId); link.Parameters.AddWithValue("mail", mailId); link.Parameters.AddWithValue("event", eventId);
                if (await link.ExecuteScalarAsync(ct) is not true) throw new InvalidMailException("关联已解除，不能应用旧建议。");
            }
            await EnsureMailRevisionAsync(mailId, mailRevision, transaction, ct);
            var fields = draft.Fields.ToDictionary(x => x.Key, x => x.Value);
            foreach (var change in changes)
            {
                if (fields.GetValueOrDefault(change.Key)?.Value != change.Before) return false;
                if (change.After is null) fields.Remove(change.Key); else fields[change.Key] = change.After;
            }
            if (kind == "confirm" && MailFieldCatalog.Fields.Where(f => f.RequiredForBooking).Any(f => !fields.ContainsKey(f.Key)))
                throw new InvalidMailException("订单必填字段尚未齐全，只能保存草稿，不能确认订单资料。");
            var nextStatus = kind == "cancel" ? "cancelled" : kind == "confirm" ? "confirmed" : "draft";
            await using var update = new NpgsqlCommand("UPDATE ai_bot.mail_order_draft SET fields=@fields,status=@status,revision=revision+1,updated_at=now() WHERE id=@id", Connection, transaction);
            update.Parameters.AddWithValue("fields", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(fields, Json));
            update.Parameters.AddWithValue("status", nextStatus); update.Parameters.AddWithValue("id", orderId); await update.ExecuteNonQueryAsync(ct);
        }
        await using (var command = new NpgsqlCommand("""
            UPDATE ai_bot.mail_order_event SET status=@status,applied_by=@actor,decided_at=now(),
              before_fields=CASE WHEN @apply THEN @before ELSE NULL END,previous_status=CASE WHEN @apply THEN @previous ELSE NULL END,
              applied_revision=CASE WHEN @apply THEN @revision ELSE NULL END WHERE id=@id
            """, Connection, transaction))
        {
            command.Parameters.AddWithValue("status", apply ? "applied" : "rejected"); command.Parameters.AddWithValue("actor", actor); command.Parameters.AddWithValue("id", eventId);
            command.Parameters.AddWithValue("apply", apply); command.Parameters.AddWithValue("before", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(draft.Fields, Json));
            command.Parameters.AddWithValue("previous", draft.Status); command.Parameters.AddWithValue("revision", draft.Revision + 1);
            await command.ExecuteNonQueryAsync(ct);
        }
        if (apply)
        {
            await using var link = new NpgsqlCommand("UPDATE ai_bot.mail_order_link SET confirmed=true WHERE order_id=@order AND mail_id=@mail AND segment=(SELECT segment FROM ai_bot.mail_order_event WHERE id=@event)", Connection, transaction);
            link.Parameters.AddWithValue("order", orderId); link.Parameters.AddWithValue("mail", mailId); link.Parameters.AddWithValue("event", eventId); await link.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return true;
    }
}
