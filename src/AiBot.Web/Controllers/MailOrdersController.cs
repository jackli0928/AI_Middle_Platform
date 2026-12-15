using AiBot.Application;
using AiBot.Domain;
using AiBot.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AiBot.Web.Controllers;

[Authorize]
public sealed class MailOrdersController(IMailOrders orders, IMailSorting sorting, IMailRevisions revisions, DatabaseState database) : Controller
{
    private string Actor => User.Identity?.Name ?? "管理员";

    [HttpGet]
    public async Task<IActionResult> Index(string? scope, CancellationToken ct)
    {
        if (!database.Ready) return StatusCode(503);
        return View(await orders.ListAsync(scope, ct));
    }

    [HttpPost]
    public async Task<IActionResult> Create(string scope, string title, Guid? mailId, CancellationToken ct, Guid? creationKey = null)
    {
        if (!database.Ready) return StatusCode(503);
        if (!ModelState.IsValid) return BadRequest();
        try
        {
            var id = await orders.CreateAsync(scope, title, Actor, ct, creationKey);
            return mailId is { } source ? RedirectToAction(nameof(FromMail), new { id = source, orderId = id }) : RedirectToAction(nameof(Details), new { id });
        }
        catch (InvalidMailException ex) { TempData["Error"] = ex.Message; return RedirectToAction(nameof(Index)); }
    }

    [HttpGet]
    public async Task<IActionResult> Details(Guid id, CancellationToken ct)
    {
        if (!database.Ready) return StatusCode(503);
        return await orders.FindAsync(id, ct) is { } result ? View(result) : NotFound();
    }

    [HttpGet]
    public async Task<IActionResult> FromMail(Guid id, Guid? orderId, CancellationToken ct, string? scope = null)
    {
        if (!database.Ready) return StatusCode(503);
        if (await sorting.FindAsync(id, ct) is not { } mail) return NotFound();
        var selected = orderId is { } key ? (await orders.FindAsync(key, ct))?.Draft : null;
        return View(new MailOrderSource(mail, await orders.ListAsync(scope, ct), selected) {
            Scope = scope, Matches = string.IsNullOrWhiteSpace(scope) ? [] : await orders.SuggestAsync(id, scope, ct) });
    }

    [HttpPost]
    public async Task<IActionResult> Propose(Guid orderId, int revision, Guid mailId, int mailRevision, string segment,
        string reason, string kind, Dictionary<string, string?>? selected, CancellationToken ct)
    {
        if (!database.Ready) return StatusCode(503);
        if (!ModelState.IsValid) return BadRequest();
        try
        {
            await orders.ProposeAsync(orderId, revision, mailId, mailRevision, segment, reason, kind,
                (selected ?? []).Where(x => !string.IsNullOrWhiteSpace(x.Value)).ToDictionary(x => x.Key, x => x.Value!), Actor, ct);
            TempData["Success"] = "已生成建议，核对差异后再应用到订单草稿。";
            return RedirectToAction(nameof(Details), new { id = orderId });
        }
        catch (InvalidMailException ex) { TempData["Error"] = ex.Message; return RedirectToAction(nameof(FromMail), new { id = mailId, orderId }); }
    }

    [HttpPost]
    public async Task<IActionResult> Decide(Guid orderId, Guid eventId, int revision, bool apply, CancellationToken ct)
    {
        if (!database.Ready) return StatusCode(503);
        if (!ModelState.IsValid) return BadRequest();
        try
        {
            if (!await orders.DecideAsync(orderId, eventId, revision, apply, Actor, ct))
                TempData["Error"] = "建议或订单版本已变化，请重新载入并生成新建议。";
            else TempData["Success"] = apply ? "已应用到草稿，未写入外部订单系统。" : "已拒绝此建议。";
        }
        catch (InvalidMailException ex) { TempData["Error"] = ex.Message; }
        return RedirectToAction(nameof(Details), new { id = orderId });
    }

    [HttpGet]
    public async Task<IActionResult> History(Guid mailId, CancellationToken ct)
    {
        if (!database.Ready) return StatusCode(503);
        if (await sorting.FindAsync(mailId, ct) is not { } mail) return NotFound();
        return View(new MailHistoryPage(mail, await revisions.ListAsync(mailId, ct)));
    }

