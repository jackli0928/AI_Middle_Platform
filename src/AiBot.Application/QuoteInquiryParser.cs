using System.Globalization;
using System.Text.RegularExpressions;

namespace AiBot.Application;

public static partial class QuoteInquiryParser
{
    public const string PieceUnitPattern = @"(?:超高托盘|塑料托盘|木托盘|托盘|卡板|纸箱|木箱|框箱|件|箱|托|袋|桶|卷|捆|包|PCS?|CTNS?|PLTS?|PALLETS?|PIECES?|CARTONS?|BOX(?:ES)?|PKGS?|PACKAGES?|BAGS?|SACKS?|BALES?|BUNDLES?|CRATES?|CASES?|DRUMS?|ROLLS?|SKIDS?)";
    public static bool IsCompleteInquiry(string content)
    {
        if (TrackingOperationPattern().IsMatch(content)) return false;
        var fields = Parse(content);
        return fields.ContainsKey("destination") && fields.ContainsKey("piece")
            && fields.ContainsKey("gross_weight") && fields.ContainsKey("volume");
    }

    public static Dictionary<string, object> Parse(string content)
    {
        var fields = new Dictionary<string, object>();
        var destination = DestinationPattern().Matches(content);
        var airportCodes = destination.Cast<Match>().Select(x => x.Groups[1].Value)
            .Where(x => x.Length == 3 && x.All(char.IsAsciiLetter)).Select(x => x.ToUpperInvariant())
            .Distinct(StringComparer.Ordinal).ToArray();
        if (airportCodes.Length == 1) fields["destination"] = airportCodes[0];
        else if (airportCodes.Length == 0 && destination.Count == 1)
            fields["destination"] = destination[0].Groups[1].Value.ToUpperInvariant();
        else if (destination.Count == 0)
        {
            var englishDestination = EnglishDestinationPattern().Matches(content);
            if (englishDestination.Count == 1)
                fields["destination"] = englishDestination[0].Groups[1].Value.ToUpperInvariant();
        }

        var totalPieces = TotalPiecePattern().Matches(content);
        var pieces = PiecePattern().Matches(content);
        var selected = totalPieces.Count == 1 ? totalPieces[0] : pieces.Count == 1 ? pieces[0] : null;
        if (selected is null && totalPieces.Count == 0)
        {
            var lineEnd = content.IndexOfAny(['\r', '\n']);
            if (lineEnd > 0 && pieces.Cast<Match>().Count(match => match.Index < lineEnd) == 1
                && !Regex.IsMatch(content[..lineEnd], @"\d\s*[x×*]\s*\d"))
                selected = pieces.Cast<Match>().First(match => match.Index < lineEnd);
        }
        if (selected is not null && int.TryParse(selected.Groups[1].Value, out var count) && count > 0)
            fields["piece"] = count;

        AddPositiveNumber(fields, "gross_weight", WeightPattern().Matches(content));
        AddPositiveNumber(fields, "volume", VolumePattern().Matches(content));
        return fields;
    }

    private static void AddPositiveNumber(Dictionary<string, object> fields, string name, MatchCollection matches)
    {
        if (matches.Count == 1 && double.TryParse(matches[0].Groups[1].Value, NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value > 0)
            fields[name] = value;
    }

    [GeneratedRegex(@"(?:目的地|到|至|飞)\s*[：:]?\s*([A-Za-z]{3}|[\u4e00-\u9fff]{2,12})(?![A-Za-z\u4e00-\u9fff])", RegexOptions.IgnoreCase)]
    private static partial Regex DestinationPattern();

    [GeneratedRegex(@"(?<![A-Za-z])to\s+([A-Za-z]{3})(?![A-Za-z])", RegexOptions.IgnoreCase)]
    private static partial Regex EnglishDestinationPattern();

    [GeneratedRegex(@"订阅|取消|轨迹|监控|推送|主单|运单|邮件", RegexOptions.IgnoreCase)]
    private static partial Regex TrackingOperationPattern();

    [GeneratedRegex(@"(?<![\d.])(\d{1,9})\s*" + PieceUnitPattern + @"(?![A-Za-z])", RegexOptions.IgnoreCase)]
    private static partial Regex PiecePattern();

    [GeneratedRegex(@"(?:总件数|合计|总计|共)\s*[:：]?\s*(\d{1,9})\s*" + PieceUnitPattern + @"(?![A-Za-z])", RegexOptions.IgnoreCase)]
    private static partial Regex TotalPiecePattern();

    [GeneratedRegex(@"(?<![\d.])(\d+(?:\.\d+)?)\s*(?:KGS?|公斤|千克)(?![A-Za-z])", RegexOptions.IgnoreCase)]
    private static partial Regex WeightPattern();

    [GeneratedRegex(@"(?<![\d.])(\d+(?:\.\d+)?)\s*(?:CBM|M3|M³|立方米|立方|方)(?![A-Za-z])", RegexOptions.IgnoreCase)]
    private static partial Regex VolumePattern();
}
