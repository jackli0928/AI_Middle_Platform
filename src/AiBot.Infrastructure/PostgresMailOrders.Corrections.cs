using System.Text.Json;
using AiBot.Application;
using AiBot.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace AiBot.Infrastructure;

public sealed partial class PostgresMailOrders
{
    private static readonly string[] IdentityKeys = ["internal_reference", "reference", "mawb", "hawb", "booking"];

    public async Task<IReadOnlyList<MailOrderMatch>> SuggestAsync(Guid mailId, string scope, CancellationToken ct)
    {
        scope = (scope ?? "").Trim();
        if (scope.Length is 0 or > 150) return [];
        var mail = await sorting.FindAsync(mailId, ct);
        if (mail is null) return [];
        var values = MailEffectiveFields.Resolve(mail.Analysis, mail.Review, confirmedOnly: true);
        var identities = values.Where(x => IdentityKeys.Contains(x.Key)).ToDictionary(x => x.Key, x => x.Value.Value);
        if (identities.Count == 0) return [];
        await db.Database.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand($"""
            SELECT {Columns} FROM ai_bot.mail_order_draft d WHERE scope=@scope AND status NOT IN ('cancelled','merged')
              AND EXISTS(SELECT 1 FROM jsonb_each_text(@identities) i WHERE upper(d.fields->i.key->>'value')=upper(i.value))
            ORDER BY updated_at DESC,id LIMIT 50
            """, Connection);
        command.Parameters.AddWithValue("scope", scope); command.Parameters.AddWithValue("identities", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(identities, Json));
        await using var reader = await command.ExecuteReaderAsync(ct);
        var matches = new List<MailOrderMatch>();
        while (await reader.ReadAsync(ct))
        {
            var draft = ReadDraft(reader);
            var common = IdentityKeys.Where(k => identities.ContainsKey(k) && draft.Fields.ContainsKey(k)).ToArray();
            var matching = common.Where(k => MailValueNormalizer.Equivalent(k, identities[k], draft.Fields[k].Value)).ToArray();
            var conflicts = common.Except(matching).ToArray();
            if (matching.Length > 0) matches.Add(new(draft.Id, draft.Scope, draft.Title, matching, conflicts));
        }
        return matches;
    }

    public async Task<bool> SetLinkAsync(Guid orderId, int revision, Guid mailId, int mailRevision, string segment, bool active, string reason, string actor, CancellationToken ct)
    {
        segment = (segment ?? "").Trim(); reason = (reason ?? "").Trim();
        if (segment.Length is 0 or > 80 || reason.Length is 0 or > 1000) throw new InvalidMailException("请填写票段标识及关联/解除依据。");
        await db.Database.OpenConnectionAsync(ct);
        await using var transaction = await Connection.BeginTransactionAsync(ct);
        var draft = await LoadAsync(orderId, transaction, true, ct);
        if (draft is null || draft.Revision != revision || draft.Status == "merged") return false;
        await EnsureMailRevisionAsync(mailId, mailRevision, transaction, ct);
        await using (var previous = new NpgsqlCommand("""
            INSERT INTO ai_bot.mail_order_link_audit(order_id,mail_id,segment,active,reason,operator)
            SELECT order_id,mail_id,segment,active,reason,operator FROM ai_bot.mail_order_link WHERE order_id=@order AND mail_id=@mail AND segment=@segment
            """, Connection, transaction))
        {
            previous.Parameters.AddWithValue("order", orderId); previous.Parameters.AddWithValue("mail", mailId); previous.Parameters.AddWithValue("segment", segment);
            await previous.ExecuteNonQueryAsync(ct);
        }
        await using (var command = new NpgsqlCommand("""
            INSERT INTO ai_bot.mail_order_link(order_id,mail_id,segment,reason,operator,active,confirmed)
            VALUES(@order,@mail,@segment,@reason,@actor,@active,true)
            ON CONFLICT(order_id,mail_id,segment) DO UPDATE SET active=@active,confirmed=true,reason=@reason,operator=@actor
            """, Connection, transaction))
        {
            command.Parameters.AddWithValue("order", orderId); command.Parameters.AddWithValue("mail", mailId); command.Parameters.AddWithValue("segment", segment);
            command.Parameters.AddWithValue("reason", reason); command.Parameters.AddWithValue("actor", actor); command.Parameters.AddWithValue("active", active);
            await command.ExecuteNonQueryAsync(ct);
        }
        await using (var audit = new NpgsqlCommand("INSERT INTO ai_bot.mail_order_link_audit(order_id,mail_id,segment,active,reason,operator) VALUES(@order,@mail,@segment,@active,@reason,@actor)", Connection, transaction))
        {
            audit.Parameters.AddWithValue("order", orderId); audit.Parameters.AddWithValue("mail", mailId); audit.Parameters.AddWithValue("segment", segment);
            audit.Parameters.AddWithValue("active", active); audit.Parameters.AddWithValue("reason", reason); audit.Parameters.AddWithValue("actor", actor); await audit.ExecuteNonQueryAsync(ct);
        }
        await using (var update = new NpgsqlCommand("UPDATE ai_bot.mail_order_draft SET revision=revision+1,updated_at=now() WHERE id=@id", Connection, transaction))
        { update.Parameters.AddWithValue("id", orderId); await update.ExecuteNonQueryAsync(ct); }
        await transaction.CommitAsync(ct);
        return true;
    }

