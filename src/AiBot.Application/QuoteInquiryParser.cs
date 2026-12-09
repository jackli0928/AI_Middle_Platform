using System.Globalization;
using System.Text.RegularExpressions;

namespace AiBot.Application;

public static partial class QuoteInquiryParser
{
    public const string PieceUnitPattern = @"(?:超高托盘|塑料托盘|木托盘|托盘|卡板|纸箱|木箱|框箱|件|箱|托|拖(?![\p{L}])|袋|桶|卷|捆|包|PCS?|CTNS?|PLTS?|PALLETS?|PIECES?|CARTONS?|BOX(?:ES)?|PKGS?|PACKAGES?|BAGS?|SACKS?|BALES?|BUNDLES?|CRATES?|CASES?|DRUMS?|ROLLS?|SKIDS?)";
    private static readonly Regex DimensionTriple = new(@"(?<![\d.])\d+(?:\.\d+)?\s*[x×*]\s*\d+(?:\.\d+)?\s*[x×*]\s*\d+(?:\.\d+)?", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    public static bool IsDimensionCoordinate(string content, int index) =>
        DimensionTriple.Matches(content).Cast<Match>().Any(match => index >= match.Index && index < match.Index + match.Length);
    private static readonly HashSet<string> CommonOriginAirports = ["SZX", "CAN"];
    public static bool IsCompleteInquiry(string content)
    {
        if (TrackingOperationPattern().IsMatch(content)) return false;
        if (BusinessResultConversation.IsFollowup(content) && !QuoteIntent.IsExplicitNewInquiry(content)) return false;
        var fields = Parse(content);
        return fields.ContainsKey("destination") && fields.ContainsKey("piece")
            && fields.ContainsKey("gross_weight") && fields.ContainsKey("volume");
    }

    public static Dictionary<string, object> Parse(string content)
    {
        var fields = new Dictionary<string, object>();
        var namedAirport = NamedAirportPattern().Matches(content);
        if (namedAirport.Count == 1) fields["destination"] = namedAirport[0].Groups[1].Value.ToUpperInvariant();
        var destination = DestinationPattern().Matches(content);
        var airportCodes = destination.Cast<Match>().Select(x => x.Groups[1].Value)
            .Where(x => x.Length == 3 && x.All(char.IsAsciiLetter)).Select(x => x.ToUpperInvariant())
            .Distinct(StringComparer.Ordinal).ToArray();
        var normalizedDestinations = destination.Cast<Match>()
            .Select(x => QuoteRouteResolver.Normalize(x.Groups[1].Value))
            .Where(x => x is not null).Distinct(StringComparer.Ordinal).ToArray();
        if (!fields.ContainsKey("destination") && airportCodes.Length == 1) fields["destination"] = airportCodes[0];
        else if (!fields.ContainsKey("destination") && airportCodes.Length == 0 && normalizedDestinations.Length == 1)
            fields["destination"] = normalizedDestinations[0]!;
        else if (!fields.ContainsKey("destination") && airportCodes.Length == 0 && normalizedDestinations.Length == 0)
        {
            var englishDestination = EnglishDestinationPattern().Matches(content);
            if (englishDestination.Count == 1)
                fields["destination"] = englishDestination[0].Groups[1].Value.ToUpperInvariant();
            else if (englishDestination.Count == 0 && InferLeadingDestination(content) is { } leading)
                fields["destination"] = leading;
        }
        if (!fields.ContainsKey("destination") && QuoteRouteResolver.Parse(content).Destination is { } routeDestination)
            fields["destination"] = routeDestination;

        var totalPieces = TotalPiecePattern().Matches(content);
        var pieces = PiecePattern().Matches(content).Cast<Match>()
            .Where(match => !IsDimensionCoordinate(content, match.Index)).ToArray();
        var selected = totalPieces.Count == 1 ? totalPieces[0] : pieces.Length == 1 ? pieces[0] : null;
        if (selected is null && totalPieces.Count == 0)
        {
            var lineEnd = content.IndexOfAny(['\r', '\n']);
            if (lineEnd > 0 && pieces.Count(match => match.Index < lineEnd) == 1
                && !Regex.IsMatch(content[..lineEnd], @"\d\s*[x×*]\s*\d"))
                selected = pieces.First(match => match.Index < lineEnd);
        }
        if (selected is not null && int.TryParse(selected.Groups[1].Value, out var count) && count > 0)
            fields["piece"] = count;
        if (!fields.ContainsKey("piece"))
        {
            var barePieces = BarePieceCountPattern().Matches(content);
            if (barePieces.Count == 1 && int.TryParse(barePieces[0].Groups["count"].Value, out var bareCount)
                && bareCount > 0) fields["piece"] = bareCount;
        }

        AddPositiveNumber(fields, "gross_weight", WeightPattern().Matches(content).Cast<Match>()
            .Where(match => !IsVolumetricWeight(content, match)));
        if (!fields.ContainsKey("gross_weight"))
            AddPositiveNumber(fields, "gross_weight", TotalWeightWithPerPiecePattern().Matches(content));
        if (HasAmbiguousGrossWeight(content)) fields.Remove("gross_weight");
        AddPositiveNumber(fields, "volume", VolumePattern().Matches(content));
        var compact = PriorReferencePattern().IsMatch(content) && !QuoteIntent.IsExplicitNewInquiry(content)
            ? null : CompactCargoPattern().Match(content);
        if (compact is { Success: true } && int.TryParse(compact.Groups["pieces"].Value, out var compactPieces)
            && double.TryParse(compact.Groups["weight"].Value, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var compactWeight)
            && double.TryParse(compact.Groups["volume"].Value, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var compactVolume)
            && compactPieces > 0 && compactWeight > 0 && compactVolume > 0)
        {
            fields.TryAdd("piece", compactPieces);
            fields.TryAdd("gross_weight", compactWeight);
            fields.TryAdd("volume", compactVolume);
            var code = compact.Groups["code"].Value.ToUpperInvariant();
            if (!fields.ContainsKey("destination") && !CommonOriginAirports.Contains(code)
                && !QuoteRouteResolver.IsNonAirportToken(code)
                && StandaloneAirportPattern().Matches(content).Cast<Match>()
                    .Count(x => !KnownPieceUnitPattern().IsMatch(x.Value)
                        && !QuoteRouteResolver.IsNonAirportToken(x.Value)) == 1)
                fields["destination"] = code;
        }
        var trailingCompact = PriorReferencePattern().IsMatch(content) && !QuoteIntent.IsExplicitNewInquiry(content)
            ? null : TrailingCompactCargoPattern().Match(content);
        if (trailingCompact is { Success: true }
            && int.TryParse(trailingCompact.Groups["pieces"].Value, out var trailingPieces)
            && double.TryParse(trailingCompact.Groups["weight"].Value, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var trailingWeight)
            && double.TryParse(trailingCompact.Groups["volume"].Value, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var trailingVolume)
            && trailingPieces > 0 && trailingWeight > 0 && trailingVolume > 0)
        {
            fields.TryAdd("piece", trailingPieces);
            fields.TryAdd("gross_weight", trailingWeight);
            fields.TryAdd("volume", trailingVolume);
        }
        if (!fields.ContainsKey("destination") && fields.ContainsKey("piece")
            && fields.ContainsKey("gross_weight") && fields.ContainsKey("volume")
            && LeadingAirportDataPattern().Match(content) is { Success: true } dataHead)
        {
            var code = dataHead.Groups["code"].Value.ToUpperInvariant();
            if (!CommonOriginAirports.Contains(code) && !QuoteRouteResolver.IsNonAirportToken(code)
                && StandaloneAirportPattern().Matches(content).Cast<Match>()
                    .Count(x => !KnownPieceUnitPattern().IsMatch(x.Value)
                        && !QuoteRouteResolver.IsNonAirportToken(x.Value)) == 1)
                fields["destination"] = code;
        }
        if (!fields.ContainsKey("destination") && QuoteRouteResolver.InferTrailingDestination(content) is { } inferred)
            fields["destination"] = inferred;
        if (!fields.ContainsKey("destination") && fields.ContainsKey("piece")
            && fields.ContainsKey("gross_weight") && fields.ContainsKey("volume")
            && InferUniqueDestination(content) is { } unique)
            fields["destination"] = unique;
        return fields;
    }

    private static string? InferUniqueDestination(string content)
    {
        var candidates = StandaloneAirportPattern().Matches(content).Cast<Match>()
            .Where(match => (match.Index == 0 || !char.IsDigit(content[match.Index - 1]))
                && !KnownPieceUnitPattern().IsMatch(match.Value)
                && !QuoteRouteResolver.IsNonAirportToken(match.Value))
            .Select(match => match.Value.ToUpperInvariant()).Distinct(StringComparer.Ordinal).ToArray();
        if (candidates.Length != 1 || CommonOriginAirports.Contains(candidates[0])) return null;
        var code = Regex.Escape(candidates[0]);
        if (Regex.IsMatch(content, @"(?:从|由|货在|起运地|发自|FROM)\s*" + code + @"(?![A-Za-z])|(?<![A-Za-z])" + code + @"\s*(?:发|出|起飞)", RegexOptions.IgnoreCase))
            return null;
        return candidates[0];
    }

    private static string? InferLeadingDestination(string content)
    {
        var head = LeadingAirportCargoPattern().Match(content);
        if (!head.Success) return null;
        var code = head.Groups["code"].Value.ToUpperInvariant();
        if (CommonOriginAirports.Contains(code) || QuoteRouteResolver.IsNonAirportToken(code)) return null;
        var airports = StandaloneAirportPattern().Matches(content).Cast<Match>()
            .Where(match => !KnownPieceUnitPattern().IsMatch(match.Value)
                && !QuoteRouteResolver.IsNonAirportToken(match.Value))
            .ToArray();
        return airports.Length == 1 && WeightPattern().Matches(content).Cast<Match>()
                .Count(match => !IsVolumetricWeight(content, match)) == 1
            && VolumePattern().Matches(content).Count == 1 ? code : null;
    }

    private static bool IsVolumetricWeight(string content, Match match) => Regex.IsMatch(content[..match.Index],
        @"(?:体积重(?:量)?|材积重|容积重|泡重|抛重|计费重)\s*[:：]?\s*$", RegexOptions.IgnoreCase);

    private static void AddPositiveNumber(Dictionary<string, object> fields, string name, IEnumerable<Match> matches)
    {
        var candidates = matches.Take(2).ToArray();
        if (candidates.Length == 1 && double.TryParse(candidates[0].Groups[1].Value, NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value > 0)
            fields[name] = value;
    }

    public static bool HasAmbiguousGrossWeight(string content) => Regex.IsMatch(content,
        @"(?<![\d.])\d+(?:\.\d+)?\s*(?:-|~|～|至|到)\s*\d+(?:\.\d+)?\s*(?:KGS?|公斤|千克)(?![A-Za-z])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [GeneratedRegex(@"(?:目的地|到|至|去|飞)\s*[：:]?\s*([A-Za-z]{3}|[\u4e00-\u9fff]{2,12})(?![A-Za-z\u4e00-\u9fff])", RegexOptions.IgnoreCase)]
    private static partial Regex DestinationPattern();

    [GeneratedRegex(@"(?:目的地|到|至|飞)\s*[：:]?\s*[\u4e00-\u9fff]{2,12}\s*([A-Za-z]{3})(?![A-Za-z])", RegexOptions.IgnoreCase)]
    private static partial Regex NamedAirportPattern();

    [GeneratedRegex(@"(?<![A-Za-z])to\s+([A-Za-z]{3})(?![A-Za-z])", RegexOptions.IgnoreCase)]
    private static partial Regex EnglishDestinationPattern();

    [GeneratedRegex(@"^\s*(?<code>[A-Z]{3})(?![A-Za-z])\s+\d{1,9}\s*" + PieceUnitPattern + @"(?![A-Za-z])", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingAirportCargoPattern();

    [GeneratedRegex(@"^\s*(?<code>[A-Z]{3})(?![A-Za-z])\s*(?:数据|货物|这票|询价)\s*(?:增加到|改成|更新为|调整到|调整为|[:：])", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingAirportDataPattern();

    // Customer shorthand: destination / pieces / gross kg / cubic metres; dimensions may follow.
    [GeneratedRegex(@"^\s*(?:(?:请|帮我)\s*)?(?:(?:查询|询价|查价|报价)(?:这一票|这票)?\s*)?(?:[A-Z]{3}\s*(?:-|–|—|→|->)\s*)?(?<code>[A-Z]{3})(?![A-Za-z])\s+(?<pieces>\d{1,9})\s*[/／]\s*(?<weight>\d{1,9}(?:\.\d+)?)\s*[/／]\s*(?<volume>\d{1,9}(?:\.\d+)?)(?![\d./／])", RegexOptions.IgnoreCase)]
    private static partial Regex CompactCargoPattern();

    [GeneratedRegex(@"(?<![\d./／])(?<pieces>\d{1,9})\s*[/／]\s*(?<weight>\d{1,9}(?:\.\d+)?)\s*[/／]\s*(?<volume>\d{1,9}(?:\.\d+)?)\s*(?:CBM|M3|M³|方)(?![A-Za-z])", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingCompactCargoPattern();

    [GeneratedRegex(@"刚才|之前|上次|那条|上一份|前一份")]
    private static partial Regex PriorReferencePattern();

    [GeneratedRegex(@"(?<![A-Za-z])[A-Z]{3}(?![A-Za-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StandaloneAirportPattern();

    [GeneratedRegex(@"^" + PieceUnitPattern + @"$", RegexOptions.IgnoreCase)]
    private static partial Regex KnownPieceUnitPattern();

    [GeneratedRegex(@"订阅|取消|轨迹|监控|推送|主单|运单|邮件", RegexOptions.IgnoreCase)]
    private static partial Regex TrackingOperationPattern();

    [GeneratedRegex(@"(?<![\d.])(\d{1,9})\s*" + PieceUnitPattern + @"(?![A-Za-z])", RegexOptions.IgnoreCase)]
    private static partial Regex PiecePattern();

    [GeneratedRegex(@"(?:总件数|合计|总计|共)\s*[:：]?\s*(\d{1,9})\s*" + PieceUnitPattern + @"(?![A-Za-z])", RegexOptions.IgnoreCase)]
    private static partial Regex TotalPiecePattern();

    [GeneratedRegex(@"(?:总件数|件数|合计|总计|共)\s*[:：]?\s*(?<count>\d{1,9})(?![\d\p{L}])|(?<![\d.])(?<count>\d{1,9})\s*(?:[/／,，]|\s)\s*\d+(?:\.\d+)?\s*(?:KGS?|公斤|千克)(?![A-Za-z])", RegexOptions.IgnoreCase)]
    private static partial Regex BarePieceCountPattern();

    [GeneratedRegex(@"(?<![\d.])(\d+(?:\.\d+)?)\s*(?:KGS?|公斤|千克)(?![A-Za-z])", RegexOptions.IgnoreCase)]
    private static partial Regex WeightPattern();

    [GeneratedRegex(@"(?<![\d.])(\d+(?:\.\d+)?)\s*(?:KGS?|公斤|千克)\s*[（(]\s*1\s*[:：]\s*\d+(?:\.\d+)?\s*(?:KGS?|公斤|千克)\s*[）)]", RegexOptions.IgnoreCase)]
    private static partial Regex TotalWeightWithPerPiecePattern();

    [GeneratedRegex(@"(?<![\d.])(\d+(?:\.\d+)?)\s*(?:CBM|M3|M³|立方米|立方|方)(?![A-Za-z])", RegexOptions.IgnoreCase)]
    private static partial Regex VolumePattern();
}
