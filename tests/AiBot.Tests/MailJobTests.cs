using System.Text;
using System.Text.Json;
using AiBot.Application;
using AiBot.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;

namespace AiBot.Tests;

internal static class MailJobTests
{
    public static async Task RunAsync(BotDbContext db, DbContextOptions<BotDbContext> dbOptions, Action<bool, string> check)
    {
        var rules = new TestRules();
        var opts = Options.Create(new MailSortingOptions());
        using var http = new HttpClient();
        var local = new MailModelSuggestions(http, opts);
        var sorting = new PostgresMailSorting(db, opts, local, ruleSettings: rules);
        byte[] Raw() => Encoding.UTF8.GetBytes($"From: test@example.invalid\r\nTo: test@example.invalid\r\nSubject: 订舱申请\r\nMessage-ID: <{Guid.NewGuid():N}@example.invalid>\r\nContent-Type: text/plain; charset=utf-8\r\n\r\n毛重: 42\r\n体积: 2");
        var raw = Raw(); var id = await sorting.ReceiveAsync(raw, "test", "自动收件", "request", default);
        var pending = (await sorting.FindAsync(id, default))!;
        check(pending.Analysis.Engine == "等待后台分析" && (await sorting.OriginalAsync(id, default))!.SequenceEqual(raw)
            && (await sorting.JobsAsync(id, default)).Single().Status == "pending", "异步收件返回前原件与任务已同时持久化");
        check(await sorting.ReceiveAsync(raw, "test", "test", null, default) == id && (await sorting.JobsAsync(id, default)).Count == 1,
            "重复收件不重复排队");
        rules.Snapshot = rules.Snapshot with { VolumeDivisor = 9999 };
        await sorting.ProcessNextAsync(default);
        var done = (await sorting.FindAsync(id, default))!;
        check(done.Analysis.Fields.Single(f => f.Key == "volume_weight").Candidates.Single().Value == "333.333"
            && (await sorting.JobsAsync(id, default)).Single().Status == "completed", "后台分析使用入队规则快照，不受后来规则编辑影响");
        var staleId = await sorting.ReceiveAsync(Raw(), "test", "test", null, default);
        var stale = (await sorting.FindAsync(staleId, default))!;
        await sorting.ReviewAsync(stale, new("request", new() { ["gross"] = "99" }, true), "reviewer", default);
        await sorting.ProcessNextAsync(default);
        check((await sorting.JobsAsync(staleId, default)).Single().Status == "superseded" &&
            (await sorting.FindAsync(staleId, default))!.Review!.Fields["gross"] == "99", "排队后人工更新不会被旧任务覆盖");
        var first = await sorting.ReceiveAsync(Raw(), "test", "test", null, default);
        var second = await sorting.ReceiveAsync(Raw(), "test", "test", null, default);
        await using (var db1 = new BotDbContext(dbOptions))
        await using (var db2 = new BotDbContext(dbOptions))
        {
            var a = new PostgresMailSorting(db1, opts, local); var b = new PostgresMailSorting(db2, opts, local);
            var outcomes = await Task.WhenAll(a.ProcessNextAsync(default), b.ProcessNextAsync(default));
            check(outcomes.All(x => x) && (await sorting.JobsAsync(first, default)).Single().Status == "completed"
                && (await sorting.JobsAsync(second, default)).Single().Status == "completed", "两个后台连接分别领取任务且不重复执行");
        }
        var failedId = await sorting.ReceiveAsync(Raw(), "test", "test", null, default);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        async Task Sql(string text)
        {
            await using var command = new NpgsqlCommand(text, connection);
            command.Parameters.AddWithValue("mail", failedId); await command.ExecuteNonQueryAsync();
        }
        await Sql("UPDATE ai_bot.mail_analysis_job SET rules=jsonb_set(rules,'{volume_divisor}','0') WHERE mail_id=@mail");
        for (var i = 0; i < 3; i++)
        {
            await Sql("UPDATE ai_bot.mail_analysis_job SET next_at=now() WHERE mail_id=@mail");
            await sorting.ProcessNextAsync(default);
        }
        var failed = (await sorting.JobsAsync(failedId, default)).Single();
        check(failed.Status == "failed" && failed.Attempts == 3 && (await sorting.OriginalAsync(failedId, default)) is not null,
            "分析失败有限重试后可见，原件不丢失");
        await Sql("UPDATE ai_bot.mail_analysis_job SET rules=jsonb_set(rules,'{volume_divisor}','6000') WHERE mail_id=@mail");
        check(await sorting.RetryJobAsync(failedId, failed.Id, 0, default) && await sorting.ProcessNextAsync(default)
            && (await sorting.JobsAsync(failedId, default)).Single().Status == "completed", "修复后可显式重试失败任务");
        var recoveringId = await sorting.ReceiveAsync(Raw(), "test", "test", null, default);
        await using (var lease = new NpgsqlCommand("UPDATE ai_bot.mail_analysis_job SET status='running',attempts=1,lease_until=now()-interval '1 second',lease_token=@token WHERE mail_id=@mail", connection))
        {
            lease.Parameters.AddWithValue("mail", recoveringId); lease.Parameters.AddWithValue("token", Guid.NewGuid()); await lease.ExecuteNonQueryAsync();
        }
        await sorting.ProcessNextAsync(default);
        check((await sorting.JobsAsync(recoveringId, default)).Single() is { Status: "completed", Attempts: 2 }, "后台进程中断后过期租约可恢复");
        var expiredId = await sorting.ReceiveAsync(Raw(), "test", "test", null, default);
        await using (var lease = new NpgsqlCommand("UPDATE ai_bot.mail_analysis_job SET status='running',attempts=3,lease_until=now()-interval '1 second' WHERE mail_id=@mail", connection))
        { lease.Parameters.AddWithValue("mail", expiredId); await lease.ExecuteNonQueryAsync(); }
        await sorting.ProcessNextAsync(default);
        check((await sorting.JobsAsync(expiredId, default)).Single().Status == "failed", "过期租约耗尽重试时持久标记失败，不无限领取");
        var atomicRaw = Raw(); var blocked = false;
        await using (var block = new NpgsqlCommand("ALTER TABLE ai_bot.mail_analysis_job ADD CONSTRAINT test_block_job CHECK(expected_revision>0) NOT VALID", connection)) await block.ExecuteNonQueryAsync();
        try { await sorting.ReceiveAsync(atomicRaw, "test", "test", null, default); } catch (PostgresException) { blocked = true; }
        finally { await using var unblock = new NpgsqlCommand("ALTER TABLE ai_bot.mail_analysis_job DROP CONSTRAINT test_block_job", connection); await unblock.ExecuteNonQueryAsync(); }
        await using (var original = new NpgsqlCommand("SELECT count(*) FROM ai_bot.sorted_mail WHERE original=@raw", connection))
        {
            original.Parameters.AddWithValue("raw", atomicRaw);
            check(blocked && (long)(await original.ExecuteScalarAsync())! == 0, "任务入库失败时原件事务一并回滚，收件调用失败以阻止游标推进");
        }
    }

    private sealed class TestRules : IMailRuleSettings
    {
        public MailRuleSnapshot Snapshot { get; set; } = MailRuleSnapshot.BuiltIn(6000) with { AsyncAnalysis = true, RouteAsHint = true };
        public Task<MailRuleSettings> ReadAsync(CancellationToken ct) => Task.FromResult(new MailRuleSettings(Snapshot, 1));
        public Task<bool> SaveAsync(MailRuleSnapshot snapshot, int expectedRevision, CancellationToken ct) { Snapshot = snapshot; return Task.FromResult(true); }
    }
}
