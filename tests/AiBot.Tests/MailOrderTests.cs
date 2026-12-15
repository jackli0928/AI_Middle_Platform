using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using AiBot.Application;
using AiBot.Domain;
using AiBot.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace AiBot.Tests;

internal static class MailOrderTests
{
    public static async Task RunDatabaseAsync(BotDbContext db, DbContextOptions<BotDbContext> databaseOptions, Action<bool, string> check)
    {
        var opts = Options.Create(new MailSortingOptions());
        using var http = new HttpClient();
        var sorting = new PostgresMailSorting(db, opts, new MailModelSuggestions(http, opts));
        var orders = new PostgresMailOrders(db, sorting);
        async Task<SortedMail> Import(string body) => (await sorting.FindAsync(await sorting.ImportAsync(Encoding.UTF8.GetBytes(
            $"From: test@example.invalid\r\nTo: test@example.invalid\r\nSubject: 订舱申请\r\nMessage-ID: <{Guid.NewGuid():N}@example.invalid>\r\nContent-Type: text/plain; charset=utf-8\r\n\r\n{body}"), "test", "test", null, default), default))!;
        var mail = await Import("客户参考号: REF-1\n毛重: 300\n体积: 1");
        var creationKey = Guid.NewGuid();
        var id = await orders.CreateAsync("客户A", "订单1", "test", default, creationKey);
        check(await orders.CreateAsync("客户A", "订单1", "test", default, creationKey) == id, "同一创建请求重试不重复建草稿");
        var first = await orders.ProposeAsync(id, 0, mail.Id, mail.Revision, "票1", "人工核对客户A和REF-1", "supplement", new Dictionary<string, string> { ["gross"] = "300" }, "test", default);
        check((await orders.FindAsync(id, default))!.Draft.Fields.Count == 0, "提出订单建议不自动修改有效值");
        check(await orders.ProposeAsync(id, 0, mail.Id, mail.Revision, "票1", "人工核对客户A和REF-1", "supplement", new Dictionary<string, string> { ["gross"] = "300" }, "test", default) == first,
            "相同邮件版本和建议重试返回原事件");
        check(await orders.DecideAsync(id, first, 0, true, "reviewer", default) && await orders.DecideAsync(id, first, 0, true, "reviewer", default)
            && (await orders.FindAsync(id, default))!.Draft.Revision == 1, "人工应用幂等，重复确认不重复推进订单版本");
        var update = await Import("客户参考号: REF-1\n毛重: 320\n体积: 1");
        var change = await orders.ProposeAsync(id, 1, update.Id, update.Revision, "票1", "同票重量更正", "change", new Dictionary<string, string> { ["gross"] = "320" }, "test", default);
        var stale = await orders.ProposeAsync(id, 1, update.Id, update.Revision, "票1", "补充体积", "supplement", new Dictionary<string, string> { ["volume"] = "1" }, "test", default);
        check(await orders.DecideAsync(id, change, 1, true, "reviewer", default) && !await orders.DecideAsync(id, stale, 1, true, "other", default),
            "旧订单版本建议不能覆盖后来应用的变更");
        var changed = (await orders.FindAsync(id, default))!;
        check(changed.Draft.Fields["gross"].Value == "320" && changed.Events.Single(e => e.Id == change).Changes.Single().Before == "300"
            && changed.Draft.Fields["gross"].SourceMailId == update.Id, "320KG变更保留300KG旧值、来源邮件与版本");
        var confirm = await orders.ProposeAsync(id, 2, update.Id, update.Revision, "票1", "检查资料", "confirm", new Dictionary<string, string>(), "test", default);
        var refusedIncomplete = false;
        try { await orders.DecideAsync(id, confirm, 2, true, "reviewer", default); } catch (InvalidMailException) { refusedIncomplete = true; }
        check(refusedIncomplete && (await orders.FindAsync(id, default))!.Draft.Status == "draft", "邮件/动作复核不等于订单必填资料齐全");
        check(await orders.DecideAsync(id, stale, 2, false, "reviewer", default), "旧建议可拒绝，拒绝不修改字段");
        var cancel = await orders.ProposeAsync(id, 2, update.Id, update.Revision, "票1", "人工决定取消草稿", "cancel", new Dictionary<string, string>(), "test", default);
        check((await orders.FindAsync(id, default))!.Draft.Status == "draft" && await orders.DecideAsync(id, cancel, 2, true, "reviewer", default)
            && (await orders.FindAsync(id, default))!.Draft.Status == "cancelled", "取消须单独人工应用，不由邮件分类自动生效");

        var splitMail = await Import("客户参考号: MULTI\n毛重: 300\n毛重: 400");
        var a = await orders.CreateAsync("客户A", "多票A", "test", default);
        var b = await orders.CreateAsync("客户B", "多票B", "test", default);
        var ea = await orders.ProposeAsync(a, 0, splitMail.Id, 0, "票A", "人工拆分第一票", "supplement", new Dictionary<string, string> { ["gross"] = "300" }, "test", default);
        var eb = await orders.ProposeAsync(b, 0, splitMail.Id, 0, "票B", "人工拆分第二票", "supplement", new Dictionary<string, string> { ["gross"] = "400" }, "test", default);
        await orders.DecideAsync(a, ea, 0, true, "reviewer", default); await orders.DecideAsync(b, eb, 0, true, "reviewer", default);
        check((await orders.FindAsync(a, default))!.Draft.Fields["gross"].Value == "300" && (await orders.FindAsync(b, default))!.Draft.Fields["gross"].Value == "400",
            "同封多票候选可人工按票段分别写入不同客户范围草稿");
        var sourceStale = await orders.ProposeAsync(a, 1, update.Id, 0, "票A", "来源版本检查", "change", new Dictionary<string, string> { ["gross"] = "320" }, "test", default);
        await sorting.ReviewAsync(update, new("request", new() { ["gross"] = "330" }, true), "reviewer", default);
        var refusedStale = false;
        try { await orders.DecideAsync(a, sourceStale, 1, true, "reviewer", default); } catch (InvalidMailException) { refusedStale = true; }
        check(refusedStale && (await orders.FindAsync(a, default))!.Draft.Fields["gross"].Value == "300", "来源邮件更新后旧事件不能应用到订单");
        var fabricated = false;
        try { await orders.ProposeAsync(a, 1, splitMail.Id, 0, "票A", "无证据值", "change", new Dictionary<string, string> { ["gross"] = "999" }, "test", default); }
        catch (InvalidMailException) { fabricated = true; }
        check(fabricated, "订单提议拒绝没有邮件候选或人工确认依据的值");
        var history = new PostgresMailRevisions(db);
        check((await history.ListAsync(update.Id, default)).Count == 2, "版本查询可同时查看初始分析与人工复核结果");
        var concurrentId = await orders.CreateAsync("客户C", "并发测试", "test", default);
        var e1 = await orders.ProposeAsync(concurrentId, 0, splitMail.Id, 0, "票C", "并发1", "supplement", new Dictionary<string, string> { ["gross"] = "300" }, "test", default);
        var e2 = await orders.ProposeAsync(concurrentId, 0, splitMail.Id, 0, "票C", "并发2", "supplement", new Dictionary<string, string> { ["gross"] = "400" }, "test", default);
        await using (var db1 = new BotDbContext(databaseOptions))
        await using (var db2 = new BotDbContext(databaseOptions))
        {
            var writer1 = new PostgresMailOrders(db1, sorting); var writer2 = new PostgresMailOrders(db2, sorting);
            var outcomes = await Task.WhenAll(writer1.DecideAsync(concurrentId, e1, 0, true, "reviewer1", default), writer2.DecideAsync(concurrentId, e2, 0, true, "reviewer2", default));
            check(outcomes.Count(x => x) == 1 && (await orders.FindAsync(concurrentId, default))!.Draft.Revision == 1,
                "两个数据库连接并发应用同版建议只有一个成功");
        }
        await CheckPagesAsync(orders, sorting, history, a, update.Id, check);
    }

