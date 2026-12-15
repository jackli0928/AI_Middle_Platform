using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AiBot.Application;
using AiBot.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Npgsql;

namespace AiBot.Tests;

internal sealed record MailReleaseBackup(string DatabaseHash, string BackupPath, string BackupHash, string[] PendingMigrations, DateTimeOffset CreatedAt, bool RestoreVerified);
internal sealed record MailOcrProbe(Guid ModelId, bool ImagePassed, bool PdfPassed, DateTimeOffset CheckedAt, DateTimeOffset ModelConfigUpdatedAt);

internal static class MailReleaseRunner
{
    private static readonly string[] AllowedMigrations = ["20261215000100_AddMailSortingRevisions", "20261215000200_AddMailOrderDrafts",
        "20261215000300_AddMailAnalysisJobs", "20261215000400_AddMailOrderCorrections", "20261215000500_AddMailOcrResults", "20261215000600_AddMailOrderMerges"];
    private static (NpgsqlConnectionStringBuilder Connection, MailSortingOptions Options) Settings()
    {
        using var config = JsonDocument.Parse(File.ReadAllText("src/AiBot.Web/appsettings.Local.json"));
        return (new(config.RootElement.GetProperty("ConnectionStrings").GetProperty("Postgres").GetString()),
            config.RootElement.TryGetProperty("MailSorting", out var section) ? JsonSerializer.Deserialize<MailSortingOptions>(section.GetRawText(), MailDatasetTools.Json) ?? new() : new());
    }
    private static BotDbContext Db(string connection) => new(new DbContextOptionsBuilder<BotDbContext>().UseNpgsql(connection,
        p => p.MigrationsHistoryTable("__EFMigrationsHistory", "ai_bot")).Options);
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string Identity(NpgsqlConnectionStringBuilder c) => Hash(Encoding.UTF8.GetBytes($"{c.Host}:{c.Port}/{c.Database}/{c.Username}"));
    private static async Task WriteNewAsync<T>(string path, T value)
    { await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); await JsonSerializer.SerializeAsync(file, value, new JsonSerializerOptions(MailDatasetTools.Json) { WriteIndented = true }); }

    public static async Task ProbeOcrAsync(string directory)
    {
        var (settings, options) = Settings();
        await using var db = Db(settings.ConnectionString);
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY");
        var json = await db.Database.SqlQueryRaw<string>("SELECT settings::text AS \"Value\" FROM ai_bot.mail_rule_settings WHERE id=1").SingleAsync();
        var rules = JsonSerializer.Deserialize<MailRuleSnapshot>(json, MailDatasetTools.Json)!;
        var modelId = rules.OcrModelId ?? rules.RecognitionModelId ?? throw new ArgumentException("没有可探测的邮件模型。");
        var model = await new AutomationRepository(db).ModelByIdAsync(modelId, default) ?? throw new ArgumentException("模型不存在。");
        await transaction.CommitAsync();
        var protection = DataProtectionProvider.Create(new DirectoryInfo(Path.GetFullPath("src/AiBot.Web/App_Data/keys")), b => b.SetApplicationName("Li.AiBot").DisableAutomaticKeyGeneration());
        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(190) };
        var client = new MailOcrClient(http, new SecretProtector(protection), Options.Create(options));
        async Task<bool> Probe(string file)
        {
            try {
                var regions = await client.RecognizeAsync(model, await File.ReadAllBytesAsync(Path.Combine(directory, file)), default);
                var text = string.Concat(regions.Select(r => r.Text)).Replace(" ", "").Replace("-", "").Replace("\n", "").Replace("\r", "");
                var passed = text.Contains("SYN42", StringComparison.OrdinalIgnoreCase);
                Console.WriteLine($"OCR {file}: {(passed ? "passed" : "semantic-mismatch")}; regions={regions.Count}"); return passed;
            }
            catch (Exception ex) when (ex is AiCompletionException or InvalidMailException) { Console.WriteLine($"OCR {file}: {ex.Message}"); return false; }
        }
        var image = await Probe("synthetic.png"); var pdf = await Probe("synthetic.pdf");
        await WriteNewAsync(Path.Combine(directory, "ocr-probe.json"), new MailOcrProbe(modelId, image, pdf, DateTimeOffset.UtcNow, model.UpdatedAt));
    }

    public static async Task PrepareAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        var (settings, _) = Settings(); await using var db = Db(settings.ConnectionString);
        var pending = (await db.Database.GetPendingMigrationsAsync()).ToArray();
        if (pending.Except(AllowedMigrations).Any()) throw new ArgumentException("存在非本次邮件迁移，拒绝混入其他模块发布。");
        var backupPath = Path.GetFullPath(Path.Combine(directory, "before-mail-update.dump"));
        if (File.Exists(backupPath)) throw new ArgumentException("备份已存在，拒绝覆盖。");
        await PgAsync("pg_dump.exe", settings, ["--format=custom", "--file", backupPath]);
        await PgAsync("pg_restore.exe", settings, ["--list", backupPath], connect: false);
        var temporaryName = "aibot_mail_restore_" + Guid.NewGuid().ToString("N");
        var adminSettings = new NpgsqlConnectionStringBuilder(settings.ConnectionString) { Database = "postgres", Pooling = false };
        await using var admin = new NpgsqlConnection(adminSettings.ConnectionString); await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{temporaryName}\"", admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var restoreSettings = new NpgsqlConnectionStringBuilder(settings.ConnectionString) { Database = temporaryName, Pooling = false };
            await PgAsync("pg_restore.exe", restoreSettings, ["--no-owner", "--no-privileges", backupPath]);
            await using var restored = Db(restoreSettings.ConnectionString);
            if (!(await restored.Database.GetAppliedMigrationsAsync()).Any()) throw new InvalidOperationException("恢复数据库缺少迁移历史。");
            // Exercise all new mail migrations against a restored copy before touching the live database.
            await restored.Database.MigrateAsync();
            if ((await restored.Database.GetPendingMigrationsAsync()).Any()) throw new InvalidOperationException("恢复副本迁移验证未完成。");
        }
        finally
        {
            if (!temporaryName.StartsWith("aibot_mail_restore_", StringComparison.Ordinal) || temporaryName == settings.Database) throw new InvalidOperationException("临时库边界不符。");
            await using var drop = new NpgsqlCommand($"DROP DATABASE \"{temporaryName}\" WITH (FORCE)", admin); await drop.ExecuteNonQueryAsync();
        }
        await WriteNewAsync(Path.Combine(directory, "backup-manifest.json"), new MailReleaseBackup(Identity(settings), backupPath,
            Hash(await File.ReadAllBytesAsync(backupPath)), pending, DateTimeOffset.UtcNow, true));
        Console.WriteLine($"备份及隔离恢复/迁移验证通过；业务库待应用邮件迁移{pending.Length}项。未修改业务库。");
    }

    public static async Task ApplyAsync(string directory, string? ocrProbePath)
    {
        if (File.Exists(Path.Combine(directory, "applied.json"))) throw new ArgumentException("该发布已执行，请勿重复应用。");
        var (settings, _) = Settings();
        var manifest = JsonSerializer.Deserialize<MailReleaseBackup>(await File.ReadAllTextAsync(Path.Combine(directory, "backup-manifest.json")), MailDatasetTools.Json)!;
        if (!manifest.RestoreVerified || manifest.DatabaseHash != Identity(settings) || DateTimeOffset.UtcNow - manifest.CreatedAt > TimeSpan.FromHours(12) ||
            Hash(await File.ReadAllBytesAsync(manifest.BackupPath)) != manifest.BackupHash) throw new ArgumentException("数据库身份、备份校验或恢复记录无效。");
        await using var db = Db(settings.ConnectionString);
        var pending = (await db.Database.GetPendingMigrationsAsync()).ToArray();
        if (pending.Except(AllowedMigrations).Any() || pending.Except(manifest.PendingMigrations).Any()) throw new ArgumentException("待迁移范围与已验证备份不符。");
        await db.Database.MigrateAsync();
        await db.Database.OpenConnectionAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await using var read = new NpgsqlCommand("SELECT settings::text FROM ai_bot.mail_rule_settings WHERE id=1 FOR UPDATE", connection, (NpgsqlTransaction)transaction.GetDbTransaction());
        var json = (string?)await read.ExecuteScalarAsync() ?? throw new ArgumentException("邮件规则尚未保存。");
        var original = JsonSerializer.Deserialize<MailRuleSnapshot>(json, MailDatasetTools.Json)!;
        var next = original with { Version = original.Version + 1, AsyncAnalysis = true, RouteAsHint = true };
        if (ocrProbePath is not null)
        {
            var probe = JsonSerializer.Deserialize<MailOcrProbe>(await File.ReadAllTextAsync(ocrProbePath), MailDatasetTools.Json)!;
            if (!probe.ImagePassed || !probe.PdfPassed || DateTimeOffset.UtcNow - probe.CheckedAt > TimeSpan.FromHours(12)) throw new ArgumentException("OCR图片/PDF探测尚未通过。");
            if (probe.ModelId != original.RecognitionModelId && probe.ModelId != original.OcrModelId) throw new ArgumentException("OCR模型不是已验证的当前邮件选择。");
            var endpoint = await new AutomationRepository(db).ModelByIdAsync(probe.ModelId, default);
            if (endpoint is null || !endpoint.Enabled || endpoint.UpdatedAt != probe.ModelConfigUpdatedAt) throw new ArgumentException("OCR模型配置在验证后已变更。");
            next = next with { OcrModelId = probe.ModelId };
        }
        await using var save = new NpgsqlCommand("UPDATE ai_bot.mail_rule_settings SET settings=@settings,revision=revision+1 WHERE id=1", connection, (NpgsqlTransaction)transaction.GetDbTransaction());
        save.Parameters.AddWithValue("settings", NpgsqlTypes.NpgsqlDbType.Jsonb, JsonSerializer.Serialize(next, MailDatasetTools.Json)); await save.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
        await WriteNewAsync(Path.Combine(directory, "applied.json"), new { appliedMigrations = pending, next.RecognitionModelId, next.OcrModelId,
            next.AsyncAnalysis, next.RouteAsHint, next.AutoUseRecognitionModel, at = DateTimeOffset.UtcNow });
        Console.WriteLine("邮件迁移及新邮件策略已应用；保留原有自动云模型开关及机器人配置。");
    }

    private static async Task PgAsync(string executable, NpgsqlConnectionStringBuilder c, string[] arguments, bool connect = true)
    {
        var binary = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PostgreSQL", "18", "bin", executable);
        if (!File.Exists(binary)) throw new ArgumentException("PostgreSQL备份工具不存在。");
        var start = new ProcessStartInfo(binary) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["PGPASSWORD"] = c.Password;
        if (connect) foreach (var arg in new[] { "--host", c.Host ?? "localhost", "--port", c.Port.ToString(), "--username", c.Username!, "--dbname", c.Database!, "--no-password" }) start.ArgumentList.Add(arg);
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("备份工具无法启动。");
        var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null); var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        await Task.WhenAll(stdout, stderr, process.WaitForExitAsync());
        if (process.ExitCode != 0) throw new InvalidOperationException($"{executable}失败，退出码{process.ExitCode}；未打印凭据或原始输出。");
    }
}