    [HttpPost]
    public async Task<IActionResult> Link(Guid orderId, int revision, Guid mailId, int mailRevision, string segment, string reason, bool active, CancellationToken ct)
    {
        if (!database.Ready) return StatusCode(503);
        if (!ModelState.IsValid) return BadRequest();
        try
        {
            TempData["Success"] = await orders.SetLinkAsync(orderId, revision, mailId, mailRevision, segment, active, reason, Actor, ct)
                ? "关联已更新并保留审计；已有字段未自动撤销。" : "订单已变化，请重新载入。";
        }
        catch (InvalidMailException ex) { TempData["Error"] = ex.Message; }
        return RedirectToAction(nameof(FromMail), new { id = mailId, orderId });
    }

    [HttpPost]
    public async Task<IActionResult> Revert(Guid orderId, Guid eventId, int revision, string reason, CancellationToken ct)
    {
        if (!database.Ready) return StatusCode(503);
        if (!ModelState.IsValid) return BadRequest();
        try { await orders.RevertAsync(orderId, eventId, revision, reason, Actor, ct); TempData["Success"] = "已创建撤销补偿事件，原事件保留。"; }
        catch (InvalidMailException ex) { TempData["Error"] = ex.Message; }
        return RedirectToAction(nameof(Details), new { id = orderId });
    }

    [HttpPost]
    public async Task<IActionResult> Merge(Guid sourceId, int revision, string target, string reason, CancellationToken ct)
    {
        if (!database.Ready) return StatusCode(503);
        if (!ModelState.IsValid || target?.Split(':') is not { Length: 2 } parts || !Guid.TryParse(parts[0], out var targetId) || !int.TryParse(parts[1], out var targetRevision)) return BadRequest();
        try { await orders.MergeAsync(sourceId, revision, targetId, targetRevision, reason, Actor, ct); return RedirectToAction(nameof(Details), new { id = targetId }); }
        catch (InvalidMailException ex) { TempData["Error"] = ex.Message; return RedirectToAction(nameof(Details), new { id = sourceId }); }
    }

    [HttpPost]
    public async Task<IActionResult> UndoMerge(Guid orderId, Guid mergeId, int sourceRevision, int targetRevision, string reason, CancellationToken ct)
    {
        if (!database.Ready) return StatusCode(503);
        if (!ModelState.IsValid) return BadRequest();
        try { TempData["Success"] = await orders.UndoMergeAsync(mergeId, sourceRevision, targetRevision, reason, Actor, ct) ? "已撤销合并并保留记录。" : "合并记录不存在。"; }
        catch (InvalidMailException ex) { TempData["Error"] = ex.Message; }
        return RedirectToAction(nameof(Details), new { id = orderId });
    }

    [HttpPost]
    public async Task<IActionResult> RestoreReview(Guid mailId, int revision, int sourceRevision, CancellationToken ct)
    {
        if (!database.Ready) return StatusCode(503);
        if (!ModelState.IsValid) return BadRequest();
        if (await sorting.FindAsync(mailId, ct) is not { } mail) return NotFound();
        if (mail.Revision != revision) { TempData["Error"] = "邮件已更新，请重新载入后恢复。"; return RedirectToAction(nameof(History), new { mailId }); }
        var source = (await revisions.ListAsync(mailId, ct)).FirstOrDefault(r => r.Revision == sourceRevision);
        if (source is null) return NotFound();
        var values = MailEffectiveFields.Resolve(source.Analysis, source.Review);
        var fields = mail.Analysis.Fields.Where(f => f.Key != "service" && values.ContainsKey(f.Key)).ToDictionary(f => f.Key, f => values[f.Key].Value);
        var review = new MailReview(source.Review?.Category ?? source.Analysis.Category, fields, false) {
            ClearedFields = mail.Analysis.Fields.Where(f => f.Key != "service" && !values.ContainsKey(f.Key)).Select(f => f.Key).ToArray(),
            RestoredFromRevision = sourceRevision };
        if (!await sorting.ReviewAsync(mail, review, Actor, ct)) TempData["Error"] = "邮件已更新，未恢复。";
        else TempData["Success"] = "已将历史有效值保存为待复核草稿；未覆盖原分析，也未回滚已应用的订单事件。";
        return RedirectToAction("Details", "MailSorting", new { id = mailId });
    }
}

public sealed record MailOrderSource(SortedMail Mail, IReadOnlyList<MailOrderDraft> Orders, MailOrderDraft? Selected)
{
    public string? Scope { get; init; }
    public IReadOnlyList<MailOrderMatch> Matches { get; init; } = [];
}
public sealed record MailHistoryPage(SortedMail Mail, IReadOnlyList<MailRevision> Revisions);
