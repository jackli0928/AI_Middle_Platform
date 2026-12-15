using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using AiBot.Domain;
using AiBot.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AiBot.Web.Controllers;

public sealed class FreightKnowledgeInput
{
    public Guid? Id { get; set; }
    [Required] public string Kind { get; set; } = "source";
    [Required, StringLength(240)] public string Title { get; set; } = "";
    [Required] public string Domain { get; set; } = "general";
    [Required] public string TransportMode { get; set; } = "multimodal";
    [Required] public string KnowledgeType { get; set; } = "reference";
    [StringLength(100)] public string Jurisdiction { get; set; } = "";
    [StringLength(500)] public string Applicability { get; set; } = "";
    [StringLength(30000)] public string Body { get; set; } = "";
    public Guid? SourceId { get; set; }
    [StringLength(200)] public string SourcePublisher { get; set; } = "";
    [StringLength(1024)] public string SourceUrl { get; set; } = "";
    [StringLength(300)] public string SourceLocator { get; set; } = "";
    [DataType(DataType.Date)] public DateOnly? EffectiveFrom { get; set; }
    [DataType(DataType.Date)] public DateOnly? EffectiveTo { get; set; }
    public IFormFile? File { get; set; }
    public static FreightKnowledgeInput From(FreightKnowledgeRecord x) => new() {
        Id = x.Id, Kind = x.Kind, Title = x.Title, Domain = x.Domain,
        TransportMode = x.TransportMode, KnowledgeType = x.KnowledgeType,
        Jurisdiction = x.Jurisdiction, Applicability = x.Applicability, Body = x.Body,
        SourceId = x.SourceId, SourcePublisher = x.SourcePublisher,
        SourceUrl = x.SourceUrl, SourceLocator = x.SourceLocator,
        EffectiveFrom = x.EffectiveFrom, EffectiveTo = x.EffectiveTo
    };
}

