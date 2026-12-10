using System.Text.Json;
using System.Text.RegularExpressions;

namespace AiBot.Application;

// This decision is advisory. Business operations are routed before it is consulted.
public sealed record InformationContextDecision(int? ResultIndex, bool NeedsWeb, bool FiltersExistingResult = false,
    string FilterKind = "none")
{
    public static bool MatchesExplicitCodes(string message, string result)
    {
        var codes = Regex.Matches(message, @"(?<![A-Za-z])[A-Z]{2,3}(?![A-Za-z])")
            .Select(x => x.Value).Where(x => x is not ("API" or "MCP" or "CNY" or "KGS" or "CBM"))
            .Distinct(StringComparer.Ordinal).ToArray();
        return codes.Length < 2 || codes.All(code => Regex.IsMatch(result,
            @"(?<![A-Za-z])" + Regex.Escape(code) + @"(?![A-Za-z])", RegexOptions.CultureInvariant));
    }

    public static InformationContextDecision Parse(string response, string message, int resultCount)
    {
        var value = response.Trim();
        if (value.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewline = value.IndexOf('\n');
            var close = value.LastIndexOf("```", StringComparison.Ordinal);
            if (firstNewline < 0 || close <= firstNewline) throw new JsonException("上下文判断格式无效。");
            value = value[(firstNewline + 1)..close].Trim();
        }
        using var json = JsonDocument.Parse(value);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("needsWeb", out var web) || web.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            || !root.TryGetProperty("resultIndex", out var index)
            || index.ValueKind is not (JsonValueKind.Null or JsonValueKind.Number))
            throw new JsonException("上下文判断格式无效。");
        var filtersResult = root.TryGetProperty("filtersExistingResult", out var filters)
            && filters.ValueKind == JsonValueKind.True;
        var filterKind = root.TryGetProperty("filterKind", out var kind) && kind.ValueKind == JsonValueKind.String
            ? kind.GetString() : filtersResult ? "transit" : "none";
        if (filterKind is not ("none" or "transit" or "selection"))
            throw new JsonException("结果筛选类型无效。");
        if (index.ValueKind == JsonValueKind.Null) return new(null, web.GetBoolean(), filtersResult, filterKind!);
        if (!index.TryGetInt32(out var selected) || selected < 0 || selected >= resultCount
            || !root.TryGetProperty("evidence", out var evidence) || evidence.ValueKind != JsonValueKind.String
            || evidence.GetString() is not { Length: > 0 and <= 80 } phrase
            || !message.Contains(phrase, StringComparison.OrdinalIgnoreCase))
            throw new JsonException("结果关联缺少有效证据。");
        return new(selected, web.GetBoolean(), filtersResult, filterKind!);
    }
}