    public async Task<Guid> RevertAsync(Guid orderId, Guid eventId, int revision, string reason, string actor, CancellationToken ct)
    {
        reason = (reason ?? "").Trim();
        if (reason.Length is 0 or > 1000) throw new InvalidMailException("请填写撤销依据。");
        await db.Database.OpenConnectionAsync(ct);
        await using var transaction = await Connection.BeginTransactionAsync(ct);
        var draft = await LoadAsync(orderId, transaction, true, ct) ?? throw new InvalidMailException("草稿不存在。");
        await using (var duplicate = new NpgsqlCommand("SELECT id FROM ai_bot.mail_order_event WHERE reverts_event=@id AND order_id=@order", Connection, transaction))
        {
            duplicate.Parameters.AddWithValue("id", eventId); duplicate.Parameters.AddWithValue("order", orderId);
            if (await duplicate.ExecuteScalarAsync(ct) is Guid existing) return existing;
        }
        Dictionary<string, MailOrderValue> before; string previous, segment; Guid mailId; int mailRevision;
        await using (var command = new NpgsqlCommand("SELECT before_fields::text,previous_status,applied_revision,mail_id,mail_revision,segment,status,kind FROM ai_bot.mail_order_event WHERE id=@id AND order_id=@order FOR UPDATE", Connection, transaction))
        {
            command.Parameters.AddWithValue("id", eventId); command.Parameters.AddWithValue("order", orderId);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct) || reader.IsDBNull(0) || reader.IsDBNull(2) || reader.GetString(6) != "applied" || reader.GetString(7) == "revert")
                throw new InvalidMailException("此事件没有可撤销快照，或不允许重复补偿。");
            if (draft.Revision != revision || reader.GetInt32(2) != revision) throw new InvalidMailException("只能撤销最后应用且未被后续操作改变的事件；请用新变更更正旧数据。");
            before = JsonSerializer.Deserialize<Dictionary<string, MailOrderValue>>(reader.GetString(0), Json)!;
            previous = reader.GetString(1); mailId = reader.GetGuid(3); mailRevision = reader.GetInt32(4); segment = reader.GetString(5);
        }
        var changes = draft.Fields.Keys.Concat(before.Keys).Distinct().Where(k => draft.Fields.GetValueOrDefault(k) != before.GetValueOrDefault(k))
            .Select(k => new MailOrderChange(k, draft.Fields.GetValueOrDefault(k)?.Value, before.GetValueOrDefault(k))).ToArray();
        var id = Guid.NewGuid();
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO ai_bot.mail_order_event(id,order_id,mail_id,mail_revision,segment,kind,status,expected_revision,changes,fingerprint,operator,applied_by,decided_at,before_fields,previous_status,applied_revision,reverts_event)
            VALUES(@id,@order,@mail,@mailRevision,@segment,'revert','applied',@revision,@changes,@fingerprint,@actor,@actor,now(),@before,@previous,@next,@target)
            """, Connection, transaction))
        {
            insert.Parameters.AddWithValue("id", id); insert.Parameters.AddWithValue("order", orderId); insert.Parameters.AddWithValue("mail", mailId);
            insert.Parameters.AddWithValue("mailRevision", mailRevision); insert.Parameters.AddWithValue("segment", segment); insert.Parameters.AddWithValue("revision", revision);
            insert.Parameters.AddWithValue("changes", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(changes, Json)); insert.Parameters.AddWithValue("fingerprint", "revert:" + eventId + ":" + reason);
            insert.Parameters.AddWithValue("actor", actor); insert.Parameters.AddWithValue("before", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(draft.Fields, Json));
            insert.Parameters.AddWithValue("previous", draft.Status); insert.Parameters.AddWithValue("next", revision + 1); insert.Parameters.AddWithValue("target", eventId); await insert.ExecuteNonQueryAsync(ct);
        }
        await using (var update = new NpgsqlCommand("UPDATE ai_bot.mail_order_draft SET fields=@fields,status=@status,revision=revision+1,updated_at=now() WHERE id=@id", Connection, transaction))
        {
            update.Parameters.AddWithValue("fields", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(before, Json)); update.Parameters.AddWithValue("status", previous);
            update.Parameters.AddWithValue("id", orderId); await update.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return id;
    }
}
