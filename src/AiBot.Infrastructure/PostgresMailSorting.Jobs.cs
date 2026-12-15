using System.Security.Cryptography;
using AiBot.Application;
using AiBot.Domain;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using Npgsql;
using NpgsqlTypes;
using System.Text.Json;

namespace AiBot.Infrastructure;

public sealed partial class PostgresMailSorting
{
    public async Task<Guid> ReceiveAsync(byte[] raw, string source, string actor, string? category, CancellationToken ct)
    {
        var snapshot = await ReadRulesAsync(ct);
        // A mailbox category is a routing preference, not an explicit human lock.
        if (snapshot?.RouteAsHint == true) category = null;
        if (snapshot?.AsyncAnalysis != true) return await ImportAsync(raw, source, actor, category, ct);
        var mime = MailMessageReader.Read(raw);
        var fingerprint = string.IsNullOrWhiteSpace(mime.MessageId) ? "raw:" + Convert.ToHexString(SHA256.HashData(raw)) : MessageKey(mime.MessageId);
        await db.Database.OpenConnectionAsync(ct);
        if (await FindFingerprintAsync(fingerprint, ct) is { } existing) return existing;
        var route = await RouteAsync(mime, snapshot, ct);
        var fixedCategory = MailSorting.Categories.ContainsKey(category ?? "") ? category : snapshot.RouteAsHint ? null : route;
        var id = Guid.NewGuid();
        var pending = new MailAnalysis(fixedCategory ?? "review", MailMessageReader.Body(mime),
            MailFieldCatalog.Fields.Select(f => new MailField(f.Key, f.Label, [])).ToArray(), [], "等待后台分析", []) {
                RuleVersion = snapshot.Version, Classification = new(route, "review", [], fixedCategory, fixedCategory is null ? "none" : "route") };
        await using var transaction = await Connection.BeginTransactionAsync(ct);
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO ai_bot.sorted_mail(id,fingerprint,subject,sender,source,received_at,original,analysis,fixed_category)
            VALUES(@id,@fingerprint,@subject,@sender,@source,now(),@raw,@analysis,@category) ON CONFLICT(fingerprint) DO NOTHING
            """, Connection, transaction))
        {
            insert.Parameters.AddWithValue("id", id); insert.Parameters.AddWithValue("fingerprint", fingerprint);
            insert.Parameters.AddWithValue("subject", string.IsNullOrWhiteSpace(mime.Subject) ? "（无主题）" : MailMessageReader.Trim(mime.Subject, 1000));
            insert.Parameters.AddWithValue("sender", MailMessageReader.Trim(mime.From.ToString(), 1000)); insert.Parameters.AddWithValue("source", source);
            insert.Parameters.AddWithValue("raw", raw); insert.Parameters.AddWithValue("analysis", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(pending, Json));
            insert.Parameters.AddWithValue("category", NpgsqlDbType.Text, (object?)fixedCategory ?? DBNull.Value);
            if (await insert.ExecuteNonQueryAsync(ct) == 0)
            {
                await transaction.RollbackAsync(ct);
                return (await FindFingerprintAsync(fingerprint, ct))!.Value;
            }
        }
        await using (var job = new NpgsqlCommand("INSERT INTO ai_bot.mail_analysis_job(id,mail_id,expected_revision,rules) VALUES(@id,@mail,0,@rules)", Connection, transaction))
        {
            job.Parameters.AddWithValue("id", Guid.NewGuid()); job.Parameters.AddWithValue("mail", id);
            job.Parameters.AddWithValue("rules", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(snapshot, Json)); await job.ExecuteNonQueryAsync(ct);
        }
        await AddAuditAsync(transaction, id, "原件入库并排队", actor, ct);
        await transaction.CommitAsync(ct);
        return id;
    }

    public async Task<IReadOnlyList<MailAnalysisJob>> JobsAsync(Guid mailId, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand("SELECT id,expected_revision,status,attempts,last_error,created_at,finished_at FROM ai_bot.mail_analysis_job WHERE mail_id=@id ORDER BY created_at DESC LIMIT 20", Connection);
        command.Parameters.AddWithValue("id", mailId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<MailAnalysisJob>();
        while (await reader.ReadAsync(ct)) rows.Add(new(reader.GetGuid(0), mailId, reader.GetInt32(1), reader.GetString(2), reader.GetInt32(3), reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.GetFieldValue<DateTimeOffset>(5), reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6)));
        return rows;
    }

    public async Task<bool> RetryJobAsync(Guid mailId, Guid jobId, int revision, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand("""
            UPDATE ai_bot.mail_analysis_job j SET status='pending',attempts=0,last_error=NULL,next_at=now(),finished_at=NULL
            FROM ai_bot.sorted_mail m WHERE j.id=@job AND j.mail_id=@mail AND m.id=j.mail_id AND m.revision=@revision
            AND j.expected_revision=m.revision AND j.status='failed'
            """, Connection);
        command.Parameters.AddWithValue("job", jobId); command.Parameters.AddWithValue("mail", mailId); command.Parameters.AddWithValue("revision", revision);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<bool> ProcessNextAsync(CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        var token = Guid.NewGuid(); Guid jobId, mailId; int expected, attempts; string rulesJson;
        await using (var claim = await Connection.BeginTransactionAsync(ct))
        {
            await using (var expire = new NpgsqlCommand("""
                UPDATE ai_bot.mail_analysis_job SET status='failed',last_error='LeaseExpired',finished_at=now(),lease_token=NULL,lease_until=NULL
                WHERE status='running' AND lease_until<now() AND attempts>=3
                """, Connection, claim)) await expire.ExecuteNonQueryAsync(ct);
            await using var command = new NpgsqlCommand("""
                WITH candidate AS (
                    SELECT id FROM ai_bot.mail_analysis_job
                    WHERE attempts<3 AND ((status='pending' AND next_at<=now()) OR (status='running' AND lease_until<now()))
                    ORDER BY created_at,id FOR UPDATE SKIP LOCKED LIMIT 1
                ) UPDATE ai_bot.mail_analysis_job j SET status='running',attempts=attempts+1,lease_token=@token,lease_until=now()+interval '5 minutes'
                FROM candidate c WHERE j.id=c.id RETURNING j.id,j.mail_id,j.expected_revision,j.rules::text,j.attempts
                """, Connection, claim);
            command.Parameters.AddWithValue("token", token);
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                if (!await reader.ReadAsync(ct)) { await reader.CloseAsync(); await claim.CommitAsync(ct); return false; }
                jobId = reader.GetGuid(0); mailId = reader.GetGuid(1); expected = reader.GetInt32(2);
                rulesJson = reader.GetString(3); attempts = reader.GetInt32(4);
            }
            await claim.CommitAsync(ct);
        }
        try
        {
            var snapshot = JsonSerializer.Deserialize<MailRuleSnapshot>(rulesJson, Json) ?? throw new InvalidMailException("任务规则快照无效。");
            var mail = await FindAsync(mailId, ct);
            if (mail is null || mail.Revision != expected) { await FinishJobAsync(jobId, token, "superseded", null, ct); return true; }
            var raw = await OriginalAsync(mailId, ct) ?? throw new InvalidMailException("原件缺失。");
            var mime = MailMessageReader.Read(raw);
            var category = mail.Analysis.Classification?.LockedCategory;
            var analysis = await AnalyzeAsync(raw, mime, category, mail.Fingerprint, snapshot, ct,
                route: mail.Analysis.Classification?.RoutingCategory, lockSource: "route");
            if (snapshot is { AutoUseRecognitionModel: true, RecognitionModelId: { } modelId })
            {
                try
                {
                    if (configuredModel is null) throw new InvalidMailException("邮件模型服务未配置。");
                    analysis = await configuredModel.SuggestAsync(modelId, mail, analysis, category, ct);
                }
                catch (InvalidMailException ex) { analysis = analysis with { Engine = analysis.Engine + " · 自动AI不可用，保留规则结果", RecognitionModelId = modelId,
                    Warnings = analysis.Warnings.Append(ex.Message).ToArray() }; }
            }
            await using var transaction = await Connection.BeginTransactionAsync(ct);
            await using (var ownership = new NpgsqlCommand("SELECT 1 FROM ai_bot.mail_analysis_job WHERE id=@id AND lease_token=@token AND status='running' FOR UPDATE", Connection, transaction))
            {
                ownership.Parameters.AddWithValue("id", jobId); ownership.Parameters.AddWithValue("token", token);
                if (await ownership.ExecuteScalarAsync(ct) is null) return true;
            }
            int updated;
            await using (var save = new NpgsqlCommand("UPDATE ai_bot.sorted_mail SET analysis=@analysis,revision=revision+1 WHERE id=@id AND revision=@expected", Connection, transaction))
            {
                save.Parameters.AddWithValue("analysis", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(analysis, Json)); save.Parameters.AddWithValue("id", mailId);
                save.Parameters.AddWithValue("expected", expected); updated = await save.ExecuteNonQueryAsync(ct);
            }
            if (updated == 1) await AddAuditAsync(transaction, mailId, "后台分析完成", "邮件分析任务", ct);
            await using (var finish = new NpgsqlCommand("UPDATE ai_bot.mail_analysis_job SET status=@status,finished_at=now(),lease_token=NULL,lease_until=NULL,last_error=NULL WHERE id=@id AND lease_token=@token", Connection, transaction))
            {
                finish.Parameters.AddWithValue("status", updated == 1 ? "completed" : "superseded"); finish.Parameters.AddWithValue("id", jobId); finish.Parameters.AddWithValue("token", token);
                await finish.ExecuteNonQueryAsync(ct);
            }
            await transaction.CommitAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            await FinishJobAsync(jobId, token, attempts >= 3 ? "failed" : "pending", ex.GetType().Name, ct);
        }
        return true;
    }

    private async Task FinishJobAsync(Guid id, Guid token, string status, string? error, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            UPDATE ai_bot.mail_analysis_job SET status=@status,last_error=@error,lease_token=NULL,lease_until=NULL,
              next_at=now()+interval '30 seconds',finished_at=CASE WHEN @status='pending' THEN NULL ELSE now() END
            WHERE id=@id AND lease_token=@token AND status='running'
            """, Connection);
        command.Parameters.AddWithValue("id", id); command.Parameters.AddWithValue("token", token); command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("error", NpgsqlDbType.Text, (object?)error ?? DBNull.Value); await command.ExecuteNonQueryAsync(ct);
    }
}
