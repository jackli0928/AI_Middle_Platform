using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AiBot.Web.Models;

public sealed record QuotePriceRow(string Carrier, string Route, string Grade, string Density,
    string Price, double SortPrice, string Remarks, string EffectiveAt, bool OnRequest, string TransferRemarks);

public sealed record QuotePriceGroup(string Station, IReadOnlyList<QuotePriceRow> Rows);

// Rebuilds the quote data saved with a successful reply for the message-detail view.
// Sorting mirrors the MCP quote tool: numeric unit price plus per-kg transfer fees
// when the unit is "/KG" and a transfer fee is present; on-request rates rank last.
public static class QuotePriceDisplay
{
    private static readonly JsonDocumentOptions Options = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    public static IReadOnlyList<QuotePriceGroup> FromDataJson(IEnumerable<string> dataJsons)
    {
        var rows = new List<(string Station, QuotePriceRow Row)>();
        foreach (var json in dataJsons)
        {
            if (string.IsNullOrWhiteSpace(json)) continue;
            try
            {
                using var data = JsonDocument.Parse(json, Options);
                if (data.RootElement.ValueKind != JsonValueKind.Array) continue;
                foreach (var item in data.RootElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object
                        || !item.TryGetProperty("response", out var response)
                        || response.ValueKind != JsonValueKind.Object
                        || !response.TryGetProperty("quotes", out var quotes)
                        || quotes.ValueKind != JsonValueKind.Array) continue;

                    double weight = 0, volume = 0;
                    if (item.TryGetProperty("request", out var request) && request.ValueKind == JsonValueKind.Object)
                    {
                        weight = Number(request, "gross_weight");
                        volume = Number(request, "volume");
                    }
                    var chargeable = Math.Max(weight, volume * 167);
                    foreach (var quote in quotes.EnumerateArray())
                    {
                        if (quote.ValueKind != JsonValueKind.Object) continue;
                        var row = Parse(quote, chargeable);
                        if (row is not null) rows.Add((Station(Text(quote, "line")), row));
                    }
                }
            }
            catch (JsonException) { /* damaged historical payload: skip this record */ }
        }

        return rows.GroupBy(x => x.Station, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new QuotePriceGroup(g.Key, g.Select(x => x.Row)
                .OrderBy(r => r.SortPrice)
                .ThenBy(r => r.Carrier, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.Route, StringComparer.OrdinalIgnoreCase)
                .ToArray()))
            .ToArray();
    }

    private static QuotePriceRow? Parse(JsonElement quote, double chargeableWeight)
    {
        var priceRaw = Text(quote, "price");
        if (priceRaw.Length == 0) return null;
        var carrier = Text(quote, "company_code");
        var route = Text(quote, "line");
        var unit = Text(quote, "price_unit");
        var onRequest = priceRaw == "单询";
        var sortPrice = onRequest ? double.MaxValue : Number(quote, "price");
        var transferText = Text(quote, "transfer_fee");
        var transfer = Number(quote, "transfer_fee");
        var minimum = Number(quote, "min_fee");
        var price = unit.Length > 0 ? $"{priceRaw}{unit}" : priceRaw;

        if (!onRequest && transfer > 0 && double.IsFinite(transfer)
            && unit.EndsWith("/KG", StringComparison.OrdinalIgnoreCase))
        {
            var transferTotal = chargeableWeight * transfer;
            sortPrice += minimum > 0 && chargeableWeight > 0
                ? Math.Max(transferTotal, minimum) / chargeableWeight
                : transfer;
            if (minimum > 0 && transferTotal > minimum)
            {
                var decimals = Math.Max(FractionLength(priceRaw), FractionLength(transferText));
                var summed = (Number(quote, "price") + transfer)
                    .ToString($"F{Math.Min(decimals, 100)}", CultureInfo.InvariantCulture);
                price = $"{summed}{unit}";
            }
            else
            {
                price += $"+{transferText}";
                if (minimum > 0) price += $"(MIN {Text(quote, "min_fee")})";
            }
        }
        if (!onRequest && !double.IsFinite(sortPrice)) sortPrice = double.MaxValue;

        var cabin = Text(quote, "cw_type");
        var aircraft = Text(quote, "jx_type");
        var qualifiers = string.Join(' ', new[] { cabin, aircraft }.Where(x => x.Length > 0));
        if (qualifiers.Length > 0) price += $"   {qualifiers}";

        return new QuotePriceRow(carrier, route, Text(quote, "weight_grade"), Text(quote, "density"),
            price, sortPrice, Text(quote, "fees_remarks"), Text(quote, "effect_time"), onRequest,
            CleanTransferRemarks(Text(quote, "tran_remarks")));
    }

    private static string Station(string line)
    {
        var code = line.Split(['-', '–', '—', '→'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.Trim().ToUpperInvariant() ?? "";
        return code.Length == 3 && code.All(char.IsAsciiLetter) ? code : "—";
    }

    // tran_remarks carries a trailing literal "null" from upstream; strip it so
    // the detail view matches the MCP reply. Independent of fees_remarks parsing.
    private static string CleanTransferRemarks(string raw) =>
        Regex.IsMatch(raw, @"(?:null|undefined)\s*$", RegexOptions.IgnoreCase)
            ? Regex.Replace(raw, @"(?:null|undefined)\s*$", "", RegexOptions.IgnoreCase).Trim()
            : raw;

    private static string Text(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)) return "";
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number => value.GetRawText(),
            _ => ""
        };
    }

    private static double Number(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)) return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
        return double.TryParse(Text(element, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed : 0;
    }

    private static int FractionLength(string text)
    {
        var dot = text.IndexOf('.');
        return dot < 0 ? 0 : text.Length - dot - 1;
    }
}
