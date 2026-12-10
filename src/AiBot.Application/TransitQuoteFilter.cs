using System.Text.Json;
using System.Text.RegularExpressions;

namespace AiBot.Application;

public sealed class TransitFilterState
{
    public List<string> Include { get; set; } = [];
    public List<string> Exclude { get; set; } = [];
    public string IncludeMode { get; set; } = "any";
    public bool NeedsClarification { get; set; }

    public bool Active => Include.Count > 0 || Exclude.Count > 0;
}

public sealed record TransitFilterUpdate(IReadOnlyList<string> Include, IReadOnlyList<string> Exclude,
    string IncludeMode, bool Replace, bool Clear);

public static class TransitQuoteFilter
{
    private static readonly Regex Code = new(@"(?<![A-Za-z])[A-Z]{3}(?![A-Za-z])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex RestrictionHint = new(@"(?:中转|经停|转机|途经|via).{0,32}(?:只|必须|不要|不能|排除|避开|不经|仅|指定)|(?:只|必须|不要|不能|排除|避开|不经|仅).{0,32}(?:中转|经停|转机|途经|via)|(?:只要|不要|不走|避开|不经|必须经).{0,20}[A-Z]{3}",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ExclusionCue = new(@"不要|不经|不经过|不走|别经|别走|避开|绕开|排除|禁止|不能经|不能走|不接受",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ClearCue = new(@"取消|撤销|不限|不限制|不筛选|都行|均可|随意|无所谓|放开",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly IReadOnlyDictionary<string, string> AirportNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["多哈"] = "DOH", ["哈马德"] = "DOH", ["多哈哈马德"] = "DOH",
        ["桃园"] = "TPE", ["台北桃园"] = "TPE", ["台湾桃园"] = "TPE",
        ["香港"] = "HKG", ["香港机场"] = "HKG",
        ["迪拜"] = "DXB", ["迪拜国际"] = "DXB",
        ["仁川"] = "ICN", ["首尔仁川"] = "ICN",
    };

    public static bool MayContainRestriction(string message) => RestrictionHint.IsMatch(message)
        || Regex.IsMatch(message, "只经|必须经|不经|不要经|不要走|避开|绕开|排除")
            && (Code.Matches(message).Cast<Match>().Any(x => !QuoteRouteResolver.IsNonAirportToken(x.Value))
                || AirportNames.Keys.Any(name => message.Contains(name, StringComparison.OrdinalIgnoreCase)));

    public static TransitFilterUpdate? ParseModelUpdate(JsonElement root, string message)
    {
        if (!root.TryGetProperty("transit", out var transit) || transit.ValueKind != JsonValueKind.Object) return null;
        if (!transit.TryGetProperty("evidence", out var evidence) || evidence.ValueKind != JsonValueKind.String
            || evidence.GetString() is not { Length: > 0 and <= 160 } phrase
            || !message.Contains(phrase, StringComparison.OrdinalIgnoreCase)) return null;
        var clear = transit.TryGetProperty("clear", out var clearValue) && clearValue.ValueKind == JsonValueKind.True;
        if (clear) return ClearCue.IsMatch(phrase) ? new([], [], "any", true, true) : null;
        var include = ReadCodes(transit, "include", message, false);
        var exclude = ReadCodes(transit, "exclude", message, true);
        if (include is null || exclude is null || include.Count + exclude.Count == 0
            || include.Intersect(exclude, StringComparer.Ordinal).Any()) return null;
        var mode = transit.TryGetProperty("includeMode", out var modeValue) && modeValue.ValueKind == JsonValueKind.String
            ? modeValue.GetString() : "any";
        if (mode is not ("any" or "all")) return null;
        var replace = transit.TryGetProperty("replace", out var replaceValue)
            && replaceValue.ValueKind == JsonValueKind.True;
        return new(include, exclude, mode!, replace, false);
    }

    internal static List<string>? ReadCodes(JsonElement transit, string property, string message, bool excluded)
    {
        if (!transit.TryGetProperty(property, out var values)) return [];
        if (values.ValueKind != JsonValueKind.Array || values.GetArrayLength() > 12) return null;
        var codes = new List<string>();
        foreach (var value in values.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("code", out var codeValue)
                || codeValue.ValueKind != JsonValueKind.String || codeValue.GetString() is not { } code
                || !Code.IsMatch(code) || code.Length != 3
                || !value.TryGetProperty("evidence", out var evidence) || evidence.ValueKind != JsonValueKind.String
                || evidence.GetString() is not { Length: > 0 and <= 100 } phrase
                || !message.Contains(phrase, StringComparison.OrdinalIgnoreCase)
                || ExclusionCue.IsMatch(phrase) != excluded
                || !EvidenceNamesAirport(phrase, code.ToUpperInvariant())) return null;
            codes.Add(code.ToUpperInvariant());
        }
        return codes.Distinct(StringComparer.Ordinal).ToList();
    }

    private static bool EvidenceNamesAirport(string evidence, string code) =>
        Code.Matches(evidence).Any(x => x.Value.Equals(code, StringComparison.OrdinalIgnoreCase))
        || AirportNames.Any(x => x.Value == code && evidence.Contains(x.Key, StringComparison.OrdinalIgnoreCase))
        || QuoteRouteResolver.Normalize(evidence) == code;

    public static void Apply(TransitFilterState state, TransitFilterUpdate update)
    {
        if (update.Clear || update.Replace)
        {
            state.Include.Clear();
            state.Exclude.Clear();
            state.IncludeMode = "any";
        }
        if (!update.Clear)
        {
            foreach (var code in update.Include)
            {
                state.Exclude.Remove(code);
                if (!state.Include.Contains(code, StringComparer.Ordinal)) state.Include.Add(code);
            }
            foreach (var code in update.Exclude)
            {
                state.Include.Remove(code);
                if (!state.Exclude.Contains(code, StringComparer.Ordinal)) state.Exclude.Add(code);
            }
            if (update.Include.Count > 0) state.IncludeMode = update.IncludeMode;
        }
        state.NeedsClarification = false;
    }
}