    private static async Task CheckPagesAsync(IMailOrders orders, IMailSorting sorting, IMailRevisions revisions, Guid orderId, Guid mailId, Action<bool, string> check)
    {
        await using var app = new TestApp();
        await using var isolated = app.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IMailOrders>(); services.AddSingleton(orders);
            services.RemoveAll<IMailSorting>(); services.AddSingleton(sorting);
            services.RemoveAll<IMailRevisions>(); services.AddSingleton(revisions);
        }));
        using var client = isolated.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var anonymous = await client.GetAsync("/MailOrders/Details/" + orderId);
        check(anonymous.StatusCode == HttpStatusCode.Redirect && anonymous.Headers.Location!.OriginalString.Contains("/Account/Login"), "订单草稿与邮件版本页面要求登录");
        var login = await client.GetStringAsync("/Account/Login");
        var token = WebUtility.HtmlDecode(Regex.Match(login, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["Username"] = "reviewer", ["Password"] = "PreviewOnly!2026", ["__RequestVerificationToken"] = token });
        await client.PostAsync("/Account/Login", form);
        check((await client.GetAsync("/MailOrders")).IsSuccessStatusCode && (await client.GetAsync("/MailOrders/Details/" + orderId)).IsSuccessStatusCode
            && (await client.GetAsync($"/MailOrders/FromMail/{mailId}?orderId={orderId}")).IsSuccessStatusCode
            && (await client.GetAsync($"/MailOrders/History?mailId={mailId}")).IsSuccessStatusCode,
            "草稿列表、差异详情、人工票段关联及邮件版本页面可访问");
        using var unprotected = new FormUrlEncodedContent(new Dictionary<string, string> { ["scope"] = "test", ["title"] = "test" });
        check((await client.PostAsync("/MailOrders/Create", unprotected)).StatusCode == HttpStatusCode.BadRequest, "订单写操作要求防伪令牌");
        var historyHtml = await client.GetStringAsync($"/MailOrders/History?mailId={mailId}");
        var historyToken = WebUtility.HtmlDecode(Regex.Match(historyHtml, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
        var before = (await sorting.FindAsync(mailId, default))!;
        using var restore = new FormUrlEncodedContent(new Dictionary<string, string> { ["mailId"] = mailId.ToString(), ["revision"] = before.Revision.ToString(),
            ["sourceRevision"] = "0", ["__RequestVerificationToken"] = historyToken });
        var restoredResponse = await client.PostAsync("/MailOrders/RestoreReview", restore);
        var restored = (await sorting.FindAsync(mailId, default))!;
        check(restoredResponse.StatusCode == HttpStatusCode.Redirect && restored.Review is { Confirmed: false, RestoredFromRevision: 0 }
            && restored.Review.Fields["gross"] == "320" && (await orders.FindAsync(orderId, default))!.Draft.Fields["gross"].Value == "300",
            "历史值可生成新复核草稿，不覆盖订单当前有效值");
    }
}
