using System.Text.Json;
using System.Text.RegularExpressions;

namespace AiBot.Application;

public sealed record SavedQuoteSelection(
    IReadOnlyList<string> IncludeAirlines, IReadOnlyList<string> ExcludeAirlines,
    IReadOnlyList<string> IncludeOrigins, IReadOnlyList<string> IncludeDestinations,
    IReadOnlyList<string> IncludeRoutes, bool LowestOnly, bool BaseRateOnly, int? PlanLimit, string Ambiguity,
    IReadOnlyList<string> TransferCategories, IReadOnlyList<string> TransferCargos,
    IReadOnlyList<string> TransferKeywords)
{
    // Transfer* are the three dimensions of the independent tran_remarks filter
    // (category / cargo / keyword). They never affect cargo applicability — they
    // only select which displayed plans are kept, mirroring the MCP snapshot filter.
    public bool Active => IncludeAirlines.Count > 0 || ExcludeAirlines.Count > 0
        || IncludeOrigins.Count > 0 || IncludeDestinations.Count > 0 || IncludeRoutes.Count > 0
        || LowestOnly || BaseRateOnly || PlanLimit.HasValue
        || TransferCategories.Count > 0 || TransferCargos.Count > 0 || TransferKeywords.Count > 0;

    // Deterministic backstop: when the customer names a city as origin (e.g. 上海起运的价格),
    // expand it to all its airports and merge into includeOrigins so the local filter does not
    // depend on the extraction model guessing the city→airport mapping or asking a follow-up.
    public SavedQuoteSelection WithOriginsFromMessage(string message)
    {
        var listed = QuoteRouteResolver.ParseOrigins(message);
        if (listed is null) return this;
        var extra = listed.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim().ToUpperInvariant())
            .Where(x => Regex.IsMatch(x, "^[A-Za-z]{3}$"));
        var merged = IncludeOrigins.Concat(extra)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return this with { IncludeOrigins = merged };
    }

    public static SavedQuoteSelection FromOriginsInMessage(string message)
    {
        var empty = new SavedQuoteSelection([], [], [], [], [], false, false, null, "", [], [], []);
        return empty.WithOriginsFromMessage(message);
    }

    public IReadOnlyList<string> MissingAirlines(string snapshotJson)
    {
        if (IncludeAirlines.Count == 0) return [];
        using var snapshot = JsonDocument.Parse(snapshotJson);
        if (snapshot.RootElement.ValueKind != JsonValueKind.Array) return [];
        var returned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in snapshot.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("response", out var response)
                || response.ValueKind != JsonValueKind.Object
                || !response.TryGetProperty("quotes", out var quotes)
                || quotes.ValueKind != JsonValueKind.Array) continue;
            foreach (var quote in quotes.EnumerateArray())
                if (quote.ValueKind == JsonValueKind.Object
                    && quote.TryGetProperty("company_code", out var code)
                    && code.ValueKind == JsonValueKind.String && code.GetString() is { } name)
                    returned.Add(name.ToUpperInvariant());
        }
        return IncludeAirlines.Where(code => !returned.Contains(code)).ToArray();
    }

    public static SavedQuoteSelection Parse(string response, string message)
    {
        var value = response.Trim();
        if (value.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewline = value.IndexOf('\n');
            var close = value.LastIndexOf("```", StringComparison.Ordinal);
            if (firstNewline < 0 || close <= firstNewline) throw new JsonException("筛选条件格式无效。");
            value = value[(firstNewline + 1)..close].Trim();
        }
        using var json = JsonDocument.Parse(value);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException("筛选条件格式无效。");
        IReadOnlyList<string> ReadAirlines(string field)
        {
            if (!root.TryGetProperty(field, out var items) || items.ValueKind != JsonValueKind.Array
                || items.GetArrayLength() > 20) throw new JsonException("航司筛选格式无效。");
            var codes = new List<string>();
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty("code", out var code) || code.ValueKind != JsonValueKind.String
                    || code.GetString() is not { } name || !Regex.IsMatch(name, "^[A-Z0-9]{2}$")
                    || !item.TryGetProperty("evidence", out var evidence) || evidence.ValueKind != JsonValueKind.String
                    || evidence.GetString() is not { Length: > 0 and <= 80 } phrase
                    || !message.Contains(phrase, StringComparison.OrdinalIgnoreCase))
                    throw new JsonException("航司筛选缺少当前消息依据。");
                var codesInEvidence = Regex.Matches(phrase,
                    @"(?<![A-Za-z0-9])[A-Z][A-Z0-9](?![A-Za-z0-9])")
                    .Select(x => x.Value).Where(x => x is not ("KG" or "PI")).ToHashSet(StringComparer.Ordinal);
                if (codesInEvidence.Count > 0 && !codesInEvidence.Contains(name))
                    throw new JsonException("航司代码与当前消息依据不符。");
                if (!codes.Contains(name, StringComparer.Ordinal)) codes.Add(name);
            }
            return codes;
        }
        var include = ReadAirlines("includeAirlines");
        var exclude = ReadAirlines("excludeAirlines");
        if (include.Any(exclude.Contains)) throw new JsonException("航司筛选条件冲突。");
        IReadOnlyList<string> ReadRoutes(string field, string pattern)
        {
            if (!root.TryGetProperty(field, out var items)) return [];
            if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > 20)
                throw new JsonException("航线筛选格式无效。");
            var codes = new List<string>();
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty("code", out var code) || code.ValueKind != JsonValueKind.String
                    || code.GetString() is not { } name || !Regex.IsMatch(name, pattern)
                    || !item.TryGetProperty("evidence", out var evidence) || evidence.ValueKind != JsonValueKind.String
                    || evidence.GetString() is not { Length: > 0 and <= 80 } phrase
                    || !message.Contains(phrase, StringComparison.OrdinalIgnoreCase))
                    throw new JsonException("航线筛选缺少当前消息依据。");
                name = name.ToUpperInvariant();
                if (!codes.Contains(name, StringComparer.Ordinal)) codes.Add(name);
            }
            return codes;
        }
        var origins = ReadRoutes("includeOrigins", "^[A-Za-z]{3}$");
        var destinations = ReadRoutes("includeDestinations", "^[A-Za-z]{3}$");
        var routes = ReadRoutes("includeRoutes", "^[A-Za-z]{3}(?:-[A-Za-z]{3}){1,7}$");
        bool ReadFlag(string field, string evidenceField)
        {
            if (!root.TryGetProperty(field, out var flag) || flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new JsonException("价格筛选格式无效。");
            if (!flag.GetBoolean()) return false;
            if (!root.TryGetProperty(evidenceField, out var evidence) || evidence.ValueKind != JsonValueKind.String
                || evidence.GetString() is not { Length: > 0 and <= 80 } phrase
                || !message.Contains(phrase, StringComparison.OrdinalIgnoreCase))
                throw new JsonException("价格筛选缺少当前消息依据。");
            return true;
        }
        var lowest = ReadFlag("lowestOnly", "lowestEvidence");
        var baseRate = ReadFlag("baseRateOnly", "baseRateEvidence");
        int? ReadPlanLimit()
        {
            if (!root.TryGetProperty("plan_limit", out var limit)
                || limit.ValueKind is not (JsonValueKind.Number or JsonValueKind.Null)) return null;
            if (limit.ValueKind == JsonValueKind.Null) return null;
            if (!limit.TryGetInt32(out var count) || count is < 0 or > 100)
                throw new JsonException("方案数量超出 0–100 范围。");
            if (!root.TryGetProperty("planLimitEvidence", out var evidence) || evidence.ValueKind != JsonValueKind.String
                || evidence.GetString() is not { Length: > 0 and <= 80 } phrase
                || !message.Contains(phrase, StringComparison.OrdinalIgnoreCase))
                throw new JsonException("方案数量缺少当前消息依据。");
            return count;
        }
        var planLimit = ReadPlanLimit();
        IReadOnlyList<string> ReadTransferStrings(string field, string[]? allowed, bool requireMessageEvidence)
        {
            if (!root.TryGetProperty(field, out var items)) return [];
            if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > 20)
                throw new JsonException("中转备注筛选格式无效。");
            var values = new List<string>();
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String
                    || item.GetString() is not { Length: > 0 and <= 40 } text
                    || (allowed is not null && !allowed.Contains(text))
                    || (requireMessageEvidence && !message.Contains(text, StringComparison.OrdinalIgnoreCase)))
                    throw new JsonException("中转备注筛选缺少当前消息依据。");
                if (!values.Contains(text, StringComparer.Ordinal)) values.Add(text);
            }
            return values;
        }
        string[] categories = ["ROUTE", "CARGO", "FEE", "SURCHARGE", "RESTRICTION", "NOTICE"];
        string[] cargos = ["锂电", "带电", "电池", "危险品", "电子烟", "普货", "温控", "冷藏", "液体", "粉末", "磁性"];
        // Categories are system enum labels (英文标签), never present in a Chinese message.
        // Cargos and keywords must be backed by the current message原文.
        var transferCategories = ReadTransferStrings("transferCategories", categories, false);
        var transferCargos = ReadTransferStrings("transferCargos", cargos, true);
        var transferKeywords = ReadTransferStrings("transferKeywords", null, true);
        var ambiguity = root.TryGetProperty("ambiguity", out var unclear) && unclear.ValueKind == JsonValueKind.String
            ? unclear.GetString() ?? "" : "";
        if (ambiguity.Length > 120) throw new JsonException("筛选歧义格式无效。");
        return new(include, exclude, origins, destinations, routes, lowest, baseRate, planLimit, ambiguity,
            transferCategories, transferCargos, transferKeywords);
    }
}
