using System.Text.Json;
using System.Text.RegularExpressions;

namespace AiBot.Application;

public sealed record QuoteRouteAlternative(string Kind, List<string> Include, List<string> Exclude,
    string IncludeMode);

public sealed class QuoteRouteOptionsState
{
    public List<QuoteRouteAlternative> Alternatives { get; set; } = [];
    public bool NeedsClarification { get; set; }
    public bool Active => Alternatives.Count > 0;
}

public static class QuoteRouteOptions
{
    private static readonly Regex AlternativeCue = new(@"或|或者|任选|任一|二选一|均可|都可以|[/／]|\b(?:or|either)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex DirectCue = new(@"直飞|直达|不经停|\b(?:nonstop|non-stop|direct flight)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex TransitCue = new(@"中转|转飞|转机|经停|途经|\bvia\b|(?:经|走|从)\s*(?:[A-Z]{3}|[\u4e00-\u9fff]{2,8})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex NamedTransitPoint = new(@"(?:经|走|从|途经|via)\s*(?:[A-Z]{3}|[\u4e00-\u9fff]{2,8})|(?:[A-Z]{3}|[\u4e00-\u9fff]{2,8})\s*(?:中转|转飞|转机|经停)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool HasChoiceRelation(string phrase, IReadOnlyList<string> sources)
    {
        var spans = sources.Select(source => (Start: phrase.IndexOf(source, StringComparison.OrdinalIgnoreCase),
            Length: source.Length)).OrderBy(x => x.Start).ToArray();
        if (spans.Any(x => x.Start < 0)) return false;
        if (spans.Zip(spans.Skip(1)).Any(pair => pair.First.Start + pair.First.Length > pair.Second.Start))
            return false;
        for (var index = 0; index < spans.Length - 1; index++)
        {
            var between = phrase[(spans[index].Start + spans[index].Length)..spans[index + 1].Start];
            if (AlternativeCue.IsMatch(between)) continue;
            if (index == spans.Length - 2 && Regex.IsMatch(phrase[(spans[index + 1].Start + spans[index + 1].Length)..],
                @"都可以|均可|任选|任一", RegexOptions.CultureInvariant)) continue;
            return false;
        }
        return true;
    }

    public static bool MayContainRestrictedAlternatives(string message) => AlternativeCue.IsMatch(message)
        && TransitCue.IsMatch(message) && NamedTransitPoint.IsMatch(message)
        && (DirectCue.IsMatch(message) || NamedTransitPoint.Matches(message).Count > 1);

    // High-confidence single-value direct request: the message clearly asks for direct
    // service without a negation ("不要直飞") or a choice relation ("直飞或转飞均可").
    // Used as a deterministic fallback when the extraction model omits server_type.
    public static bool IsUnambiguousDirect(string message)
    {
        if (!DirectCue.IsMatch(message)) return false;
        if (Regex.IsMatch(message, @"(?:不要|不要求|不走|排除|不选|非)\s*直飞|直飞\s*(?:转飞|中转)\s*均可|(?:转飞|中转)\s*直飞\s*均可",
            RegexOptions.IgnoreCase)) return false;
        if (AlternativeCue.IsMatch(message) && TransitCue.IsMatch(message)) return false;
        return true;
    }

    public static IReadOnlyList<QuoteRouteAlternative>? ParseModelUpdate(JsonElement root, string message)
    {
        if (!root.TryGetProperty("routeOptions", out var value) || value.ValueKind != JsonValueKind.Object)
            return null;
        if (!value.TryGetProperty("evidence", out var evidence) || evidence.ValueKind != JsonValueKind.String
            || evidence.GetString() is not { Length: > 0 and <= 180 } phrase
            || !message.Contains(phrase, StringComparison.OrdinalIgnoreCase)
            || !value.TryGetProperty("alternatives", out var alternatives)
            || alternatives.ValueKind != JsonValueKind.Array || alternatives.GetArrayLength() is < 2 or > 8)
            return null;
        var parsed = new List<QuoteRouteAlternative>();
        var sources = new List<string>();
        foreach (var alternative in alternatives.EnumerateArray())
        {
            if (alternative.ValueKind != JsonValueKind.Object
                || !alternative.TryGetProperty("kind", out var kindValue)
                || kindValue.ValueKind != JsonValueKind.String
                || kindValue.GetString() is not ("direct" or "transit")
                || !alternative.TryGetProperty("evidence", out var alternativeEvidence)
                || alternativeEvidence.ValueKind != JsonValueKind.String
                || alternativeEvidence.GetString() is not { Length: > 0 and <= 100 } source
                || !message.Contains(source, StringComparison.OrdinalIgnoreCase)) return null;
            var kind = kindValue.GetString()!;
            sources.Add(source);
            if (kind == "direct")
            {
                if (!DirectCue.IsMatch(source) || Regex.IsMatch(source, @"不要直飞|不走直飞|排除直飞")) return null;
                parsed.Add(new("direct", [], [], "any"));
                continue;
            }
            if (!TransitCue.IsMatch(source)) return null;
            var include = TransitQuoteFilter.ReadCodes(alternative, "include", message, false);
            var exclude = TransitQuoteFilter.ReadCodes(alternative, "exclude", message, true);
            if (include is null || exclude is null || include.Count + exclude.Count == 0
                || include.Intersect(exclude, StringComparer.Ordinal).Any()) return null;
            var mode = alternative.TryGetProperty("includeMode", out var modeValue)
                && modeValue.ValueKind == JsonValueKind.String ? modeValue.GetString() : "any";
            if (mode is not ("any" or "all")) return null;
            parsed.Add(new("transit", include, exclude, mode!));
        }
        if (parsed.Count(x => x.Kind == "direct") > 1 || !HasChoiceRelation(phrase, sources)) return null;
        return parsed;
    }
}
