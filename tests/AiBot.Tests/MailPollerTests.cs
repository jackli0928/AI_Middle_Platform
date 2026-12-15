using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AiBot.Application;
using AiBot.Infrastructure;
using MailKit.Net.Imap;
using MailKit.Net.Pop3;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace AiBot.Tests;

internal static class MailPollerTests
{
    public static async Task RunAsync(DbContextOptions<BotDbContext> dbOptions, Action<bool, string> check)
    {
        await RunProtocolAsync(dbOptions, check, false);
        await RunProtocolAsync(dbOptions, check, true);
    }

    private static async Task RunProtocolAsync(DbContextOptions<BotDbContext> dbOptions, Action<bool, string> check, bool imap)
    {
        var settings = Options.Create(new MailSortingOptions());
        var rules = new PollRules(); var fault = new ReceiveFault();
        var secrets = new SecretProtector(new EphemeralDataProtectionProvider());
        using var http = new HttpClient();
        var services = new ServiceCollection();
        services.AddScoped(_ => new BotDbContext(dbOptions));
        services.AddScoped(sp => new PostgresMailSorting(sp.GetRequiredService<BotDbContext>(), settings,
            new MailModelSuggestions(http, settings), ruleSettings: rules));
        services.AddScoped<IMailSorting>(sp => {
            var proxy = DispatchProxy.Create<IMailSorting, MailReceiveFaultProxy>();
            var interception = (MailReceiveFaultProxy)(object)proxy; interception.Target = sp.GetRequiredService<PostgresMailSorting>(); interception.Fault = fault;
            return proxy;
        });
        await using var provider = services.BuildServiceProvider();
        var poller = new MailboxPoller(provider.GetRequiredService<IServiceScopeFactory>(), secrets, NullLogger<MailboxPoller>.Instance, new LoopbackClients());
        var source = "poller-test-" + Guid.NewGuid().ToString("N");
        var message = $"From: test@example.invalid\r\nTo: test@example.invalid\r\nSubject: Booking request\r\nMessage-ID: <{source}@example.invalid>\r\nContent-Type: text/plain; charset=utf-8\r\n\r\n毛重:42\r\n";
        await using var server = new PopServer(message, imap);
        var protocol = imap ? "IMAP" : "POP3";
        var account = new SortingMailbox { Name = source, Host = "127.0.0.1", Port = server.Port, Username = "synthetic", Protocol = imap ? "imap" : "pop3", ImportRecent = true, Enabled = true };
        var key = SortingMailboxIdentity.Key(account);
        await using var db = new BotDbContext(dbOptions);
        await new PostgresMailboxCredentials(db, secrets).SavePasswordAsync(key, "synthetic", default);
        async Task<long> Count(string sql) { await db.Database.OpenConnectionAsync(); await using var cmd = new NpgsqlCommand(sql, (NpgsqlConnection)db.Database.GetDbConnection()); cmd.Parameters.AddWithValue("key", key); cmd.Parameters.AddWithValue("source", source); return (long)(await cmd.ExecuteScalarAsync())!; }
        async Task PollFailure(int mode) {
            fault.Mode = mode; var failed = false;
            try { await poller.PollAsync(account, default); } catch (IOException) { failed = true; }
            check(failed, mode == 1 ? $"真实TLS {protocol}收件入库前故障向轮询传播" : $"真实TLS {protocol}入库后游标保存前故障向轮询传播");
        }
        var cursorQuery = imap ? "SELECT count(*) FROM ai_bot.mail_sync WHERE mailbox=@key AND last_uid>=1" : "SELECT count(*) FROM ai_bot.mail_pop_seen WHERE mailbox=@key";
        await PollFailure(1);
        check(await Count(cursorQuery) == 0 && await Count("SELECT count(*) FROM ai_bot.sorted_mail WHERE source=@source") == 0,
            $"{protocol}收件入库前失败不推进游标，不丢邮件");
        await PollFailure(2);
        check(await Count(cursorQuery) == 0 && await Count("SELECT count(*) FROM ai_bot.sorted_mail WHERE source=@source") == 1,
            $"{protocol}原件和分析任务已提交但游标未保存时保留可重试状态");
        fault.Mode = 0;
        await poller.PollAsync(account, default); await poller.PollAsync(account, default);
        check(await Count(cursorQuery) == 1 && await Count("SELECT count(*) FROM ai_bot.sorted_mail WHERE source=@source") == 1 &&
            await Count("SELECT count(*) FROM ai_bot.mail_analysis_job j JOIN ai_bot.sorted_mail m ON m.id=j.mail_id WHERE m.source=@source") == 1,
            $"{protocol}断点后重拉与重复轮询只保留一份原件和一个任务，并在可靠入库后记录游标");
        if (imap)
        {
            server.UidValidity = 1000; await poller.PollAsync(account, default);
            check(await Count("SELECT count(*) FROM ai_bot.mail_sync WHERE mailbox=@key AND validity=1000 AND last_uid=1") == 1 &&
                await Count("SELECT count(*) FROM ai_bot.sorted_mail WHERE source=@source") == 1,
                "IMAP UIDVALIDITY变化重置游标并重拉，Message-ID去重防止重复入库");
        }
    }

