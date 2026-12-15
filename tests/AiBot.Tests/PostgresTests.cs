using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using AiBot.Application;
using AiBot.Domain;
using AiBot.Infrastructure;
using AiBot.Web;
using AiBot.Web.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace AiBot.Tests;

internal static class PostgresTests
{
    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!await condition()) await Task.Delay(50, timeout.Token);
    }
    public static async Task RunAsync(Action<bool,string> check)
    {
        var configPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/AiBot.Web/appsettings.Local.json"));
        using var config = JsonDocument.Parse(await File.ReadAllTextAsync(configPath));
        var settings = new NpgsqlConnectionStringBuilder(config.RootElement.GetProperty("ConnectionStrings").GetProperty("Postgres").GetString()!) { Database = "postgres", Pooling = false };
        await using var admin = new NpgsqlConnection(settings.ConnectionString); await admin.OpenAsync();
        var database = "aibot_verify_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", admin)) await create.ExecuteNonQueryAsync();
        settings.Database = database;
        var connection = settings.ConnectionString;
        var options = new DbContextOptionsBuilder<BotDbContext>().UseNpgsql(connection, p => p.MigrationsHistoryTable("__EFMigrationsHistory", "ai_bot")).Options;
        try
        {
            await using var db = new BotDbContext(options); await db.Database.MigrateAsync();
            check((await db.Database.GetAppliedMigrationsAsync()).SequenceEqual(db.Database.GetMigrations()), "真实 PostgreSQL 空库完整应用全部迁移");
            check(await db.AirlineSizeRules.CountAsync() == 163
                && await db.AirlineSizeRules.CountAsync(x => x.Verified && x.LimitType == "door") == 36
                && await db.AirlineSizeRules.CountAsync(x => x.AirlineCode == "EY" && x.AircraftCategory == "widebody_passenger") == 5
                && await db.AirlineSizeRules.CountAsync(x => x.AirlineCode == "EY" && x.AircraftCategory == "narrowbody_passenger") == 6
                && await db.AirlineSizeRules.CountAsync(x => x.LimitType == "door") == 41
                && await db.AirlineSizeRules.CountAsync(x => x.LimitType == "uld") == 67
                && await db.AirlineSizeRules.CountAsync(x => x.LimitType == "loadable" && x.AirlineCode.Length > 0) == 5
                && await db.AirlineSizeRules.CountAsync(x => x.LimitType == "plate_load") == 50,
                "航司尺寸库预置 41 条舱门、67 条通用 ULD 板尺寸、5 条单件限重及 50 条航司机型板型限重来源");
            check(await db.AirlineSizeRules.Where(x => x.LimitType == "plate_load")
                    .Select(x => x.AirlineCode).Distinct().CountAsync() == 31
                && await db.AirlineSizeRules.AnyAsync(x => x.AirlineCode == "NH" && x.AircraftType == "B787-800"
                    && x.LimitType == "plate_load" && x.SourceNote.Contains("PMC限重5T"))
                && await db.AirlineSizeRules.AnyAsync(x => x.AirlineCode == "O3" && x.AircraftType == "B767"
                    && x.SourceNote.Contains("A2L+A2R"))
                && await db.AirlineSizeRules.AnyAsync(x => x.AirlineCode == "CZ" && x.AircraftType == "B777-200"
                    && x.SourceNote.Contains("Q4板型两个小边"))
                && await db.AirlineSizeRules.AnyAsync(x => x.AirlineCode == "FX" && x.AircraftType == ""
                    && x.LimitType == "plate_load"),
                "操作指引的 31 个航司和未知机型资料均可追溯，不丢失复杂板位条件");
            check(await db.AirlineSizeRules.CountAsync(x => x.AirlineCode == ""
                    && x.LimitType == "uld" && x.MaxLengthCm > 0 && x.MaxWidthCm > 0 && x.MaxHeightCm > 0
                    && x.SourceNote.Contains("收口高度") && x.Verified && x.Enabled) == 67
                && await db.AirlineSizeRules.CountAsync(x => x.AircraftType == "A330" && x.Compartment == "PMC - K4"
                    && x.MaxLengthCm == 318 && x.MaxWidthCm == 244 && x.MaxHeightCm == 239) == 1
                && await db.AirlineSizeRules.CountAsync(x => x.AirlineCode == "F7" && x.LimitType == "loadable"
                    && x.Compartment == "客舱" && x.MaxPieceKg == 23) == 1
                && await db.AirlineSizeRules.CountAsync(x => x.AirlineCode == "CZ" && x.LimitType == "loadable"
                    && x.MaxPieceKg == 20 && x.MaxLengthCm == 65 && x.MaxWidthCm == 46 && x.MaxHeightCm == 90) == 1,
                "通用 ULD 板尺寸保留原始数值与收口高，单件限重按原文口径入库且不冒充板总重");
            var czDoorReferences = await db.AirlineSizeRules.Where(x => x.AirlineCode == "CZ" && x.LimitType == "door").ToListAsync();
            check(czDoorReferences.Count == 6
                && czDoorReferences.Count(x => x.AircraftCategory == "widebody_passenger") == 4
                && czDoorReferences.Count(x => x.AircraftCategory == "narrowbody_passenger") == 2
                && czDoorReferences.All(x => x.Verified && x.LimitType == "door"
                    && x.SourceUrl.Length > 0 && x.SourceNote.Contains("不是单件可收运上限")
                    && x.FlightNumber.Length == 0),
                "CZ 六种机型的官方舱门参考资料保留来源及限制性质，不冒充具体航班可收运上限");
            var genericRule = new AirlineSizeRule();
            genericRule.Update("", "A330", "", "", "", "PMC - K4", "uld",
                318, 244, 239, null, false, "", "通用板尺寸", null, null, true, true, "widebody_passenger");
            db.AirlineSizeRules.Add(genericRule); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
            check((await db.AirlineSizeRules.SingleAsync(x => x.Id == genericRule.Id)).AirlineCode == "",
                "领域模型允许空航司的通用机型资料保存");
            var flightNumberRejected = false;
            try {
                var bad = new AirlineSizeRule();
                bad.Update("", "A330", "", "", "ZZ900", "客舱", "loadable", 318, 244, 239, 20, false, "", "测试记录", null, null, true, true, "widebody_passenger");
            } catch (ArgumentException) { flightNumberRejected = true; }
            check(flightNumberRejected, "通用机型资料禁止填写航班号");
            db.AirlineSizeRules.Remove(await db.AirlineSizeRules.SingleAsync(x => x.Id == genericRule.Id));
            await db.SaveChangesAsync();
            var sizeRule = new AirlineSizeRule();
            sizeRule.Update("KE", "B777F", "ICN", "FRA", "KE905", "主舱", "loadable",
                300, 200, 160, 1000, false, "", "测试核实记录", null, null, true, true, "freighter");
            db.AirlineSizeRules.Add(sizeRule); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
            var savedRule = await db.AirlineSizeRules.SingleAsync(x => x.Id == sizeRule.Id);
            savedRule.Update("KE", "B777F", "ICN", "FRA", "KE905", "主舱", "loadable",
                300, 200, 155, 1000, false, "", "测试更新记录", null, null, true, true, "freighter");
            await db.SaveChangesAsync(); db.ChangeTracker.Clear();
            check((await db.AirlineSizeRules.SingleAsync(x => x.Id == sizeRule.Id)).MaxHeightCm == 155
                && (await db.AirlineSizeRules.SingleAsync(x => x.Id == sizeRule.Id)).AircraftCategory == "freighter",
                "航司尺寸规则可新增并修改组合维度及限制值");
            db.AirlineSizeRules.Remove(await db.AirlineSizeRules.SingleAsync(x => x.Id == sizeRule.Id));
            await db.SaveChangesAsync();
            check(!await db.AirlineSizeRules.AnyAsync(x => x.Id == sizeRule.Id), "航司尺寸规则可删除");
            await MailSortingTests.RunPostgresAsync(db, options, check);
            var autoRobot = Robot.Create("自动回复持久化验证", "auto-test", "protected-test", "", false);
            autoRobot.ConfigureAutoReply(false, "ai", false, "测试提示", [Guid.NewGuid(), Guid.NewGuid()]);
            db.Robots.Add(autoRobot); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
            var persisted = await db.Robots.SingleAsync(x => x.Id == autoRobot.Id);
            check(!persisted.AutoReplyEnabled && !persisted.ReplyToGroups && persisted.GetModelPriority().SequenceEqual(autoRobot.GetModelPriority()), "真实 PostgreSQL 保留关闭状态、群聊 false 和模型优先级顺序");
            var automation = new AutomationRepository(db);
            var claim = new AutoReplyLog(Guid.NewGuid(), autoRobot.Id, "knowledge");
            check(await automation.ClaimAsync(claim, default), "真实 PostgreSQL 成功占用自动回复消息标识");
            await using (var duplicateDb = new BotDbContext(options))
                check(!await new AutomationRepository(duplicateDb).ClaimAsync(new AutoReplyLog(claim.ReceivedMessageId, autoRobot.Id, "knowledge"), default), "真实 PostgreSQL 跨上下文唯一约束阻止重复自动回复");
            db.Robots.Remove(persisted); await db.SaveChangesAsync();
            var repository = new InboxRepository(db);
            var id = Guid.NewGuid();
            using var frame = JsonDocument.Parse(InboxTests.Frame("duplicate", "group"));
            var message = IncomingMessageParser.Parse(id, "集成验证机器人", frame.RootElement)!;
            check(await repository.InsertIfNewAsync(message, default) && !await repository.InsertIfNewAsync(message, default), "真实 PostgreSQL 唯一约束使重复回调只入库一次");
            var anotherRobot = IncomingMessageParser.Parse(Guid.NewGuid(), "另一个机器人", frame.RootElement)!;
            check(await repository.InsertIfNewAsync(anotherRobot, default), "相同消息 ID 在不同机器人下独立去重");
            var results = await repository.ListAsync(new InboxFilter { ChatType = "group", Search = "wr-incoming-group", RobotId = id }, default);
            check(results.Total == 1 && results.Items[0].MessageId == "duplicate", "真实 PostgreSQL 支持机器人、群聊和 Chat ID 联合筛选");
            var firstApi = new ApiRequestLog(message.Id, "quote", "get_air_quote",
                "{\"origin\":\"SZX,CAN\",\"destination\":\"SIN\",\"delivery_time\":\"2026-12-11\"}");
            firstApi.Complete("succeeded");
            db.ApiRequests.Add(firstApi);
            db.ApiRequests.Add(new ApiRequestLog(message.Id, "quote", "get_air_quote", "{\"origin\":\"PVG\"}"));
            db.BusinessResults.Add(new BusinessResult(anotherRobot, "quote", "报价", "[{\"request\":{\"destination\":\"MAD\"}}]"));
            await db.SaveChangesAsync();
            var requestReader = new ApiRequestDetailsService(db);
            var recorded = await requestReader.ForMessageAsync(message.Id, default);
            var historical = await requestReader.ForMessageAsync(anotherRobot.Id, default);
            check(recorded.Count == 2 && recorded[0].Parameters.Contains("SZX,CAN")
                && recorded[0].Outcome == "succeeded" && recorded[1].Outcome == "attempted"
                && historical.Count == 1 && historical[0].Parameters.Contains("MAD")
                && (await requestReader.ForMessageAsync(Guid.NewGuid(), default)).Count == 0,
                "请求参数按接收消息隔离持久化，多次调用和旧报价均可查看");
            await using (var lease = await RobotConnectionLease.TryAcquireAsync(connection, "lease-test", default))
            {
                await using var second = await RobotConnectionLease.TryAcquireAsync(connection, "lease-test", default);
                check(lease is not null && second is null, "同一机器人的 PostgreSQL 连接租约只能由一个实例持有");
                await lease!.CheckAsync(default);
            }
            await using (var next = await RobotConnectionLease.TryAcquireAsync(connection, "lease-test", default)) check(next is not null, "连接租约释放后可以重新接管");

            var secrets = new SecretProtector(new EphemeralDataProtectionProvider());
            var robot = Robot.Create("持续连接验证", "test-bot", secrets.Protect("test-secret"), "", true);
            db.Robots.Add(robot); await db.SaveChangesAsync();
            robot.ConfigureAutoReply(true, "quote", false, "", [Guid.NewGuid()]); await db.SaveChangesAsync();
            var quoteMessage = new ReceivedMessage(robot.Id, robot.Name, "quote-once", "req-quote", "sales-user", "", "single", "text", "10件200kg2方到LAX", "{}", null);
            check(await repository.InsertIfNewAsync(quoteMessage, default) && !await repository.InsertIfNewAsync(quoteMessage, default)
                && await db.AutoReplies.CountAsync(x => x.ReceivedMessageId == quoteMessage.Id && x.Status == "queued") == 1,
                "真实 PostgreSQL 将报价单聊和唯一后台任务一起入库");
            robot.ConfigureTracking(Guid.NewGuid()); await db.SaveChangesAsync();
            var englishQuote = new ReceivedMessage(robot.Id, robot.Name, "english-quote", "req-english-quote", "sales-user", "",
                "single", "text", "1 Pallet(s), 150cm × 140cm × 90cm, 445 KG  1.89CBM  to LHR", "{}", null);
            check(await repository.InsertIfNewAsync(englishQuote, default)
                && await db.AutoReplies.CountAsync(x => x.ReceivedMessageId == englishQuote.Id && x.Status == "queued") == 1
                && !await db.TrackingCommands.AnyAsync(x => x.Id == englishQuote.Id),
                "完整英文询价在配置轨迹模型时直接进入报价队列");
            var standaloneDestination = new ReceivedMessage(robot.Id, robot.Name, "quote-trailing-airport", "req-trailing-airport", "sales-user", "",
                "single", "text", "5件，200KG，1.5cbm，LEJ，请报价", "{}", null);
            check(await repository.InsertIfNewAsync(standaloneDestination, default)
                && await db.AutoReplies.CountAsync(x => x.ReceivedMessageId == standaloneDestination.Id && x.Status == "queued") == 1
                && !await db.TrackingCommands.AnyAsync(x => x.Id == standaloneDestination.Id),
                "货物数据后单一机场码的询价直接进入报价队列，不误入轨迹");
            await db.AutoReplies.Where(x => x.ReceivedMessageId == standaloneDestination.Id)
                .ExecuteUpdateAsync(x => x.SetProperty(y => y.Status, "skipped"));
            var hyphenRouteMessage = new ReceivedMessage(robot.Id, robot.Name, "quote-hyphen-route", "req-hyphen-route", "sales-user", "",
                "single", "text", "PVG-LAX\nPVG-LAX 14plts/3262kg/28.64cbm\n1.1*1.2*1.55*14", "{}", null);
            check(await repository.InsertIfNewAsync(hyphenRouteMessage, default)
                && await db.AutoReplies.CountAsync(x => x.ReceivedMessageId == hyphenRouteMessage.Id && x.Status == "queued") == 1
                && !await db.TrackingCommands.AnyAsync(x => x.Id == hyphenRouteMessage.Id),
                "连字符航线的完整询价进入报价队列，不误入轨迹");
            await db.AutoReplies.Where(x => x.ReceivedMessageId == hyphenRouteMessage.Id)
                .ExecuteUpdateAsync(x => x.SetProperty(y => y.Status, "skipped"));
            robot.ConfigureAutoReply(true, "quote", true, "", []); await db.SaveChangesAsync();
            var groupQuote = new ReceivedMessage(robot.Id, robot.Name, "group-quote-once", "req-group-quote", "sales-user",
                "wr-quote-group", "group", "text", "目的地 LAX，10件，200kg，2方", "{}", null);
            check(await repository.InsertIfNewAsync(groupQuote, default) && !await repository.InsertIfNewAsync(groupQuote, default)
                && await db.AutoReplies.CountAsync(x => x.ReceivedMessageId == groupQuote.Id && x.Status == "queued") == 1,
                "真实 PostgreSQL 在启用群聊回复时将群聊报价唯一入队");
            robot.ConfigureAutoReply(true, "quote", false, "", []); await db.SaveChangesAsync();
            var disabledGroupQuote = new ReceivedMessage(robot.Id, robot.Name, "group-quote-disabled", "req-disabled", "sales-user",
                "wr-quote-group", "group", "text", "目的地 LAX，10件，200kg，2方", "{}", null);
            check(await repository.InsertIfNewAsync(disabledGroupQuote, default)
                && !await db.AutoReplies.AnyAsync(x => x.ReceivedMessageId == disabledGroupQuote.Id),
                "真实 PostgreSQL 在关闭群聊回复时仅保存群聊消息，不触发报价");
            await db.AutoReplies.Where(x => x.ReceivedMessageId == quoteMessage.Id)
                .ExecuteUpdateAsync(x => x.SetProperty(y => y.Status, "skipped"));
            robot.ConfigureAutoReply(true, "quote", true, "", []); await db.SaveChangesAsync();
            var factory = new TestSocketFactory();
            var services = new ServiceCollection(); services.AddLogging();
            var quoteConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
            {
                ["ConnectionStrings:Postgres"] = connection, ["QuoteMcp:Transport"] = "http",
                ["QuoteMcp:Url"] = "https://quote.example.invalid/mcp", ["QuoteMcp:ToolName"] = "get_air_quote"
            }).Build();
            services.AddSingleton<IConfiguration>(quoteConfig);
            var quoteStub = new QuoteStubHandler();
            using var quoteHttp = new HttpClient(quoteStub);
            services.AddSingleton(new QuoteMcpClient(quoteHttp, quoteConfig));
            services.AddDbContext<BotDbContext>(o => o.UseNpgsql(connection));
            services.AddSingleton<ISecretProtector>(secrets); services.AddSingleton<IWeComSocketFactory>(factory);
            services.AddScoped<IInboxRepository, InboxRepository>(); services.AddScoped<IInboxService, InboxService>(); services.AddSingleton<WeComGateway>();
            services.AddScoped<IAutomationRepository, AutomationRepository>(); services.AddScoped<IRobotRepository, RobotRepository>();
            services.AddScoped<IAutoReplyService, AutoReplyService>();
            var fakeAi = new FakeAiClient(); services.AddSingleton<IAiCompletionClient>(fakeAi);
            services.AddSingleton<IImageInputService>(new FakeImageInputService());
            services.AddSingleton<IWeComGateway>(p => p.GetRequiredService<WeComGateway>());
            await using var provider = services.BuildServiceProvider();
            var gateway = provider.GetRequiredService<WeComGateway>();
            await gateway.StartAsync(default);
            try
            {
                await UntilAsync(() => Task.FromResult(gateway.GetStates().Any(x => x.RobotId == robot.Id && x.State == "online")));
                check(factory.Sockets.Count == 1, "后台自动连接已启用的机器人");
                var socket = factory.Sockets.Last();
                var quoteWorker = new QuoteWorker(provider.GetRequiredService<IServiceScopeFactory>(), gateway,
                    provider.GetRequiredService<QuoteMcpClient>(), NullLogger<QuoteWorker>.Instance, quoteConfig);
                await quoteWorker.StartAsync(default);
                try
                {
                    await UntilAsync(async () => await db.AutoReplies.AsNoTracking()
                        .AnyAsync(x => x.ReceivedMessageId == groupQuote.Id && x.Status == "accepted"));
                    var groupReply = await db.AutoReplies.AsNoTracking().SingleAsync(x => x.ReceivedMessageId == groupQuote.Id);
                    check(socket.SentChatId == "wr-quote-group"
                        && await db.Messages.AsNoTracking().AnyAsync(x => x.Id == groupReply.Id
                            && x.TargetType == "group" && x.ChatId == "wr-quote-group" && x.Operator == "自动回复·报价"),
                        "群聊报价任务经 MCP 后发送到原群 Chat ID，并保存群聊发送审计");
                    check(await db.ApiRequests.AsNoTracking().AnyAsync(x => x.ReceivedMessageId == groupQuote.Id
                        && x.Service == "quote" && x.Operation == "findPriceInfors"
                        && x.ParametersJson.Contains("LAX") && x.Outcome == "succeeded"),
                        "实际报价任务将后端 API 参数关联到接收消息");
                    var activeSends = socket.Commands.Count(x => x == "aibot_send_msg");
                    socket.Publish(InboxTests.Frame("group-quote-stream", "group", content: "目的地 LAX，10件，200kg，2方"));
                    await UntilAsync(async () => await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "group-quote-stream" && reply.Status == "accepted"
                        select reply.Id).AnyAsync());
                    var streamFrames = socket.Streams.Where(x => x.RequestId == "callback-1").ToArray();
                    check(streamFrames.Length >= 2 && !streamFrames[0].Finish && streamFrames[^1].Finish
                        && streamFrames.All(x => x.StreamId == streamFrames[0].StreamId)
                        && streamFrames[^1].Content == "群聊测试报价"
                        && socket.Commands.Count(x => x == "aibot_send_msg") == activeSends,
                        "群聊回调显示进度并在原消息结束报价，不额外主动发送");
                    var beforeImageQuote = quoteStub.Arguments.Count(x => x.GetProperty("destination").GetString() == "AMS");
                    socket.Publish(InboxTests.Frame("single-image-inquiry", type: "image"));
                    socket.Publish(InboxTests.Frame("single-image-inquiry", type: "image"));
                    await UntilAsync(async () => await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "single-image-inquiry" && reply.Status == "accepted"
                        select reply.Id).AnyAsync());
                    var imageMessage = await db.ReceivedMessages.AsNoTracking().SingleAsync(x => x.MessageId == "single-image-inquiry");
                    var imagePrompt = await db.AutoReplies.AsNoTracking().SingleAsync(x => x.ReceivedMessageId == imageMessage.Id);
                    check(imagePrompt.ReplyContent.Contains("请确认图片识别")
                        && quoteStub.Arguments.Count(x => x.GetProperty("destination").GetString() == "AMS") == beforeImageQuote
                        && imageMessage.ProtectedMedia == ""
                        && imageMessage.Content.Contains("图片识别文字")
                        && !imageMessage.PayloadJson.Contains("sensitive-key"),
                        "重复图片只识别一次，识别文字可审计，媒体凭据用后清除且确认前不调用 MCP");
                    socket.Publish(InboxTests.Frame("single-image-confirm", content: "确认"));
                    await UntilAsync(async () => await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "single-image-confirm" && reply.Status == "accepted"
                        select reply.Id).AnyAsync());
                    check(quoteStub.Arguments.Count(x => x.GetProperty("destination").GetString() == "AMS") == beforeImageQuote + 1
                        && quoteStub.Arguments.Last(x => x.GetProperty("destination").GetString() == "AMS").GetProperty("piece").GetInt32() == 4,
                        "用户确认图片识别字段后复用原报价 MCP 流程，只调用一次");
                    var missingMedia = InboxTests.Frame("single-image-missing-media", type: "image")
                        .Replace("\"aeskey\":\"sensitive-key\"", "\"aeskey\":\"\"", StringComparison.Ordinal);
                    socket.Publish(missingMedia);
                    await UntilAsync(async () => await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "single-image-missing-media" && reply.Status == "accepted"
                        select reply.Id).AnyAsync());
                    check(await db.AutoReplies.AsNoTracking().AnyAsync(x => x.ReplyContent.Contains("没有取得可识别的图片"))
                        && quoteStub.Arguments.Count(x => x.GetProperty("destination").GetString() == "AMS") == beforeImageQuote + 1,
                        "缺少媒体密钥的图片明确提示重发，不进入报价调用");
                    quoteStub.PausedDestination = "MAD";
                    var firstParallel = "5CTN/0.3CBM/78KG 到MAD";
                    var secondParallel = "5CTN/0.3CBM/78KG 到LHR";
                    socket.Publish(InboxTests.Frame("same-user-mad", "group", content: firstParallel));
                    socket.Publish(InboxTests.Frame("same-user-lhr", "group", content: secondParallel));
                    try
                    {
                        await UntilAsync(() => Task.FromResult(quoteStub.Arguments.Any(x => x.GetProperty("all_content").GetString() == firstParallel)
                            && quoteStub.Arguments.Any(x => x.GetProperty("all_content").GetString() == secondParallel)));
                        check(true, "同一发送人的两张完整询价在首票 MCP 未返回时均已开始查价");
                        check(await db.QuoteDrafts.AsNoTracking().AnyAsync(x => x.RobotId == robot.Id && x.Status == "processing"),
                            "MCP 尚未返回时草稿保持查价中状态");
                    }
                    finally { quoteStub.ResumePausedQuote.TrySetResult(); }
                    try
                    {
                        await UntilAsync(async () => await (from reply in db.AutoReplies.AsNoTracking()
                            join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                            where (incoming.MessageId == "same-user-mad" || incoming.MessageId == "same-user-lhr") && reply.Status == "accepted"
                            select reply.Id).CountAsync() == 2);
                    }
                    catch (TaskCanceledException)
                    {
                        var states = await (from reply in db.AutoReplies.AsNoTracking()
                            join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                            where incoming.MessageId == "same-user-mad" || incoming.MessageId == "same-user-lhr"
                            select incoming.MessageId + ":" + reply.Status + ":" + reply.Result).ToListAsync();
                        throw new Exception("并行报价未完成：" + string.Join(" | ", states));
                    }
                    quoteStub.PausedDestination = null;
                    check(!await db.QuoteDrafts.AsNoTracking().AnyAsync(x => x.RobotId == robot.Id && x.Status == "processing"),
                        "MCP 返回后草稿不再停留在查价中状态");
                    socket.Publish(InboxTests.Frame("group-quote-dimensions", "group", content: "目的地 LAX，2件80kg，每件尺寸60×40×50cm"));
                    await UntilAsync(async () => await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "group-quote-dimensions" && reply.Status == "accepted"
                        select reply.Id).AnyAsync());
                    check(quoteStub.Arguments.Any(x => x.GetProperty("piece").GetInt32() == 2
                        && Math.Abs(x.GetProperty("volume").GetDouble() - 0.24) < 0.000001
                        && x.GetProperty("all_content").GetString() == "目的地 LAX，2件80kg，每件尺寸60×40×50cm"),
                        "完整尺寸经群聊报价任务换算为 m³ 并传给 MCP");
                    var toolCalls = quoteStub.Arguments.Count;
                    socket.Publish(InboxTests.Frame("group-quote-incomplete", "group", content: "目的地 LAX，2件80kg，尺寸60×40×50cm"));
                    await UntilAsync(async () => await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "group-quote-incomplete" && reply.Status == "accepted"
                        select reply.Id).AnyAsync());
                    check(quoteStub.Arguments.Count == toolCalls && await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "group-quote-incomplete" && reply.ReplyContent.Contains("每组尺寸对应的件数")
                        select reply.Id).AnyAsync(),
                        "尺寸组数不明确时先在原群请求补充，不调用 MCP");
                    socket.Publish(InboxTests.Frame("group-quote-other-sender", "group", content: "0.8方")
                        .Replace("\"userid\":\"receiver-test\"", "\"userid\":\"another-user\"", StringComparison.Ordinal));
                    await UntilAsync(async () => await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "group-quote-other-sender" && reply.Status == "accepted"
                        select reply.Id).AnyAsync());
                    check(quoteStub.Arguments.Count == toolCalls && await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "group-quote-other-sender" && reply.ReplyContent.Contains("目的地机场")
                        select reply.Id).AnyAsync(), "同群其他发送人的体积不会补入当前业务员的询价");
                    socket.Publish(InboxTests.Frame("group-quote-supplement", "group", content: "每件尺寸60×40×50cm"));
                    await UntilAsync(async () => await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "group-quote-supplement" && reply.Status == "accepted"
                        select reply.Id).AnyAsync());
                    check(quoteStub.Arguments.Any(x => x.GetProperty("all_content").GetString()
                        == "目的地 LAX，2件80kg，尺寸60×40×50cm\n每件尺寸60×40×50cm"
                        && Math.Abs(x.GetProperty("volume").GetDouble() - 0.24) < 0.000001)
                        && await db.QuoteDrafts.AsNoTracking().AnyAsync(x => x.RobotId == robot.Id && x.Status == "quoted"),
                        "真实群聊跨消息补齐尺寸后引用本票原文查价，并持久化完成状态");
                    var airlineInquiry = "5CTN/0.3CBM/78KG 麻烦帮看看CA,O3价格";
                    socket.Publish(InboxTests.Frame("group-quote-airline-first", "group", content: airlineInquiry));
                    await UntilAsync(async () => await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "group-quote-airline-first" && reply.Status == "accepted"
                            && reply.ReplyContent.Contains("目的地机场")
                        select reply.Id).AnyAsync());
                    socket.Publish(InboxTests.Frame("group-quote-airline-destination", "group", content: "FRA"));
                    await UntilAsync(async () => await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "group-quote-airline-destination" && reply.Status == "accepted"
                        select reply.Id).AnyAsync());
                    check(quoteStub.Arguments.Any(x => x.GetProperty("destination").GetString() == "FRA"
                        && x.GetProperty("piece").GetInt32() == 5
                        && x.GetProperty("all_content").GetString() == airlineInquiry + "\nFRA"),
                        "群聊缺目的地后单独回复机场码即可查价并保留指定航司原文");
                    var afterSupplement = quoteStub.Arguments.Count;
                    socket.Publish(InboxTests.Frame("group-quote-new-partial", "group", content: "目的地 SFO，3件90kg"));
                    await UntilAsync(async () => await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "group-quote-new-partial" && reply.Status == "accepted"
                        select reply.Id).AnyAsync());
                    check(quoteStub.Arguments.Count == afterSupplement, "新票缺体积时追问，不复用上一票体积");
                    socket.Publish(InboxTests.Frame("group-quote-new-volume", "group", content: "总体积0.5方"));
                    await UntilAsync(async () => await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "group-quote-new-volume" && reply.Status == "accepted"
                        select reply.Id).AnyAsync());
                    check(quoteStub.Arguments.Any(x => x.GetProperty("destination").GetString() == "SFO"
                        && x.GetProperty("piece").GetInt32() == 3 && x.GetProperty("volume").GetDouble() == 0.5
                        && x.GetProperty("all_content").GetString() == "目的地 SFO，3件90kg\n总体积0.5方"),
                        "新票增量补充体积后查价，MCP 原文不混入上一票");
                    var svoInquiry = "深圳发SVO，2PLT，400KG，2.5CBM，请报价";
                    socket.Publish(InboxTests.Frame("route-shenzhen-svo", "group", content: svoInquiry));
                    await UntilAsync(async () => await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "route-shenzhen-svo" && reply.Status == "accepted"
                        select reply.Id).AnyAsync());
                    check(quoteStub.Arguments.Any(x => x.GetProperty("all_content").GetString() == svoInquiry
                        && x.GetProperty("origin").GetString() == "SZX" && x.GetProperty("destination").GetString() == "SVO"),
                        "深圳发机场码的自然表达在实际报价任务中传入 SZX 起运地");
                    var frankfurtFirst = "深圳发法兰克福，400KG，请报价";
                    socket.Publish(InboxTests.Frame("route-frankfurt-first", "group", content: frankfurtFirst));
                    await UntilAsync(async () => await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "route-frankfurt-first" && reply.Status == "accepted"
                        select reply.Id).AnyAsync());
                    socket.Publish(InboxTests.Frame("route-frankfurt-supplement", "group", content: "2件，2cbm"));
                    await UntilAsync(async () => await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "route-frankfurt-supplement" && reply.Status == "accepted"
                        select reply.Id).AnyAsync());
                    check(quoteStub.Arguments.Any(x => x.GetProperty("all_content").GetString() == frankfurtFirst + "\n2件，2cbm"
                        && x.GetProperty("origin").GetString() == "SZX" && x.GetProperty("destination").GetString() == "FRA"
                        && x.GetProperty("piece").GetInt32() == 2 && x.GetProperty("gross_weight").GetDouble() == 400
                        && x.GetProperty("volume").GetDouble() == 2),
                        "分轮补充后实际 MCP 入参使用 SZX 至 FRA 和完整本票资料");
                    var quoteModel = new AiModelEndpoint();
                    quoteModel.Update("字段模型", "测试", "https://model.example.invalid/chat/completions", "test-model", "chat",
                        secrets.Protect("test-key"), true, 5, 512);
                    db.AiModels.Add(quoteModel);
                    robot.ConfigureAutoReply(true, "quote", true, "", [quoteModel.Id]); await db.SaveChangesAsync();
                    fakeAi.Generate = _ => throw new AiCompletionException("模型生成未完成，切换下一模型。");
                    var shorthand = "2pallets/589.19kgs/120x100x106cm+120x100x102cm，货在东莞，可深圳/广州出，飞HYD，货好了";
                    var beforeTwoRoutes = socket.Commands.Count(x => x == "aibot_send_msg");
                    socket.Publish(InboxTests.Frame("group-quote-model-fallback", "group", content: shorthand));
                    await UntilAsync(async () => await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "group-quote-model-fallback" && reply.Status == "accepted"
                        select reply.Id).AnyAsync());
                    check(socket.Commands.Count(x => x == "aibot_send_msg") == beforeTwoRoutes
                        && quoteStub.Arguments.Count(x => x.GetProperty("all_content").GetString() == shorthand) == 1
                        && quoteStub.Arguments.Any(x => x.GetProperty("all_content").GetString() == shorthand
                            && x.GetProperty("origin").GetString() == "SZX,CAN")
                        && quoteStub.Arguments.Any(x => x.GetProperty("destination").GetString() == "HYD"
                            && Math.Abs(x.GetProperty("volume").GetDouble() - 2.496) < 0.000001)
                        && await (from reply in db.AutoReplies.AsNoTracking()
                            join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                            where incoming.MessageId == "group-quote-model-fallback" && reply.Attempts.Contains("模型生成未完成")
                            select reply.Id).AnyAsync(),
                        "模型响应不可用时记录原因，两个起运地通过一次 MCP 调用查价");
                    socket.Publish(InboxTests.Frame("simple-quote-fast-path", "group", content: "5CTN/0.3CBM/78KG 到MAD"));
                    await UntilAsync(async () => await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "simple-quote-fast-path" && reply.Status == "accepted"
                        select reply.Id).AnyAsync());
                    check(await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "simple-quote-fast-path" && reply.ModelName == "报价 MCP"
                            && !reply.Attempts.Contains("模型生成未完成")
                        select reply.Id).AnyAsync(), "明确格式的完整询价直接查价，不等待已配置的故障模型");
                    fakeAi.Generate = _ => "{\"fields\":{\"destination\":{\"value\":\"LAX\",\"evidence\":\"洛杉矶\"}}}";
                    socket.Publish(InboxTests.Frame("group-quote-model-extract", "group", content: "发洛杉矶，2件80kg，0.3方"));
                    await UntilAsync(async () => await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "group-quote-model-extract" && reply.Status == "accepted"
                        select reply.Id).AnyAsync());
                    check(quoteStub.Arguments.Any(x => x.GetProperty("all_content").GetString() == "发洛杉矶，2件80kg，0.3方"
                        && x.GetProperty("destination").GetString() == "LAX"),
                        "模型凭当前客户原文证据补全自然语言目的地后调用 MCP");
                    var longQuote = string.Concat(Enumerable.Repeat("报价😀\n", 1500));
                    quoteStub.CustomerReply = longQuote;
                    var streamBeforeLong = socket.Streams.Count;
                    var sendsBeforeLong = socket.SentContents.Count;
                    socket.Publish(InboxTests.Frame("group-quote-long-reply", "group", content: "发洛杉矶，2件80kg，0.3方"));
                    await UntilAsync(async () => await (from reply in db.AutoReplies.AsNoTracking()
                        join incoming in db.ReceivedMessages.AsNoTracking() on reply.ReceivedMessageId equals incoming.Id
                        where incoming.MessageId == "group-quote-long-reply" && reply.Status == "accepted"
                        select reply.Id).AnyAsync());
                    var finalChunks = socket.Streams.Skip(streamBeforeLong).Where(x => x.Finish).Select(x => x.Content).ToArray();
                    var proactiveChunks = socket.SentContents.Skip(sendsBeforeLong).ToArray();
                    check(finalChunks.Length == 1 && proactiveChunks.Length > 0
                        && finalChunks[0] + string.Concat(proactiveChunks) == longQuote,
                        "超长 MCP 报价在企微分条发送完整内容，不按 4096 字节截断");
                    quoteStub.CustomerReply = "模拟修订报价";
                    var priorQuote = new QuoteDraft(robot.Id, "single", "", "amend-user");
                    priorQuote.Save(JsonSerializer.Serialize(QuoteDialogue.Apply(new QuoteDialogueState(),
                        "LAX 2PLT/100KG/1CBM", new Dictionary<string, object>()).State));
                    priorQuote.BeginQuote(); priorQuote.Complete();
                    db.QuoteDrafts.Add(priorQuote); await db.SaveChangesAsync();
                    async Task<AutoReplyLog> AmendTurn(string id, string content)
                    {
                        var incoming = new ReceivedMessage(robot.Id, robot.Name, id, id, "amend-user", "",
                            "single", "text", content, "{}", null);
                        check(await repository.InsertIfNewAsync(incoming, default), "修订消息唯一入队");
                        try
                        {
                            await UntilAsync(async () => await db.AutoReplies.AsNoTracking()
                                .AnyAsync(x => x.ReceivedMessageId == incoming.Id && x.Status == "accepted"));
                        }
                        catch (TaskCanceledException ex)
                        {
                            var pending = await db.AutoReplies.AsNoTracking().SingleAsync(x => x.ReceivedMessageId == incoming.Id);
                            throw new InvalidOperationException($"修订回合 {id} 未完成：{pending.Status}；{pending.Result}；{pending.Attempts}", ex);
                        }
                        return await db.AutoReplies.AsNoTracking().SingleAsync(x => x.ReceivedMessageId == incoming.Id);
                    }
                    var callsBeforeAmend = quoteStub.Arguments.Count;
                    var amendment = await AmendTurn("amend-data", "MXP数据增加到3pallets/808kgs/2.6cbm");
                    check(amendment.ReplyContent.Contains("新票") && quoteStub.Arguments.Count == callsBeforeAmend
                        && await db.QuoteDrafts.AsNoTracking().AnyAsync(x => x.RobotId == robot.Id
                            && x.SenderUserId == "amend-user" && x.Status == "collecting"),
                        "已完成报价收到结构化修订时先确认票据关系，不直接调用 MCP");
                    var choice = await AmendTurn("amend-choice", "新票");
                    check(choice.ReplyContent.Contains("MXP") && quoteStub.Arguments.Count == callsBeforeAmend,
                        "只确认新票时仍需确认目的地，不提前查价");
                    var completedAmendment = await AmendTurn("amend-destination", "MXP 是目的地");
                    check(quoteStub.Arguments.Count == callsBeforeAmend + 1
                        && quoteStub.Arguments.Last().GetProperty("destination").GetString() == "MXP"
                        && await db.QuoteDrafts.AsNoTracking().AnyAsync(x => x.Id == priorQuote.Id && x.Status == "quoted"),
                        "确认新票及目的地后只查一次 MXP，原报价保留不改写");
                    var snapshot = await db.BusinessResults.AsNoTracking()
                        .SingleAsync(x => x.SourceMessageId == completedAmendment.ReceivedMessageId);
                    check(snapshot.Kind == "quote" && snapshot.Content == "模拟修订报价"
                        && snapshot.DataJson.Contains("quoted", StringComparison.Ordinal),
                        "API 原始结果与直接发送的报价归属同一业务快照");
                    robot.ConfigureChatFallback(true, quoteModel.Id, ""); await db.SaveChangesAsync();
                    fakeAi.Generate = _ => "这是基于已返回报价的精简说明。";
                    var callsBeforeFollowup = quoteStub.Arguments.Count;
                    var firstFollowup = await AmendTurn("amend-followup-1", "把刚才的报价精简一下");
                    check(firstFollowup.Mode == "ai" && firstFollowup.ReferencedResultId == snapshot.Id
                        && fakeAi.Prompts.Last().Contains("模拟修订报价", StringComparison.Ordinal)
                        && quoteStub.Arguments.Count == callsBeforeFollowup
                        && !await db.TrackingCommands.AsNoTracking().AnyAsync(x => x.Id == firstFollowup.ReceivedMessageId),
                        "报价后追问读取同一会话的 API 结果，由模型回复且不重复查价或误入轨迹");
                    var secondFollowup = await AmendTurn("amend-followup-2", "那只看 MXP 的呢");
                    check(secondFollowup.ReferencedResultId == snapshot.Id
                        && quoteStub.Arguments.Count == callsBeforeFollowup,
                        "连续追问保持业务结果引用，不重复调用 MCP");
                    const string ordInquiry = "ORD 4/4811/4.02 141*102*70，帮我查询这一票的价格";
                    var newQuote = await AmendTurn("amend-ord-new", ordInquiry);
                    check(newQuote.Mode == "quote" && quoteStub.Arguments.Count == callsBeforeFollowup + 1
                        && quoteStub.Arguments.Last().GetProperty("destination").GetString() == "ORD"
                        && quoteStub.Arguments.Last().GetProperty("all_content").GetString() == ordInquiry,
                        "已讨论旧结果后，紧凑 ORD 数据开启独立新询价而非沿用 MXP 对话");
                    var ordResult = await db.BusinessResults.AsNoTracking()
                        .SingleAsync(x => x.SourceMessageId == newQuote.ReceivedMessageId);
                    var ordFollowup = await AmendTurn("amend-ord-followup", "这次报价按起运地精简");
                    check(ordFollowup.ReferencedResultId == ordResult.Id
                        && quoteStub.Arguments.Count == callsBeforeFollowup + 1,
                        "新询价完成后，后续追问自动引用新结果");
                    var brSource = new ReceivedMessage(robot.Id, robot.Name, "br-reference-source", "br-reference-source",
                        "amend-user", "", "single", "text", "BR SZX-TPE-SIN 方案", "{}", null);
                    db.ReceivedMessages.Add(brSource);
                    var brSnapshot = new BusinessResult(brSource, "quote",
                        "方案 1 | BR SZX-TPE-SIN，参考运价 42.50 CNY/KG。", "{}");
                    db.BusinessResults.Add(brSnapshot);
                    var informationModel = new AiModelEndpoint();
                    informationModel.Update("资料模型", "测试", "https://maas.qianwenaiapi.com/compatible-mode/v1/responses",
                        "qwen4-max", "responses", secrets.Protect("test-key"), true, 15, 1024);
                    db.AiModels.Add(informationModel);
                    robot.ConfigureChatFallback(true, informationModel.Id, "");
                    await db.SaveChangesAsync();
                    quoteConfig["ChatWebSearch:Enabled"] = "true";
                    fakeAi.GenerateForPrompt = (_, prompt, input) => prompt.StartsWith("只判断当前信息问题", StringComparison.Ordinal)
                        ? "{\"resultIndex\":0,\"needsWeb\":true,\"evidence\":\"BR 的 TPE-SIN\"}"
                        : "BR 续程机型需以具体航班和日期核验。";
                    var aircraft = await AmendTurn("amend-br-aircraft", "BR 的 TPE-SIN续程是什么机型？");
                    check(aircraft.Mode == "ai" && aircraft.ReferencedResultId == brSnapshot.Id
                        && quoteStub.Arguments.Count == callsBeforeFollowup + 1
                        && !fakeAi.Prompts.Last().Contains("42.50", StringComparison.Ordinal)
                        && !fakeAi.Prompts.Last().Contains("API 结构化结果", StringComparison.Ordinal),
                        $"结果后的航班资料问题引用对应方案并联网，搜索请求不携带报价数据且不重新询价（mode={aircraft.Mode}, result={aircraft.ReferencedResultId}, expected={brSnapshot.Id}, calls={quoteStub.Arguments.Count}）");
                    quoteConfig["ChatWebSearch:Enabled"] = "false";
                    robot.ConfigureChatFallback(true, quoteModel.Id, "");
                    fakeAi.GenerateForPrompt = null;
                    await db.SaveChangesAsync();
                    robot.ConfigureTracking(null); await db.SaveChangesAsync();
                    fakeAi.Generate = _ => "今天具体天气需要实时数据源；我可以讨论深圳的一般气候。";
                    var weatherChat = await AmendTurn("amend-weather-chat", "今天深圳的天气怎么样？");
                    check(weatherChat.Mode == "ai" && weatherChat.ReferencedResultId is null
                        && !fakeAi.Prompts.Last().Contains("模拟修订报价", StringComparison.Ordinal)
                        && !fakeAi.Prompts.Last().Contains("API 结构化结果", StringComparison.Ordinal)
                        && fakeAi.Conversations.Last().Count == 1
                        && quoteStub.Arguments.Count == callsBeforeFollowup + 1,
                        "天气等普通新话题不注入旧报价快照或报价对话历史");
                    var weatherFollowup = await AmendTurn("amend-weather-followup", "那明天呢？");
                    check(weatherFollowup.ReferencedResultId is null
                        && fakeAi.Conversations.Last().Count == 3
                        && fakeAi.Conversations.Last()[0].Content == "今天深圳的天气怎么样？"
                        && quoteStub.Arguments.Count == callsBeforeFollowup + 1,
                        "普通天气追问继续保留自身上下文且不恢复旧报价");
                    var pendingRevision = await AmendTurn("amend-pending-second", "MXP数据增加到3pallets/808kgs/2.6cbm");
                    check(pendingRevision.ReplyContent.Contains("新票")
                        && quoteStub.Arguments.Count == callsBeforeFollowup + 1,
                        "上一票修改关系未确认时继续等待，不误查价");
                    const string freshInquiry = "FRA 2/200/1.5，请报价";
                    var freshQuote = await AmendTurn("amend-fresh-fra", freshInquiry);
                    check(freshQuote.Mode == "quote" && quoteStub.Arguments.Count == callsBeforeFollowup + 2
                        && quoteStub.Arguments.Last().GetProperty("destination").GetString() == "FRA"
                        && quoteStub.Arguments.Last().GetProperty("all_content").GetString() == freshInquiry,
                        "等待旧票确认期间，独立完整新询价覆盖待确认状态");
                    var otherSender = new ReceivedMessage(robot.Id, robot.Name, "amend-followup-other", "amend-followup-other",
                        "another-user", "", "single", "text", "把刚才的报价精简一下", "{}", null);
                    check(await repository.InsertIfNewAsync(otherSender, default), "另一发送人的结果追问独立入队");
                    await UntilAsync(async () => await db.AutoReplies.AsNoTracking()
                        .AnyAsync(x => x.ReceivedMessageId == otherSender.Id && x.Status == "accepted"));
                    var isolated = await db.AutoReplies.AsNoTracking().SingleAsync(x => x.ReceivedMessageId == otherSender.Id);
                    check(isolated.ReferencedResultId is null && isolated.ReplyContent.Contains("没有找到", StringComparison.Ordinal)
                        && quoteStub.Arguments.Count == callsBeforeFollowup + 2,
                        "不同发送人不能读取同一会话的报价快照");
                    async Task<AutoReplyLog> SingaporeTurn(string id, string content, string sender = "singapore-user")
                    {
                        var incoming = new ReceivedMessage(robot.Id, robot.Name, id, id, sender, "",
                            "single", "text", content, "{}", null);
                        await repository.InsertIfNewAsync(incoming, default);
                        await UntilAsync(async () => await db.AutoReplies.AsNoTracking()
                            .AnyAsync(x => x.ReceivedMessageId == incoming.Id && x.Status == "accepted"));
                        return await db.AutoReplies.AsNoTracking().SingleAsync(x => x.ReceivedMessageId == incoming.Id);
                    }
                    var singaporeRequest = await SingaporeTurn("singapore-route-request",
                        "只需要报深圳、广州机场飞到新加坡SIN的空运费即可，不需要考虑始发港和目的港的杂费");
                    check(singaporeRequest.Mode == "quote" && singaporeRequest.ReplyContent.Contains("总件数")
                        && await db.QuoteDrafts.AsNoTracking().AnyAsync(x => x.RobotId == robot.Id
                            && x.SenderUserId == "singapore-user" && x.Status == "collecting"),
                        "只指定路线和报价范围的请求进入报价草稿，保留缺项追问");
                    var callsBeforeSingapore = quoteStub.Arguments.Count;
                    var singaporeCargo = await SingaporeTurn("singapore-cargo",
                        "深圳或者广州到新加坡，3托盘/750KG/110*110*155CM，货好时间11号");
                    check(singaporeCargo.Mode == "quote" && quoteStub.Arguments.Count == callsBeforeSingapore + 1
                        && quoteStub.Arguments.Last().GetProperty("destination").GetString() == "SIN"
                        && quoteStub.Arguments.Last().GetProperty("origin").GetString() == "SZX,CAN",
                        "补齐件重尺寸后查询新加坡双起运地价格，不重复进入自由对话");
                    var callsBeforeRange = quoteStub.Arguments.Count;
                    var singaporeRange = await SingaporeTurn("singapore-weight-range",
                        "深圳或广州到新加坡，3托盘，600-750KG左右，5.63cbm，按当前价格查询");
                    check(singaporeRange.Mode == "quote" && singaporeRange.ReplyContent.Contains("总毛重")
                        && quoteStub.Arguments.Count == callsBeforeRange,
                        "重量区间留在本票草稿中确认，不能取上限自动调用报价 API");
                    var naturalRange = await SingaporeTurn("singapore-natural-range",
                        "询空运方案价格，要深圳、广州飞出的，11号珠海提货 3托盘 /600-750KG左右/ 110*110*155 CM 去新加坡 美容仪配件无电池电机",
                        "natural-range-user");
                    check(naturalRange.Mode == "quote" && naturalRange.ReplyContent.Contains("总毛重")
                        && quoteStub.Arguments.Count == callsBeforeRange
                        && await db.QuoteDrafts.AsNoTracking().AnyAsync(x => x.RobotId == robot.Id
                            && x.SenderUserId == "natural-range-user" && x.Status == "collecting"),
                        "自然表达的方案询价独立进入报价草稿，而不是自由对话反复追问");
                    var naturalFollowup = await SingaporeTurn("singapore-natural-followup",
                        "12月11日提货,只要机场到机场价格", "natural-range-user");
                    var naturalDraft = await db.QuoteDrafts.AsNoTracking().Where(x => x.RobotId == robot.Id
                        && x.SenderUserId == "natural-range-user" && x.Status == "collecting")
                        .OrderByDescending(x => x.UpdatedAt).FirstOrDefaultAsync();
                    var naturalState = naturalDraft is null ? null
                        : JsonSerializer.Deserialize<QuoteDialogueState>(naturalDraft.StateJson);
                    check(naturalFollowup.Mode == "quote" && naturalFollowup.ReplyContent.Contains("总毛重")
                        && quoteStub.Arguments.Count == callsBeforeRange
                        && naturalState?.CustomerMessages.Count == 2
                        && naturalState.Fields.GetValueOrDefault("delivery_time") == "2026-12-11"
                        && naturalState.CustomerMessages[^1].Contains("12月11日提货", StringComparison.Ordinal),
                        "用户补充日期与报价范围继续写入上一票草稿，不丢上下文");
                    const string szxOrdInquiry = "SZX-ORD 4/4811/4.02 141*102*70，帮我查询这一票的价格";
                    var routeQuote = await AmendTurn("amend-szx-ord", szxOrdInquiry);
                    var routeArguments = quoteStub.Arguments.Last();
                    check(routeQuote.Mode == "quote" && routeArguments.GetProperty("origin").GetString() == "SZX"
                        && routeArguments.GetProperty("destination").GetString() == "ORD"
                        && routeArguments.GetProperty("piece").GetInt32() == 4
                        && routeArguments.GetProperty("gross_weight").GetDouble() == 4811
                        && Math.Abs(routeArguments.GetProperty("volume").GetDouble() - 4.02) < 0.000001
                        && routeArguments.GetProperty("all_content").GetString() == szxOrdInquiry,
                        "SZX-ORD 紧凑新询价绕开旧结果对话并完整调用报价 MCP");
                    var callsBeforeSpecial = quoteStub.Arguments.Count;
                    var specialQuestion = await AmendTurn("amend-special-question", "LAX 2件/80kg/0.3cbm，液体带磁");
                    check(specialQuestion.Mode == "quote" && specialQuestion.ReplyContent.Contains("液体")
                        && specialQuestion.ReplyContent.Contains("仅查基础运价")
                        && quoteStub.Arguments.Count == callsBeforeSpecial,
                        "多个无法筛选的货物条件先提示报价边界，不调用 MCP");
                    var specialCorrection = await AmendTurn("amend-special-correction", "不带磁");
                    check(specialCorrection.Mode == "quote" && specialCorrection.ReplyContent.Contains("液体")
                        && !specialCorrection.ReplyContent.Contains("磁性")
                        && quoteStub.Arguments.Count == callsBeforeSpecial,
                        "待确认草稿的货物条件否定继续走询价，不误入自由对话");
                    var specialConfirmation = await AmendTurn("amend-special-confirm", "仅查基础运价");
                    var confirmedArguments = quoteStub.Arguments.Last();
                    check(specialConfirmation.Mode == "quote" && quoteStub.Arguments.Count == callsBeforeSpecial + 1
                        && !confirmedArguments.TryGetProperty("cargo_type", out _)
                        && confirmedArguments.GetProperty("all_content").GetString() == "LAX 2件/80kg/0.3cbm，液体带磁\n不带磁\n仅查基础运价"
                        && specialConfirmation.ReplyContent.Contains("未被报价接口单独筛选"),
                        "客户确认后沿用同一票基础字段，MCP 保留原文且回复再次标注限制");
                    fakeAi.Generate = _ => "{\"fields\":{\"origin\":{\"value\":\"CAN\",\"evidence\":\"广州\"}}}";
                    const string adjacentInquiry = "JFK，4件，555KG，2.5CBM，7号货好，可深圳广州出";
                    var adjacentQuote = await AmendTurn("amend-adjacent-origins", adjacentInquiry);
                    var adjacentArguments = quoteStub.Arguments.Last();
                    check(adjacentQuote.Mode == "quote" && adjacentArguments.GetProperty("origin").GetString() == "SZX,CAN"
                        && adjacentArguments.GetProperty("destination").GetString() == "JFK"
                        && adjacentArguments.GetProperty("all_content").GetString() == adjacentInquiry,
                        "真实回调到 MCP 链路中，相邻深圳广州双起运地覆盖模型单一广州并保留本票原文");
                    var readyDate = QuoteDeliveryDateResolver.Today.AddDays(2);
                    var readyInquiry = $"200CARTONS/3200KGS/11.2CBM TO AMS 1:286 货{readyDate.Month}月{readyDate.Day}号好";
                    var readyQuote = await AmendTurn("amend-cargo-ready-date", readyInquiry);
                    var readyArguments = quoteStub.Arguments.Last();
                    check(readyQuote.Mode == "quote" && readyArguments.GetProperty("delivery_time").GetString() == readyDate.ToString("yyyy-MM-dd")
                        && readyArguments.GetProperty("all_content").GetString() == readyInquiry,
                        "真实回调到 MCP 链路中，货在月日号备好时传递标准货好日期并保留原文");
                    var beforeOriginFollowup = quoteStub.Arguments.Count;
                    var partialOriginQuote = await AmendTurn("amend-origin-partial", "目的地 LHR，4件555KG");
                    var originFollowup = await AmendTurn("amend-origin-followup", "可深圳广州出");
                    check(partialOriginQuote.Mode == "quote" && originFollowup.Mode == "quote"
                        && originFollowup.ReplyContent.Contains("总体积")
                        && quoteStub.Arguments.Count == beforeOriginFollowup,
                        "双起运地作为待补本票的独立消息时继续询价而不转普通对话");
                    var originCompleted = await AmendTurn("amend-origin-volume", "2.5CBM");
                    check(originCompleted.Mode == "quote" && quoteStub.Arguments.Count == beforeOriginFollowup + 1
                        && quoteStub.Arguments.Last().GetProperty("origin").GetString() == "SZX,CAN"
                        && quoteStub.Arguments.Last().GetProperty("all_content").GetString()
                            == "目的地 LHR，4件555KG\n可深圳广州出\n2.5CBM",
                        "分轮补充双起运地后 MCP 保留两地与本票全部客户原文");
                    const string noOriginInquiry = "25/6375/ 44.5方   1.02*1.02*1.71*25  ORD  8号操作吧  看看价格";
                    var noOriginQuote = await AmendTurn("quote-without-optional-origin", noOriginInquiry);
                    var noOriginArgs = quoteStub.Arguments.Last();
                    check(noOriginQuote.Mode == "quote" && noOriginArgs.GetProperty("destination").GetString() == "ORD"
                        && noOriginArgs.GetProperty("gross_weight").GetDouble() == 6375
                        && !noOriginArgs.TryGetProperty("origin", out _)
                        && !noOriginArgs.TryGetProperty("delivery_time", out _)
                        && noOriginArgs.GetProperty("all_content").GetString() == noOriginInquiry,
                        "真实简写询价不要求起运地和货好时间，直接调用报价 MCP");
                    const string noReadyDateInquiry = "PVG TO JED 3.43CBM/1433KGS(1:418KGS)/3PLT 普货\n146*91*74CM\n181*91*74CM*2看看上海飞的运费";
                    var noReadyDateQuote = await AmendTurn("quote-without-optional-ready-date", noReadyDateInquiry);
                    var noReadyDateArgs = quoteStub.Arguments.Last();
                    check(noReadyDateQuote.Mode == "quote" && noReadyDateArgs.GetProperty("destination").GetString() == "JED"
                        && noReadyDateArgs.GetProperty("gross_weight").GetDouble() == 1433
                        && !noReadyDateArgs.TryGetProperty("delivery_time", out _)
                        && noReadyDateArgs.GetProperty("all_content").GetString() == noReadyDateInquiry,
                        "真实英文航线询价不要求货好时间，直接调用报价 MCP");
                    fakeAi.GenerateForPrompt = (_, prompt, message) => prompt.StartsWith("只判断当前消息", StringComparison.Ordinal)
                        ? "{\"route\":\"quote\",\"evidence\":\"报价看下\"}"
                        : prompt.StartsWith("只复核当前消息", StringComparison.Ordinal)
                            ? "{\"relation\":\"new_quote\",\"evidence\":\"目的地 IST\"}"
                        : message.Contains("总件数4个木箱", StringComparison.Ordinal)
                            ? "{\"fields\":{\"origin\":{\"value\":\"URC\",\"evidence\":\"urc 直飞ist\"},\"piece\":{\"value\":4,\"evidence\":\"总件数4个木箱\",\"unit_kind\":\"box\"}}}"
                            : message.Contains("4个木箱", StringComparison.Ordinal)
                                ? "{\"fields\":{\"piece\":{\"value\":4,\"evidence\":\"4个木箱\",\"unit_kind\":\"box\"}}}"
                                : "{\"fields\":{}}";
                    const string directFlightInquiry = "urc 直飞ist ，总件数4个木箱总毛重2000kg，总体积4cbm ，单件尺寸长宽高各1米。近期什么价格";
                    var directFlightQuote = await AmendTurn("quote-direct-flight-wooden-crates", directFlightInquiry);
                    var directFlightArgs = quoteStub.Arguments.Last();
                    check(directFlightQuote.Mode == "quote"
                        && directFlightArgs.GetProperty("origin").GetString() == "URC"
                        && directFlightArgs.GetProperty("destination").GetString() == "IST"
                        && directFlightArgs.GetProperty("piece").GetInt32() == 4
                        && directFlightArgs.GetProperty("gross_weight").GetDouble() == 2000
                        && directFlightArgs.GetProperty("volume").GetDouble() == 4
                        && !directFlightArgs.TryGetProperty("delivery_time", out _)
                        && directFlightArgs.GetProperty("all_content").GetString() == directFlightInquiry,
                        "真实木箱直飞询价绕过自由对话，直接调用报价 MCP");
                    var callsBeforeIncompleteFlight = quoteStub.Arguments.Count;
                    var incompleteFlight = await AmendTurn("quote-direct-flight-incomplete",
                        "目的地 IST，4个木箱总毛重2000kg，报价看下");
                    var flightReadyDay = QuoteDeliveryDateResolver.Today.AddDays(2);
                    var flightReadyReply = await AmendTurn("quote-direct-flight-ready-date", $"{flightReadyDay.Day}号货好");
                    check(incompleteFlight.Mode == "quote" && incompleteFlight.ReplyContent.Contains("总体积")
                        && flightReadyReply.Mode == "quote" && flightReadyReply.ReplyContent.Contains("总体积")
                        && !flightReadyReply.ReplyContent.Contains("货好时间")
                        && quoteStub.Arguments.Count == callsBeforeIncompleteFlight,
                        $"模型识别的待补报价草稿接收货好日期追问，只追问缺少的总体积 (first={incompleteFlight.Mode}:{incompleteFlight.ReplyContent}, second={flightReadyReply.Mode}:{flightReadyReply.ReplyContent}, calls={quoteStub.Arguments.Count - callsBeforeIncompleteFlight})");
                    fakeAi.GenerateForPrompt = null;
                    fakeAi.GenerateForPrompt = (_, prompt, _) => prompt.StartsWith("只判断当前消息", StringComparison.Ordinal)
                        ? "{\"route\":\"quote\",\"evidence\":\"有方案吗\"}"
                        : "{\"fields\":{\"origin\":{\"value\":\"SZX,CAN\",\"evidence\":\"广州 或者 深圳机场\"},\"destination\":{\"value\":\"GRU\",\"evidence\":\"巴西GRU机场\"}}}";
                    const string schemeInquiry = "广州 或者 深圳机场，直飞 或者转飞方式，要达到 巴西GRU机场 有方案吗";
                    var callsBeforeScheme = quoteStub.Arguments.Count;
                    var schemeTurn = await SingaporeTurn("quote-route-scheme-gru", schemeInquiry, "scheme-user");
                    check(schemeTurn.Mode == "quote" && schemeTurn.ReplyContent.Contains("总件数")
                        && schemeTurn.ReplyContent.Contains("总毛重") && schemeTurn.ReplyContent.Contains("总体积")
                        && quoteStub.Arguments.Count == callsBeforeScheme
                        && await db.QuoteDrafts.AsNoTracking().AnyAsync(x => x.RobotId == robot.Id
                            && x.SenderUserId == "scheme-user" && x.Status == "collecting"),
                        "不含报价关键词的航线方案请求经模型意图进入报价草稿，缺件重体时不调用 API");
                    quoteStub.CustomerReply = "模拟中转报价";
                    quoteStub.Quotes = JsonSerializer.SerializeToElement(new[] {
                        new { company_code = "BR", line = "SZX-TPE-SIN", price = "40.5" },
                        new { company_code = "QR", line = "SZX-DOH-SIN", price = "41" } });
                    fakeAi.GenerateForPrompt = (_, prompt, input) =>
                        prompt.StartsWith("只判断当前信息问题", StringComparison.Ordinal)
                            ? "{\"resultIndex\":0,\"needsWeb\":false,\"filtersExistingResult\":true,\"evidence\":\""
                                + (input.Contains("刚才", StringComparison.Ordinal) ? "刚才" : "再避开TPE") + "\"}"
                        : prompt.StartsWith("只判断当前消息", StringComparison.Ordinal)
                            ? "{\"route\":\"result\"}"
                        : prompt.StartsWith("只提取用户当前消息对已返回报价", StringComparison.Ordinal)
                            ? input.Contains("再避开TPE", StringComparison.Ordinal)
                                ? "{\"fields\":{},\"transit\":{\"evidence\":\"再避开TPE\",\"include\":[],\"exclude\":[{\"code\":\"TPE\",\"evidence\":\"避开TPE\"}],\"includeMode\":\"any\",\"replace\":false}}"
                                : "{\"fields\":{},\"transit\":{\"evidence\":\"只留经DOH\",\"include\":[{\"code\":\"DOH\",\"evidence\":\"经DOH\"}],\"exclude\":[],\"includeMode\":\"any\",\"replace\":true}}"
                        : "{\"fields\":{},\"transit\":{\"evidence\":\"只经TPE，不要经多哈\",\"include\":[{\"code\":\"TPE\",\"evidence\":\"只经TPE\"}],\"exclude\":[{\"code\":\"DOH\",\"evidence\":\"不要经多哈\"}],\"includeMode\":\"any\",\"replace\":true}}";
                    var transitQuote = await SingaporeTurn("transit-quote", "SZX-SIN 3件750KG5.63方，只经TPE，不要经多哈，报价", "transit-user");
                    var transitArgs = quoteStub.Arguments.Last();
                    check(transitQuote.Mode == "quote" && transitArgs.GetProperty("transit_filter").GetProperty("include")[0].GetString() == "TPE"
                        && transitArgs.GetProperty("transit_filter").GetProperty("exclude")[0].GetString() == "DOH",
                        "自然语言中转限制进入原报价流程的 MCP 本地筛选参数");
                    var apiCallsBeforeFilter = quoteStub.Arguments.Count;
                    var filteredQuote = await SingaporeTurn("transit-followup", "把刚才报价只留经DOH的方案", "transit-user");
                    check(filteredQuote.Mode == "ai" && filteredQuote.ReplyContent.Contains("未重新查询实时价格")
                        && quoteStub.Arguments.Count == apiCallsBeforeFilter && quoteStub.FilterArguments.Count == 1
                        && quoteStub.FilterArguments.Last().GetProperty("transit_filter").GetProperty("include")[0].GetString() == "DOH",
                        "已返回报价的中转筛选使用保存的原始结果，不重复调用上游报价 API");
                    var filterRevision = await SingaporeTurn("transit-followup-2", "再避开TPE", "transit-user");
                    var revisedFilter = quoteStub.FilterArguments.Last().GetProperty("transit_filter");
                    check(filterRevision.Mode == "ai" && quoteStub.Arguments.Count == apiCallsBeforeFilter
                        && quoteStub.FilterArguments.Count == 2
                        && revisedFilter.GetProperty("include")[0].GetString() == "DOH"
                        && revisedFilter.GetProperty("exclude")[0].GetString() == "TPE",
                        "连续结果追问基于上次已筛选快照追加限制，仍不重新查价");
                    quoteStub.Quotes = JsonSerializer.SerializeToElement(new[] {
                        new { company_code = "PO", line = "PVG-LEJ-FRA", price = "39" },
                        new { company_code = "EK", line = "PVG-DXB-FRA", price = "41" },
                        new { company_code = "QR", line = "PVG-DOH-FRA", price = "42" },
                        new { company_code = "LH", line = "PVG-FRA", price = "43" } });
                    fakeAi.GenerateForPrompt = (_, prompt, input) =>
                        prompt.StartsWith("只判断当前消息", StringComparison.Ordinal)
                            ? "{\"route\":\"quote\",\"evidence\":\"看看\"}"
                        : prompt.StartsWith("只复核当前消息", StringComparison.Ordinal)
                            ? "{\"relation\":\"result\",\"evidence\":\"看看\"}"
                        : prompt.StartsWith("只判断当前信息问题", StringComparison.Ordinal)
                            ? "{\"resultIndex\":0,\"needsWeb\":false,\"filtersExistingResult\":true,\"filterKind\":\"selection\",\"evidence\":\"看看\"}"
                        : prompt.StartsWith("只提取当前消息对已返回报价 API", StringComparison.Ordinal)
                            ? "{\"includeAirlines\":[{\"code\":\"LH\",\"evidence\":\"汉莎 LH\"},{\"code\":\"CV\",\"evidence\":\"卢森堡货航 CV\"},{\"code\":\"AF\",\"evidence\":\"法荷航 AF/KL\"},{\"code\":\"KL\",\"evidence\":\"法荷航 AF/KL\"}],\"excludeAirlines\":[],\"lowestOnly\":false,\"baseRateOnly\":false,\"ambiguity\":\"\"}"
                        : "{\"fields\":{}}";
                    var selectionSource = await SingaporeTurn("selection-source",
                        "PVG-FRA 49件289kg2.13方，请报价", "selection-user");
                    var callsBeforeSelection = quoteStub.Arguments.Count;
                    var selectionResult = await SingaporeTurn("selection-followup",
                        "看看汉莎 LH、卢森堡货航 CV、法荷航 AF/KL 方案", "selection-user");
                    var selectionArgs = quoteStub.FilterArguments.Last();
                    check(selectionSource.Mode == "quote" && selectionResult.Mode == "ai"
                        && selectionResult.ReferencedResultId is not null
                        && selectionResult.ReplyContent.Contains("未重新查询实时价格")
                        && selectionResult.ReplyContent.Contains("CV")
                        && quoteStub.Arguments.Count == callsBeforeSelection
                        && selectionArgs.GetProperty("snapshot_quotes").GetArrayLength() == 4
                        && selectionArgs.GetProperty("snapshot_filter").GetProperty("includeAirlines")
                            .EnumerateArray().Select(x => x.GetString()).SequenceEqual(["LH", "CV", "AF", "KL"]),
                        "灵活航司追问即使首次被模型误判询价，也从 API 原始报价筛选且不重复调用上游");
                    fakeAi.GenerateForPrompt = (_, prompt, _) => prompt.StartsWith("只判断当前消息", StringComparison.Ordinal)
                        ? "{\"route\":\"chat\"}" : "这是普通话题。";
                    var unrelated = await SingaporeTurn("selection-unrelated", "周末聊聊电影", "selection-user");
                    check(unrelated.Mode == "ai" && unrelated.ReferencedResultId is null
                        && quoteStub.Arguments.Count == callsBeforeSelection,
                        "存在旧报价时普通话题不被误当成二次筛选或新询价");
                    quoteStub.Quotes = null;
                    fakeAi.GenerateForPrompt = null;
                }
                finally { using var quoteShutdown = new CancellationTokenSource(TimeSpan.FromSeconds(10)); await quoteWorker.StopAsync(quoteShutdown.Token); }
                robot.ConfigureAutoReply(false, "knowledge", true, "", []); await db.SaveChangesAsync();
                socket.Publish(InboxTests.Frame("persistent-incoming", "group")); socket.Publish(InboxTests.Frame("persistent-incoming", "group"));
                await UntilAsync(async () => await db.ReceivedMessages.CountAsync(x => x.RobotId == robot.Id && x.MessageId == "persistent-incoming") == 1);
                check(await db.ReceivedMessages.CountAsync(x => x.RobotId == robot.Id && x.MessageId == "persistent-incoming") == 1, "持续连接收到的消息经过生产存储路径入库并去重");
                var receipt = await gateway.SendAsync(robot.BotId, "test-secret", "group", "wr-incoming-group", "simulated only", default);
                check(receipt.Ok && factory.Sockets.Count == 1, "主动发送复用接收连接，不另开 WebSocket");
                var knowledge = new KnowledgeEntry(); knowledge.Update(robot.Id, "自动回复集成测试", "", "自动回复测试答案", "exact", 10, true);
                db.KnowledgeEntries.Add(knowledge); robot.ConfigureAutoReply(true, "knowledge", true, "", []); await db.SaveChangesAsync();
                var callback = InboxTests.Frame("auto-integration", "group", content: "自动回复集成测试");
                var sendCount = socket.Commands.Count(x => x == "aibot_send_msg"); socket.Publish(callback); socket.Publish(callback);
                await UntilAsync(async () => await db.Messages.AnyAsync(x => x.RobotId == robot.Id && x.Operator == "自动回复·知识库" && x.Status == DeliveryStatus.Accepted));
                check(socket.Commands.Count(x => x == "aibot_send_msg") == sendCount + 1 && socket.SentChatId == "wr-incoming-group", "真实 PostgreSQL 回调入库、知识匹配、复用连接回复及重复回调去重完整链路");
                check(await db.Messages.AnyAsync(x => x.RobotId == robot.Id && x.Operator == "自动回复·知识库"), "自动回复同时写入生产发送审计记录");
                socket.Abort();
                await UntilAsync(() => Task.FromResult(factory.Sockets.Count == 2 && gateway.GetStates().Any(x => x.State == "online")));
                check(factory.Sockets.Count == 2, "网络断开后后台退避重连并重新认证");
                factory.Sockets.Last().Publish("""{"cmd":"aibot_event_callback","body":{"event":{"eventtype":"disconnected_event"}}}""");
                await UntilAsync(() => Task.FromResult(gateway.GetStates().Any(x => x.State == "conflict")));
                gateway.Reconnect(robot.Id);
                await UntilAsync(() => Task.FromResult(factory.Sockets.Count == 3 && gateway.GetStates().Any(x => x.State == "online")));
                check(factory.Sockets.Count == 3, "被其他客户端接管后暂停，管理员可手动重新连接");
                robot.Update(robot.Name, robot.BotId, null, "", false); await db.SaveChangesAsync();
                await UntilAsync(() => Task.FromResult(gateway.GetStates().Any(x => x.State == "disabled")));
                check(factory.Sockets.Last().State != WebSocketState.Open, "停用机器人自动关闭连接");
                robot.Update(robot.Name, robot.BotId, secrets.Protect("new-secret"), "", true); await db.SaveChangesAsync();
                await UntilAsync(() => Task.FromResult(factory.Sockets.Count == 4 && gateway.GetStates().Any(x => x.State == "online")));
                check((await gateway.SendAsync(robot.BotId, "new-secret", "single", "user", "simulated", default)).Ok, "启用和更换 Secret 后自动建立新连接");
                var receivedHistoryCount = await db.ReceivedMessages.CountAsync(x => x.RobotId == robot.Id);
                db.Robots.Remove(robot); await db.SaveChangesAsync();
                await UntilAsync(() => Task.FromResult(gateway.GetStates().Count == 0));
                check(await db.ReceivedMessages.CountAsync(x => x.RobotId == robot.Id) == receivedHistoryCount,
                    "删除机器人关闭连接并保留历史接收记录");

                var trackingRobot = Robot.Create("轨迹流式验证", "test-tracking-progress", secrets.Protect("tracking-secret"), "", true);
                trackingRobot.ConfigureTracking(Guid.NewGuid());
                db.Robots.Add(trackingRobot);
                await db.SaveChangesAsync();
                await UntilAsync(() => Task.FromResult(gateway.GetStates().Any(x => x.RobotId == trackingRobot.Id && x.State == "online")));
                var trackingSocket = factory.Sockets.Last();
                trackingSocket.Publish(InboxTests.Frame("tracking-stream", content: "帮我订阅 545-98910626 的轨迹"));
                await UntilAsync(() => Task.FromResult(!trackingSocket.Streams.IsEmpty));
                var initial = trackingSocket.Streams.First();
                var inbound = await db.ReceivedMessages.AsNoTracking().SingleAsync(x => x.RobotId == trackingRobot.Id && x.MessageId == "tracking-stream");
                check(!initial.Finish && initial.Content.Contains("正在识别你的指令")
                    && await db.TrackingCommands.AnyAsync(x => x.Id == inbound.Id && x.Status == "queued"),
                    "轨迹命令仍排队时企微已经收到识别进度");
                await gateway.UpdateReplyStreamAsync(trackingRobot.BotId, "tracking-secret", inbound.Id, "订阅成功。", true, default);
                var final = trackingSocket.Streams.Last();
                check(final.Finish && final.RequestId == initial.RequestId && final.StreamId == initial.StreamId && final.Content == "订阅成功。",
                    "轨迹进度和执行结果共用原企微回调与流 ID");
            }
            finally { using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(15)); await gateway.StopAsync(shutdown.Token); }
            await TrackingTests.RunPostgresAsync(db, secrets, check);
        }
        finally
        {
            // Only the uniquely named disposable database created by this run is removed.
            if (!database.StartsWith("aibot_verify_", StringComparison.Ordinal) || database.Length != 45) throw new InvalidOperationException("Unexpected verification database name.");
            await using var drop = new NpgsqlCommand($"DROP DATABASE \"{database}\" WITH (FORCE)", admin); await drop.ExecuteNonQueryAsync();
        }
    }
    private sealed class TestSocketFactory : IWeComSocketFactory
    {
        public ConcurrentQueue<PersistentSocket> Sockets { get; } = new();
        public Task<WebSocket> ConnectAsync(CancellationToken ct) { var socket = new PersistentSocket(); Sockets.Enqueue(socket); return Task.FromResult<WebSocket>(socket); }
    }
    private sealed class FakeImageInputService : IImageInputService
    {
        public Task<ImageAnalysis> AnalyzeAsync(Robot robot, ReceivedMessage message, CancellationToken ct) =>
            Task.FromResult(new ImageAnalysis("quote", "目的地 AMS，4件，500kg，2cbm，请报价", 1));
    }
    private sealed class QuoteStubHandler : HttpMessageHandler
    {
        public ConcurrentQueue<JsonElement> Arguments { get; } = new();
        public ConcurrentQueue<JsonElement> FilterArguments { get; } = new();
        public JsonElement? Quotes { get; set; }
        public string CustomerReply { get; set; } = "群聊测试报价";
        public string? PausedDestination { get; set; }
        public TaskCompletionSource ResumePausedQuote { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var method = json.RootElement.GetProperty("method").GetString();
            var requestArgs = method == "tools/call" ? json.RootElement.GetProperty("params").GetProperty("arguments") : default;
            var toolName = method == "tools/call" ? json.RootElement.GetProperty("params").GetProperty("name").GetString() : null;
            if (toolName == "get_air_quote") Arguments.Enqueue(requestArgs.Clone());
            if (toolName == "filter_air_quote_result") FilterArguments.Enqueue(requestArgs.Clone());
            if (toolName == "get_air_quote" && json.RootElement.GetProperty("params").GetProperty("arguments")
                .GetProperty("destination").GetString() == PausedDestination)
                await ResumePausedQuote.Task.WaitAsync(ct);
            object? reply = method != "tools/call" ? null : toolName == "filter_air_quote_result"
                ? new { status = "quoted", customerReply = "模拟重筛选报价", quotes = requestArgs.GetProperty("snapshot_quotes"),
                    defaultExpiryDate = "2026-12-10" }
                : (object)new { status = "quoted", customerReply = CustomerReply, quotes = Quotes,
                    requestParameters = requestArgs.EnumerateObject().Where(x => x.Name != "transit_filter")
                        .ToDictionary(x => x.Name, x => x.Value.Clone()) };
            var body = method switch
            {
                "initialize" => "{\"result\":{\"protocolVersion\":\"2025-03-26\",\"capabilities\":{}}}",
                "tools/call" => JsonSerializer.Serialize(new { result = new { structuredContent = reply } }),
                _ => "{}"
            };
            return new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