[Authorize]
public sealed class FreightKnowledgeController(BotDbContext db, IWebHostEnvironment environment) : Controller
{
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".pdf", ".docx", ".xlsx", ".xls", ".txt", ".md" };
    private string FileDirectory => Path.Combine(environment.ContentRootPath, "App_Data", "freight-knowledge");

    public async Task<IActionResult> Index(string? search, string? domain, string? status, string? kind, int page = 1, CancellationToken ct = default)
    {
        var query = db.FreightKnowledgeRecords.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(search)) {
            var term = search.Trim();
            query = query.Where(x => x.Title.Contains(term) || x.Body.Contains(term)
                || x.SourcePublisher.Contains(term) || x.Applicability.Contains(term));
        }
        if (!string.IsNullOrWhiteSpace(domain)) query = query.Where(x => x.Domain == domain);
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(x => x.Status == status);
        if (!string.IsNullOrWhiteSpace(kind)) query = query.Where(x => x.Kind == kind);
        const int pageSize = 30;
        var total = await query.CountAsync(ct);
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);
        ViewBag.Search = search; ViewBag.Domain = domain; ViewBag.Status = status; ViewBag.Kind = kind;
        ViewBag.Total = total; ViewBag.Page = page; ViewBag.TotalPages = totalPages;
        return View(await query.OrderByDescending(x => x.UpdatedAt).ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct));
    }

    public async Task<IActionResult> Details(Guid id, CancellationToken ct)
    {
        var record = await db.FreightKnowledgeRecords.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (record is null) return NotFound();
        ViewBag.Source = record.SourceId is { } sourceId
            ? await db.FreightKnowledgeRecords.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sourceId, ct) : null;
        ViewBag.Revisions = await db.FreightKnowledgeRevisions.AsNoTracking()
            .Where(x => x.RecordId == id).OrderByDescending(x => x.Number).ToListAsync(ct);
        return View(record);
    }

    public async Task<IActionResult> Revision(Guid id, int number, CancellationToken ct)
    {
        var revision = await db.FreightKnowledgeRevisions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.RecordId == id && x.Number == number, ct);
        return revision is null ? NotFound() : View(revision);
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid? id, CancellationToken ct)
    {
        var record = id is { } key
            ? await db.FreightKnowledgeRecords.AsNoTracking().SingleOrDefaultAsync(x => x.Id == key, ct) : null;
        if (id is not null && record is null) return NotFound();
        return await EditView(record is null ? new FreightKnowledgeInput() : FreightKnowledgeInput.From(record), ct);
    }

    private async Task<IActionResult> EditView(FreightKnowledgeInput input, CancellationToken ct)
    {
        ViewBag.Sources = await db.FreightKnowledgeRecords.AsNoTracking().Where(x => x.Kind == "source")
            .OrderBy(x => x.Title).ToListAsync(ct);
        return View("Edit", input);
    }

    [HttpPost]
    [RequestSizeLimit(55_000_000)]
    public async Task<IActionResult> Edit(FreightKnowledgeInput input, CancellationToken ct)
    {
        if (!ModelState.IsValid) return await EditView(input, ct);
        if (input.Kind == "article" && (input.SourceId is null ||
            !await db.FreightKnowledgeRecords.AnyAsync(x => x.Id == input.SourceId && x.Kind == "source", ct)))
            ModelState.AddModelError(nameof(input.SourceId), "知识条目必须关联已登记的原始资料。");
        if (input.File is not null && (input.Kind != "source" || input.File.Length is <= 0 or > 50_000_000 ||
            !AllowedExtensions.Contains(Path.GetExtension(input.File.FileName))))
            ModelState.AddModelError(nameof(input.File), "仅资料可上传 50 MB 以内的 PDF、Word、Excel 或文本文件。");
        if (!ModelState.IsValid) return await EditView(input, ct);
        var record = input.Id is { } id
            ? await db.FreightKnowledgeRecords.SingleOrDefaultAsync(x => x.Id == id, ct) : new FreightKnowledgeRecord();
        if (record is null) return NotFound();
        try {
            record.Update(input.Kind, input.Title, input.Domain, input.TransportMode, input.KnowledgeType,
                input.Jurisdiction ?? "", input.Applicability ?? "", input.Body ?? "", input.SourceId,
                input.SourcePublisher ?? "", input.SourceUrl ?? "", input.SourceLocator ?? "",
                input.EffectiveFrom, input.EffectiveTo, User.Identity?.Name ?? "admin");
            if (input.File is { } file) {
                Directory.CreateDirectory(FileDirectory);
                var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
                var stored = Guid.NewGuid().ToString("N") + extension;
                var path = Path.Combine(FileDirectory, stored);
                await using (var output = System.IO.File.Create(path)) await file.CopyToAsync(output, ct);
                await using var read = System.IO.File.OpenRead(path);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(read, ct));
                record.AttachFile(Path.GetFileName(file.FileName), stored, hash);
            }
        }
        catch (ArgumentException ex) { ModelState.AddModelError("", ex.Message); return await EditView(input, ct); }
        if (input.Id is null) db.FreightKnowledgeRecords.Add(record);
        db.FreightKnowledgeRevisions.Add(new FreightKnowledgeRevision(record, User.Identity?.Name ?? "admin"));
        await db.SaveChangesAsync(ct);
        TempData["Success"] = "已保存为草稿，审核后方可发布。";
        return RedirectToAction(nameof(Details), new { id = record.Id });
    }

    [HttpPost]
    public async Task<IActionResult> Publish(Guid id, CancellationToken ct)
    {
        var record = await db.FreightKnowledgeRecords.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (record is null) return NotFound();
        try {
            if (record.Kind == "article" && !await db.FreightKnowledgeRecords.AnyAsync(
                x => x.Id == record.SourceId && x.Kind == "source"
                    && x.PublishedRevision != null && x.Status != "retired", ct))
                throw new ArgumentException("关联资料须先完成审核发布。");
            record.Publish(User.Identity?.Name ?? "admin");
            db.FreightKnowledgeRevisions.Add(new FreightKnowledgeRevision(record, User.Identity?.Name ?? "admin"));
            await db.SaveChangesAsync(ct); TempData["Success"] = "已发布。";
        }
        catch (ArgumentException ex) { TempData["Error"] = ex.Message; }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> Retire(Guid id, CancellationToken ct)
    {
        var record = await db.FreightKnowledgeRecords.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (record is null) return NotFound();
        record.Retire(User.Identity?.Name ?? "admin");
        db.FreightKnowledgeRevisions.Add(new FreightKnowledgeRevision(record, User.Identity?.Name ?? "admin"));
        await db.SaveChangesAsync(ct);
        TempData["Success"] = "已停用，历史版本仍保留。";
        return RedirectToAction(nameof(Details), new { id });
    }

    public async Task<IActionResult> Download(Guid id, CancellationToken ct)
    {
        var record = await db.FreightKnowledgeRecords.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (record is null || record.Kind != "source" || record.StoredFileName.Length == 0) return NotFound();
        var stored = Path.GetFileName(record.StoredFileName);
        if (stored != record.StoredFileName) return NotFound();
        var path = Path.Combine(FileDirectory, stored);
        return System.IO.File.Exists(path)
            ? PhysicalFile(path, "application/octet-stream", record.OriginalFileName) : NotFound();
    }
}