    private sealed class PollRules : IMailRuleSettings
    {
        public Task<MailRuleSettings> ReadAsync(CancellationToken ct) => Task.FromResult(new MailRuleSettings(MailRuleSnapshot.BuiltIn(6000) with { AsyncAnalysis = true, RouteAsHint = true }, 1));
        public Task<bool> SaveAsync(MailRuleSnapshot value, int revision, CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed class LoopbackClients : IMailboxClientFactory
    {
        public ImapClient Imap() => new() { ServerCertificateValidationCallback = (_, _, _, _) => true };
        public Pop3Client Pop3() => new() { ServerCertificateValidationCallback = (_, _, _, _) => true };
    }
    private sealed class PopServer : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private readonly X509Certificate2 certificate;
        private readonly Task loop;
        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
        public int UidValidity { get; set; } = 999;
        public PopServer(string message, bool imap)
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
            using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
            certificate = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
            listener.Start(); loop = ServeAsync(message, imap);
        }
        private async Task ServeAsync(string message, bool imap)
        {
            try {
                while (!stop.IsCancellationRequested)
                {
                    using var socket = await listener.AcceptTcpClientAsync(stop.Token);
                    using var stream = new SslStream(socket.GetStream());
                    try {
                        await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }, stop.Token);
                        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
                        await using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
                        await writer.WriteLineAsync(imap ? "* OK [CAPABILITY IMAP4rev1] synthetic server" : "+OK synthetic test server");
                        while (await reader.ReadLineAsync(stop.Token) is { } line)
                        {
                            if (imap)
                            {
                                var parts = line.Split(' ', 2); var tag = parts[0]; var action = parts[1].ToUpperInvariant();
                                var size = Encoding.UTF8.GetByteCount(message);
                                var result = action switch {
                                    var x when x.StartsWith("CAPABILITY") => "* CAPABILITY IMAP4rev1\r\n" + tag + " OK capability",
                                    var x when x.StartsWith("LOGIN") => tag + " OK authenticated",
                                    var x when x.StartsWith("LIST") => "* LIST (\\HasNoChildren) \"/\" \"INBOX\"\r\n" + tag + " OK list",
                                    var x when x.StartsWith("EXAMINE") || x.StartsWith("SELECT") => "* FLAGS (\\Seen)\r\n* 1 EXISTS\r\n* 0 RECENT\r\n* OK [UIDVALIDITY " + UidValidity + "]\r\n* OK [UIDNEXT 2]\r\n" + tag + " OK [READ-ONLY] opened",
                                    var x when x.StartsWith("UID SEARCH") => "* SEARCH 1\r\n" + tag + " OK search",
                                    var x when x.StartsWith("UID FETCH") && x.Contains("BODY") => $"* 1 FETCH (UID 1 BODY[] {{{size}}}\r\n{message})\r\n{tag} OK fetched",
                                    var x when x.StartsWith("UID FETCH") => $"* 1 FETCH (UID 1 RFC822.SIZE {size})\r\n{tag} OK fetched",
                                    var x when x.StartsWith("LOGOUT") => "* BYE\r\n" + tag + " OK logout",
                                    _ => tag + " OK done"
                                };
                                await writer.WriteLineAsync(result);
                                if (action.StartsWith("LOGOUT")) break;
                                continue;
                            }
                            var command = line.Split(' ')[0].ToUpperInvariant();
                            var response = command switch {
                                "CAPA" => "+OK\r\nUSER\r\nUIDL\r\n.", "USER" or "PASS" => "+OK",
                                "STAT" => $"+OK 1 {Encoding.UTF8.GetByteCount(message)}",
                                "UIDL" => "+OK\r\n1 stable-synthetic-uid\r\n.",
                                "LIST" => $"+OK\r\n1 {Encoding.UTF8.GetByteCount(message)}\r\n.",
                                "RETR" => "+OK\r\n" + message.TrimEnd('\r', '\n') + "\r\n.",
                                "QUIT" => "+OK goodbye", _ => "-ERR unsupported"
                            };
                            await writer.WriteLineAsync(response);
                            if (command == "QUIT") break;
                        }
                    } catch (IOException) { } catch (AuthenticationException) { }
                }
            } catch (OperationCanceledException) { } catch (ObjectDisposedException) { }
        }
        public async ValueTask DisposeAsync() { stop.Cancel(); listener.Stop(); await loop; certificate.Dispose(); stop.Dispose(); }
    }
}

public sealed class ReceiveFault { public int Mode; }
public class MailReceiveFaultProxy : DispatchProxy
{
    public IMailSorting Target { get; set; } = null!;
    public ReceiveFault Fault { get; set; } = null!;
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name != nameof(IMailSorting.ReceiveAsync)) return method.Invoke(Target, args);
        var mode = Interlocked.Exchange(ref Fault.Mode, 0);
        if (mode == 1) return Task.FromException<Guid>(new IOException("synthetic crash before commit"));
        var result = (Task<Guid>)method.Invoke(Target, args)!;
        return mode == 2 ? AfterAsync(result) : result;
    }
    private static async Task<Guid> AfterAsync(Task<Guid> task) { await task; throw new IOException("synthetic crash after commit before cursor"); }
}
