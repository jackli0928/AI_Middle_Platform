using System.Text.RegularExpressions;

namespace AiBot.Application;

public sealed record QuoteDestinationRoute(string? Origin, string Destination);

public static class QuoteDestinationRoutes
{
    private const string Code = @"[A-Za-z]{3}";
    private const string Separator = @"(?:\s*[/／,，、]\s*|\s*(?:或|和|及)\s*)";
    private const string CodeList = Code + "(?:" + Separator + Code + ")+";
    private static readonly Regex Paired = new(
        @"(?<![A-Za-z])(?<origin>" + Code + @")\s*(?:-|–|—|→|->)\s*(?<destination>" + Code + @")" +
        @"(?:\s*(?:[,，、;；/／]|和|或)\s*(?<origin>" + Code + @")\s*(?:-|–|—|→|->)\s*(?<destination>" + Code + @"))+" +
        @"(?![A-Za-z])", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex RouteLists = new(
        @"(?<![A-Za-z])(?<origins>" + Code + "(?:" + Separator + Code + @")*)\s*(?:-|–|—|→|->|\bto\b)\s*" +
        @"(?<destinations>" + CodeList + @")(?![A-Za-z]|\s*[/／,，、]\s*" + Code + @"\s*(?:-|–|—|→|->)|\s*(?:-|–|—|→|->)\s*" + Code + @")",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex NamedLists = new(
        @"(?:目的地|到|至|飞往|发往|\bto\b)\s*[：:]?\s*(?<destinations>" + CodeList + @")(?![A-Za-z])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex LeadingList = new(
        @"^\s*(?<destinations>" + CodeList + @")\s*[,，;；\s]+(?=\d+\s*(?:CTNS?|PCS?|PKGS?|PLTS?|件|箱|托))",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex OriginList = new(
        @"(?:起运地|始发地|从|由)\s*[：:]?\s*(?<origins>" + CodeList + @")\s*(?:出发|起飞|发往|到|至|飞往|均可|都可|都行)?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex MultiDestinationCue = new(
        @"(?:目的地|到|至|飞往|发往|\bto\b)\s*[：:]?\s*" + CodeList
            + @"|(?<![A-Za-z])" + Code + @"\s*(?:-|–|—|→|->)\s*" + CodeList,
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool LooksLikeMultipleDestinations(string message) => MultiDestinationCue.IsMatch(message);

    public static IReadOnlyList<QuoteDestinationRoute> Parse(string message)
    {
        var pairs = Paired.Match(message);
        if (pairs.Success)
        {
            var routes = pairs.Groups["origin"].Captures.Cast<Capture>()
                .Zip(pairs.Groups["destination"].Captures.Cast<Capture>(),
                    (origin, destination) => new QuoteDestinationRoute(origin.Value.ToUpperInvariant(), destination.Value.ToUpperInvariant()))
                .Distinct().ToArray();
            return Valid(routes) ? routes : [];
        }
        var lists = RouteLists.Match(message);
        if (lists.Success)
        {
            var origins = Codes(lists.Groups["origins"].Value);
            var destinations = Codes(lists.Groups["destinations"].Value);
            var routes = destinations.Select(destination => new QuoteDestinationRoute(string.Join(',', origins), destination)).ToArray();
            if (destinations.Length > 1 && Valid(routes) && origins.Length is > 0 and <= 5) return routes;
        }
        var named = NamedLists.Match(message);
        var leading = named.Success ? named : LeadingList.Match(message);
        if (!leading.Success) return [];
        var targets = Codes(leading.Groups["destinations"].Value);
        var originMatch = OriginList.Match(message);
        var originCodes = originMatch.Success ? Codes(originMatch.Groups["origins"].Value) : [];
        var origin = originCodes.Length > 0 ? string.Join(',', originCodes) : QuoteRouteResolver.Parse(message).Origin;
        var result = targets.Select(destination => new QuoteDestinationRoute(origin, destination)).ToArray();
        return targets.Length > 1 && originCodes.Length <= 5 && Valid(result) ? result : [];
    }

    private static string[] Codes(string text) => Regex.Matches(text, Code, RegexOptions.IgnoreCase)
        .Select(match => match.Value.ToUpperInvariant()).Distinct(StringComparer.Ordinal).ToArray();

    private static bool Valid(IReadOnlyList<QuoteDestinationRoute> routes) => routes.Count is > 1 and <= 10
        && routes.All(route => !QuoteRouteResolver.IsNonAirportToken(route.Destination)
            && (route.Origin is null || route.Origin.Split(',').All(origin =>
                !QuoteRouteResolver.IsNonAirportToken(origin) && origin != route.Destination)));
}
