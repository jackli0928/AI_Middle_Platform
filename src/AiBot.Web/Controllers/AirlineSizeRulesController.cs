using System.ComponentModel.DataAnnotations;
using AiBot.Domain;
using AiBot.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AiBot.Web.Controllers;

public sealed class AirlineSizeRuleInput
{
    public Guid? Id { get; set; }
    [Required, StringLength(2, MinimumLength = 2)] public string AirlineCode { get; set; } = "";
    [StringLength(40)] public string AircraftType { get; set; } = "";
    [Required] public string AircraftCategory { get; set; } = "unspecified";
    [StringLength(3)] public string Origin { get; set; } = "";
    [StringLength(3)] public string Destination { get; set; } = "";
    [StringLength(20)] public string FlightNumber { get; set; } = "";
    [StringLength(80)] public string Compartment { get; set; } = "";
    [Required] public string LimitType { get; set; } = "door";
    [Range(0.001, 100000)] public double? MaxLengthCm { get; set; }
    [Range(0.001, 100000)] public double? MaxWidthCm { get; set; }
    [Range(0.001, 100000)] public double? MaxHeightCm { get; set; }
    [Range(0.001, 100000)] public double? MaxPieceKg { get; set; }
    public bool RotationAllowed { get; set; }
    [StringLength(1024)] public string SourceUrl { get; set; } = "";
    [StringLength(2000)] public string SourceNote { get; set; } = "";
    [DataType(DataType.Date)] public DateOnly? ValidFrom { get; set; }
    [DataType(DataType.Date)] public DateOnly? ValidTo { get; set; }
    public bool Verified { get; set; }
    public bool Enabled { get; set; } = true;

    public static AirlineSizeRuleInput From(AirlineSizeRule rule) => new() {
        Id = rule.Id, AirlineCode = rule.AirlineCode, AircraftType = rule.AircraftType,
        AircraftCategory = rule.AircraftCategory,
        Origin = rule.Origin, Destination = rule.Destination, FlightNumber = rule.FlightNumber,
        Compartment = rule.Compartment, LimitType = rule.LimitType, MaxLengthCm = rule.MaxLengthCm,
        MaxWidthCm = rule.MaxWidthCm, MaxHeightCm = rule.MaxHeightCm, MaxPieceKg = rule.MaxPieceKg,
        RotationAllowed = rule.RotationAllowed, SourceUrl = rule.SourceUrl, SourceNote = rule.SourceNote,
        ValidFrom = rule.ValidFrom, ValidTo = rule.ValidTo, Verified = rule.Verified, Enabled = rule.Enabled
    };
}

[Authorize]
public sealed class AirlineSizeRulesController(BotDbContext db) : Controller
{
    public async Task<IActionResult> Index(string? airline, string? category, string? aircraft, string? flight,
        string? origin, string? destination, string? limitType, CancellationToken ct)
    {
        var query = db.AirlineSizeRules.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(airline)) query = query.Where(x => x.AirlineCode == airline.Trim().ToUpper());
        if (!string.IsNullOrWhiteSpace(category)) query = query.Where(x => x.AircraftCategory == category);
        if (!string.IsNullOrWhiteSpace(aircraft)) query = query.Where(x => x.AircraftType.Contains(aircraft.Trim().ToUpper()));
        if (!string.IsNullOrWhiteSpace(flight)) query = query.Where(x => x.FlightNumber.Contains(flight.Trim().ToUpper()));
        if (!string.IsNullOrWhiteSpace(origin)) query = query.Where(x => x.Origin == origin.Trim().ToUpper());
        if (!string.IsNullOrWhiteSpace(destination)) query = query.Where(x => x.Destination == destination.Trim().ToUpper());
        if (!string.IsNullOrWhiteSpace(limitType)) query = query.Where(x => x.LimitType == limitType);
        ViewBag.Airline = airline; ViewBag.Category = category; ViewBag.Aircraft = aircraft; ViewBag.Flight = flight;
        ViewBag.Origin = origin; ViewBag.Destination = destination; ViewBag.LimitType = limitType;
        return View(await query.OrderBy(x => x.AirlineCode).ThenBy(x => x.AircraftType)
            .ThenBy(x => x.FlightNumber).ThenByDescending(x => x.UpdatedAt).Take(500).ToListAsync(ct));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid? id, CancellationToken ct)
    {
        if (id is null) return View(new AirlineSizeRuleInput());
        var rule = await db.AirlineSizeRules.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        return rule is null ? NotFound() : View(AirlineSizeRuleInput.From(rule));
    }

    [HttpPost]
    public async Task<IActionResult> Edit(AirlineSizeRuleInput input, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View(input);
        var rule = input.Id is { } id
            ? await db.AirlineSizeRules.SingleOrDefaultAsync(x => x.Id == id, ct) : new AirlineSizeRule();
        if (rule is null) return NotFound();
        try { rule.Update(input.AirlineCode, input.AircraftType ?? "", input.Origin ?? "",
            input.Destination ?? "", input.FlightNumber ?? "", input.Compartment ?? "", input.LimitType,
            input.MaxLengthCm, input.MaxWidthCm, input.MaxHeightCm, input.MaxPieceKg,
            input.RotationAllowed, input.SourceUrl ?? "", input.SourceNote ?? "",
            input.ValidFrom, input.ValidTo, input.Verified, input.Enabled, input.AircraftCategory); }
        catch (ArgumentException ex) { ModelState.AddModelError("", ex.Message); return View(input); }
        if (input.Id is null) db.AirlineSizeRules.Add(rule);
        await db.SaveChangesAsync(ct);
        TempData["Success"] = "航司尺寸规则已保存。";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var rule = await db.AirlineSizeRules.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (rule is null) return NotFound();
        db.AirlineSizeRules.Remove(rule);
        await db.SaveChangesAsync(ct);
        TempData["Success"] = "航司尺寸规则已删除。";
        return RedirectToAction(nameof(Index));
    }
}
