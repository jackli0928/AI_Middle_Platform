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
    [StringLength(2)] public string AirlineCode { get; set; } = "";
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
        var airlineFilter = airline?.Trim().ToUpperInvariant();
        var aircraftFilter = aircraft?.Trim().ToUpperInvariant();
        var flightFilter = flight?.Trim().ToUpperInvariant();
        var originFilter = origin?.Trim().ToUpperInvariant();
        var destinationFilter = destination?.Trim().ToUpperInvariant();
        var hasRouteFilter = !string.IsNullOrEmpty(flightFilter) || !string.IsNullOrEmpty(originFilter)
            || !string.IsNullOrEmpty(destinationFilter);
        // Source rows stay intact. Generic plates join the same aircraft type or a broader
        // family within the same category; neither match makes them airline-approved limits.
        var source = await db.AirlineSizeRules.AsNoTracking().ToListAsync(ct);
        var groups = AirlineAircraftSizeRuleSet.Build(source)
            .Where(x => string.IsNullOrEmpty(airlineFilter) || x.AirlineCode == airlineFilter)
            .Where(x => string.IsNullOrEmpty(category) || x.AircraftCategory == category)
            .Where(x => string.IsNullOrEmpty(aircraftFilter) ||
                x.AircraftType.Contains(aircraftFilter, StringComparison.OrdinalIgnoreCase))
            .Select(x => {
                bool RouteMatches(AirlineSizeRule rule) =>
                    (string.IsNullOrEmpty(flightFilter) || rule.FlightNumber.Contains(flightFilter, StringComparison.Ordinal))
                    && (string.IsNullOrEmpty(originFilter) || rule.Origin == originFilter)
                    && (string.IsNullOrEmpty(destinationFilter) || rule.Destination == destinationFilter);
                var routeRules = x.AirlineRules.Where(RouteMatches).ToList();
                var direct = routeRules.Where(rule => string.IsNullOrEmpty(limitType) || rule.LimitType == limitType).ToList();
                var plates = (string.IsNullOrEmpty(limitType) || limitType == "uld")
                    && (!hasRouteFilter || routeRules.Count > 0) ? x.GenericUldReferences : [];
                return x.Select(direct, plates);
            })
            .Where(x => x.AirlineRules.Count > 0 || x.GenericUldReferences.Count > 0)
            .ToList();
        ViewBag.Airline = airline; ViewBag.Category = category; ViewBag.Aircraft = aircraft; ViewBag.Flight = flight;
        ViewBag.Origin = origin; ViewBag.Destination = destination; ViewBag.LimitType = limitType;
        return View(groups);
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
