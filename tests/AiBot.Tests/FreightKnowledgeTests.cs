using AiBot.Domain;
using AiBot.Infrastructure;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace AiBot.Tests;

public static class FreightKnowledgeTests
{
    public static async Task RunAsync(Action<bool, string> check, Func<Func<Task>, string, Task> reject)
    {
        var source = new FreightKnowledgeRecord();
        source.Update("source", "测试海运原件", "ocean", "ocean", "reference", "CN", "测试场景", "原件摘要", null,
            "测试发布方", "https://example.org/source", "第 1 页", null, null, "editor");
        check(source.Status == "draft" && source.PublishedRevision is null && source.Revision == 1,
            "知识资料首次保存为未发布草稿");
        source.Publish("reviewer");
        var approvedRevision = source.PublishedRevision;
        check(source.Status == "published" && approvedRevision == source.Revision,
            "资料审核发布后记录已发布版本");
        source.Update("source", "测试海运原件修订", "ocean", "ocean", "reference", "CN", "测试场景", "修订摘要", null,
            "测试发布方", "https://example.org/source", "第 2 页", null, null, "editor");
        check(source.Status == "draft" && source.PublishedRevision == approvedRevision,
            "编辑已发布资料时保留上一已发布版本");
        await reject(() => Task.Run(() => source.Update("article", "错误换类型", "ocean", "ocean", "rule", "", "", "内容", null,
            "", "", "", null, null, "editor")), "已创建资料不能变更为知识条目");
        var article = new FreightKnowledgeRecord();
        article.Update("article", "测试规则", "ocean", "ocean", "rule", "CN", "仅测试", "条目内容", source.Id,
            "", "", "", null, null, "editor");
        article.Publish("reviewer");
        using var snapshot = System.Text.Json.JsonDocument.Parse(new FreightKnowledgeRevision(article, "reviewer").SnapshotJson);
        check(article.PublishedRevision == article.Revision &&
            snapshot.RootElement.GetProperty("Title").GetString() == "测试规则",
            "知识条目关联原件且版本快照可追溯");
        article.Retire("reviewer");
        check(article.PublishedRevision is null && article.Status == "retired", "停用后撤销可用版本");
        using var db = new BotDbContext(new DbContextOptionsBuilder<BotDbContext>()
            .UseNpgsql("Host=localhost;Database=li;Username=postgres",
                x => x.MigrationsHistoryTable("__EFMigrationsHistory", "ai_bot")).Options);
        check(!db.Database.HasPendingModelChanges(), "知识库模型与 EF 迁移快照一致");
    }

    public static async Task RunPostgresAsync(Action<bool, string> check)
    {
        var configPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AiBot.Web/appsettings.Local.json"));
        using var config = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(configPath));
        var settings = new NpgsqlConnectionStringBuilder(config.RootElement.GetProperty("ConnectionStrings")
            .GetProperty("Postgres").GetString()!) { Database = "postgres", Pooling = false };
        await using var admin = new NpgsqlConnection(settings.ConnectionString);
        await admin.OpenAsync();
        var database = "aibot_kb_verify_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", admin))
            await create.ExecuteNonQueryAsync();
        try
        {
            settings.Database = database;
            var options = new DbContextOptionsBuilder<BotDbContext>()
                .UseNpgsql(settings.ConnectionString,
                    x => x.MigrationsHistoryTable("__EFMigrationsHistory", "ai_bot")).Options;
            await using var db = new BotDbContext(options);
            await db.Database.MigrateAsync();
            check(await db.FreightKnowledgeRecords.CountAsync() == 0 &&
                  await db.FreightKnowledgeRevisions.CountAsync() == 0,
                "真实 PostgreSQL 可迁移并创建知识库表");
            var source = new FreightKnowledgeRecord();
            source.Update("source", "验证资料", "air", "air", "reference", "CN", "", "摘要", null,
                "验证来源", "https://example.org/source", "", null, null, "editor");
            db.FreightKnowledgeRecords.Add(source);
            db.FreightKnowledgeRevisions.Add(new FreightKnowledgeRevision(source, "editor"));
            await db.SaveChangesAsync();
            source.Publish("reviewer");
            db.FreightKnowledgeRevisions.Add(new FreightKnowledgeRevision(source, "reviewer"));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            check(await db.FreightKnowledgeRecords.AnyAsync(x => x.Id == source.Id &&
                  x.PublishedRevision == 2 && x.Status == "published") &&
                  await db.FreightKnowledgeRevisions.CountAsync(x => x.RecordId == source.Id) == 2,
                "真实 PostgreSQL 保存并读取已发布资料与历史修订");
            await using var app = new TestApp();
            await using var isolated = app.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            {
                services.RemoveAll<BotDbContext>();
                services.AddSingleton(db);
            }));
            using var client = isolated.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            check((await client.GetAsync("/FreightKnowledge")).StatusCode == HttpStatusCode.Redirect,
                "知识库内部页面要求登录");
            var loginPage = await client.GetStringAsync("/Account/Login");
            static string Token(string html) => WebUtility.HtmlDecode(Regex.Match(html,
                "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
            await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Username"] = "reviewer", ["Password"] = "PreviewOnly!2026",
                ["__RequestVerificationToken"] = Token(loginPage)
            }));
            var index = WebUtility.HtmlDecode(await client.GetStringAsync("/FreightKnowledge?search=验证资料"));
            check(index.Contains("验证资料") && index.Contains("货代知识库"), "知识库页面可查询已保存资料");
            var detail = WebUtility.HtmlDecode(await client.GetStringAsync("/FreightKnowledge/Details/" + source.Id));
            check(detail.Contains("摘要"), "知识详情展示资料摘要");
            check(detail.Contains("查看修订"), "知识详情提供历史修订入口");
            var revision = WebUtility.HtmlDecode(await client.GetStringAsync(
                $"/FreightKnowledge/Revision/{source.Id}?number=1"));
            check(revision.Contains("修订 1") && revision.Contains("摘要"), "历史版本页面可查看原始快照");
            var edit = await client.GetStringAsync("/FreightKnowledge/Edit");
            check(edit.Contains("原始资料") && edit.Contains("知识条目"), "内部页面可录入资料与知识条目");
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE \"{database}\" WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
