using System.Text.RegularExpressions;

namespace AiBot.Application;

public sealed record QuoteRoute(string? Origin, string? Destination, bool OriginNeedsConfirmation = false);

public static class QuoteRouteResolver
{
    private static readonly Regex StandaloneAirport = new(@"(?<![A-Za-z])(?<code>[A-Z]{3})(?![A-Za-z])", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    internal static readonly Regex CargoWeight = new(@"(?<![\d.])\d+(?:\.\d+)?\s*(?:KGS?|公斤|千克)(?![A-Za-z])", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    internal static readonly Regex CargoVolume = new(@"(?<![\d.])\d+(?:\.\d+)?\s*(?:CBM|M3|M³|立方米|立方|方)(?![A-Za-z])", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    internal static readonly Regex CargoPiece = new(@"(?<![\d.])\d+\s*" + QuoteInquiryParser.PieceUnitPattern + @"(?![A-Za-z])", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    internal static readonly Regex InquiryWords = new(@"价格|仓位|舱位|运价|运费|报价|查价|看看|看下|查下|查一下|报下|报一下|询价", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    internal static readonly Regex KnownPieceUnit = new(@"^" + QuoteInquiryParser.PieceUnitPattern + "$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly HashSet<string> NonAirportTokens = new(["CBM", "KGS", "DHL", "UPS", "EMS", "TNT", "AIR", "ETA", "ETD", "POD", "DDP", "DAP", "FOB", "CIF"], StringComparer.OrdinalIgnoreCase);
    public static bool IsNonAirportToken(string code) => NonAirportTokens.Contains(code);
    private static readonly Dictionary<string, string> AirportAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["深圳"] = "SZX", ["深圳宝安"] = "SZX",
        ["广州"] = "CAN", ["广州白云"] = "CAN",
        ["上海浦东"] = "PVG", ["上海虹桥"] = "SHA",
        ["新加坡"] = "SIN",
        ["法兰克福"] = "FRA", ["洛杉矶"] = "LAX"
    };
    private static readonly Dictionary<string, string> OriginCityAirports = new(StringComparer.OrdinalIgnoreCase)
    {
        ["上海"] = "PVG,SHA"
    };

    private static readonly Regex RoutePattern = new(
        @"(?:^|[，,；;\s]|从)(?<origin>[\u4e00-\u9fff]{2,8}|[A-Za-z]{3})\s*(?:发往|发到|发去|发|飞往|飞到|飞|至|到|→|->)\s*(?<destination>[\u4e00-\u9fff]{2,12}|[A-Za-z]{3})(?![A-Za-z\u4e00-\u9fff])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex AirportPairPattern = new(
        @"(?<![A-Za-z\-–—→])(?<origin>[A-Za-z]{3})\s*(?:-|–|—|→|->)\s*(?<destination>[A-Za-z]{3})(?![A-Za-z]|\s*(?:-|–|—|→|->)\s*[A-Za-z]{3})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex AlternativeOriginPair = new(
        @"(?<![A-Za-z])(?<first>深圳宝安|广州白云|深圳|广州|SZX|CAN)(?<separator>\s*(?:[/／,，、]|或者|或|和|与|及)?\s*)(?<second>深圳宝安|广州白云|深圳|广州|SZX|CAN)(?![A-Za-z])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // Explicit origin-delivery wording makes the city list an origin even with no "价格/看看" wording.
    private static readonly Regex OriginDeliveryPrefix = new(
        @"(?:可|可以|可从|可以从|起运地|出发地|始发地|从|由|货交|交货|交到|送到|货送到)\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex OriginDepartureSuffix = new(
        @"^\s*(?:都|均|任一|也)?\s*(?:可|可以|能)?\s*(?:出|发|起运|起飞|都行|均可|飞往|飞到|飞出|机场飞|到|至)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex NegatedOriginPrefix = new(
        @"(?:不|非|不能|无法)\s*(?:可|可以|从|由)\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    // Explicit delivery/origin wording followed by a city, e.g. "货交广深" / "交货北京重庆".
    // Actual city-to-airport mapping is left to ScanOriginCodes; this only detects the context.
    private static readonly Regex DeliveryOriginContext = new(
        @"(?:货交|交货|交到|送到|货送到|起运地|出发地|始发地|从|由)\s*[\u4e00-\u9fff]{2,4}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Cities explicitly listed as origins in an inquiry, in any word order.
    // Values may contain multiple airports; "等地" itself adds nothing.
    private static readonly Dictionary<string, string> ListedOriginAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["广深"] = "SZX,CAN", ["深圳"] = "SZX", ["广州"] = "CAN",
        ["北京"] = "PEK,PKX", ["重庆"] = "CKG", ["上海"] = "PVG,SHA",
        ["成都"] = "CTU", ["杭州"] = "HGH", ["南京"] = "NKG", ["西安"] = "XIY",
        ["武汉"] = "WUH", ["厦门"] = "XMN", ["青岛"] = "TAO", ["郑州"] = "CGO",
        ["长沙"] = "CSX", ["昆明"] = "KMG", ["天津"] = "TSN", ["宁波"] = "NGB",
        ["福州"] = "FOC", ["大连"] = "DLC", ["沈阳"] = "SHE", ["哈尔滨"] = "HRB",
        ["济南"] = "TNA", ["合肥"] = "HFE", ["南昌"] = "KHN", ["贵阳"] = "KWE",
        ["南宁"] = "NNG", ["海口"] = "HAK", ["乌鲁木齐"] = "URC", ["太原"] = "TYN",
        ["兰州"] = "LHW", ["石家庄"] = "SJW", ["长春"] = "CGQ", ["无锡"] = "WUX",
    };
    // A city preceded by any of these tokens plays another role (destination / cargo location / negation),
    // regardless of whether it appears before or after the airport code.
    private static readonly Regex NonOriginCityPrefix = new(
        @"(?:到|至|飞往|飞到|发往|发到|前往|去|抵达|货在|货物在|货位于|目的(?:地|港)|不|非|无|别|除了)\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    // "周日可以到上海" is a cargo-ready arrival: the city is an origin the customer can deliver to.
    // Keep it distinct from "到上海的价格"/"周日可以到上海的价格" (destination inquiry), which stays excluded.
    private static readonly Regex ArrivalAsOriginPrefix = new(
        @"(?:可以|能够|能|可|货可|货能|货物可|货物能)\s*(?:到|到达|送到|送抵|抵达|运到)\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex PriceInquiryAfterCity = new(
        @"^\s*(?:的)?\s*(?:价格|报价|运价|运费)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Single scanner shared by both entry points: collect airport codes for every city that plays the
    // origin role (not preceded by destination / cargo-location / negation wording).
    private static string? ScanOriginCodes(string content)
    {
        var codes = new List<string>();
        foreach (var (city, airports) in ListedOriginAliases)
        {
            foreach (Match hit in Regex.Matches(content, Regex.Escape(city)))
            {
                var before = content[..hit.Index];
                if (NonOriginCityPrefix.IsMatch(before) && !ArrivalAsOriginPrefix.IsMatch(before)) continue;
                if (ArrivalAsOriginPrefix.IsMatch(before)
                    && PriceInquiryAfterCity.IsMatch(content[(hit.Index + hit.Length)..])) continue;
                codes.AddRange(airports.Split(','));
                break;
            }
        }
        var distinct = codes.Distinct(StringComparer.Ordinal).ToArray();
        return distinct.Length > 0 ? string.Join(',', distinct) : null;
    }

    public static string? ParseAlternativeOrigins(string content)
    {
        // Narrow path: a "深圳/广州" pair joined by explicit delivery/departure wording.
        foreach (Match pair in AlternativeOriginPair.Matches(content))
        {
            var first = Normalize(pair.Groups["first"].Value);
            var second = Normalize(pair.Groups["second"].Value);
            if (first is null || second is null || first == second
                || first is not ("SZX" or "CAN") || second is not ("SZX" or "CAN")) continue;
            var before = content[..pair.Index];
            var after = content[(pair.Index + pair.Length)..];
            if (NegatedOriginPrefix.IsMatch(before)) continue;
            var prefix = OriginDeliveryPrefix.IsMatch(before);
            var suffix = OriginDepartureSuffix.IsMatch(after);
            var separator = pair.Groups["separator"].Value.Trim();
            var explicitChoice = separator is "/" or "／" or "或者" or "或" or "和" or "与" or "及" or "、";
            var both = Regex.IsMatch(after, @"^\s*(?:都|均|任一)");
            var adjacent = separator.Length == 0 && !Regex.IsMatch(before, @"(?:货在|货物在|货位于)\s*$");
            if (prefix || suffix && (explicitChoice || both || adjacent)) return "SZX,CAN";
        }
        return null;
    }

    public static string? ParseListedOrigins(string content)
    {
        // A real inquiry is often just cargo figures + origins + destination, with no explicit "价格/看看" wording.
        // Treat any piece/weight/volume data or explicit delivery wording as inquiry context too,
        // while keeping pure code lists (e.g. "广深北京重庆 MAD") out.
        if (!InquiryWords.IsMatch(content) && !CargoPiece.IsMatch(content)
            && !CargoWeight.IsMatch(content) && !CargoVolume.IsMatch(content)
            && !DeliveryOriginContext.IsMatch(content)) return null;
        return ScanOriginCodes(content);
    }

    // Single entry point for listed origins. The narrow pair path wins first (it carries the
    // "深圳/广州二选一" nuance); otherwise fall through to the unified city-list scanner.
    // Both entry points delegate to ScanOriginCodes, so city-to-airport mapping lives in one place.
    public static string? ParseOrigins(string content)
        => ParseAlternativeOrigins(content) ?? ParseListedOrigins(content);

    public static QuoteRoute Parse(string content)
    {
        var pairs = AirportPairPattern.Matches(content).Cast<Match>()
            .Where(match => !IsNonAirportToken(match.Groups["origin"].Value)
                && !IsNonAirportToken(match.Groups["destination"].Value)
                && !KnownPieceUnit.IsMatch(match.Groups["origin"].Value)
                && !KnownPieceUnit.IsMatch(match.Groups["destination"].Value))
            .Select(match => (Origin: match.Groups["origin"].Value.ToUpperInvariant(),
                Destination: match.Groups["destination"].Value.ToUpperInvariant()))
            .Distinct().ToArray();
        if (pairs.Length == 1 && pairs[0].Origin != pairs[0].Destination)
            return new(pairs[0].Origin, pairs[0].Destination);
        if (pairs.Length > 1) return new(null, null);
        var match = RoutePattern.Match(content);
        if (!match.Success) return new(null, null);
        var rawDestination = match.Groups["destination"].Value;
        if (IsNonAirportToken(rawDestination) || KnownPieceUnit.IsMatch(rawDestination)) return new(null, null);
        var destination = Normalize(rawDestination);
        if (destination is null) return new(null, null);
        var rawOrigin = match.Groups["origin"].Value;
        if (rawOrigin.StartsWith('从') && rawOrigin.Length > 2) rawOrigin = rawOrigin[1..];
        // Cargo units can occupy the origin slot of a route-like phrase ("15.67 CBM 到JFK/EWR").
        // They are not a stated origin: ignore them instead of poisoning origin fallbacks downstream.
        if (IsNonAirportToken(rawOrigin) || KnownPieceUnit.IsMatch(rawOrigin)) return new(null, destination);
        var origin = NormalizeOrigin(rawOrigin);
        return new(origin, destination, origin is null);
    }

    public static string? NormalizeOrigin(string value) => OriginCityAirports.TryGetValue(value.Trim(), out var airports)
        ? airports : Normalize(value);

    public static string? Normalize(string value)
    {
        var text = value.Trim();
        if (AirportAliases.TryGetValue(text, out var code)) return code;
        return text.Length == 3 && text.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z')
            ? text.ToUpperInvariant() : null;
    }

    public static string? InferTrailingDestination(string message)
    {
        var airports = StandaloneAirport.Matches(message).Cast<Match>()
            .Where(x => (x.Index == 0 || !char.IsDigit(message[x.Index - 1]))
                && !KnownPieceUnit.IsMatch(x.Groups["code"].Value)
                && !NonAirportTokens.Contains(x.Groups["code"].Value)).ToArray();
        if (airports.Length != 1) return null;
        var weights = CargoWeight.Matches(message);
        var volumes = CargoVolume.Matches(message);
        if (weights.Count != 1 || volumes.Count != 1
            || airports[0].Index < Math.Max(weights[0].Index + weights[0].Length, volumes[0].Index + volumes[0].Length)) return null;
        var before = message[..airports[0].Index].TrimEnd();
        if (Regex.IsMatch(before, @"(?:从|由|货在|起运地|发自)\s*$")) return null;
        return airports[0].Groups["code"].Value;
    }
}
