using System.Globalization;
using System.Text.RegularExpressions;

namespace AiBot.Application;

public static class MailValueNormalizer
{
    public static bool IsValid(MailFieldDefinition field, string value)
    {
        if (field.Key == "mawb" && (value.Replace("-", "").Length != 11 || !value.Replace("-", "").All(char.IsAsciiDigit))) return false;
        if (field.Key == "hs_code" && (value.Length is < 6 or > 10 || !value.All(char.IsAsciiDigit))) return false;
        return field.Kind switch
        {
            "integer" => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var integer) && integer > 0,
            "positive" or "money" => decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
                && number <= 1_000_000_000_000 && (field.Kind == "money" ? number >= 0 : number > 0),
            "airport" or "currency" => value.Length == 3 && value.All(c => c is >= 'A' and <= 'Z'),
            "date" => DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
            "boolean" => value is "是" or "否",
            _ => true
        };
    }
    public static bool Equivalent(string key, string left, string right)
    {
        var definition = MailFieldCatalog.Fields.FirstOrDefault(f => f.Key == key);
        if (definition is not null) { left = NormalizeField(definition, left); right = NormalizeField(definition, right); }
        return BookingInstructionRules.Equivalent(key, BookingInstructionRules.CanonicalValue(key, left), BookingInstructionRules.CanonicalValue(key, right));
    }

    public static string NormalizeField(MailFieldDefinition field, string raw)
    {
        var value = Normalize(field.Kind, raw);
        if (field.Kind is not ("positive" or "integer" or "money")) return value;
        var match = Regex.Match(value, @"^(?<number>\d+(?:,\d{3})*(?:\.\d+)?)\s*(?<unit>[A-Za-z][A-Za-z0-9³]*|公斤|千克|立方米|件|箱|托)?$", RegexOptions.CultureInvariant);
        if (match.Success && match.Groups["number"].Value.Count(c => c == ',') == 1 && !match.Groups["number"].Value.Contains('.')) return value;
        if (!match.Success || !decimal.TryParse(match.Groups["number"].Value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands,
            CultureInfo.InvariantCulture, out var number)) return value;
        var unit = match.Groups["unit"].Value.ToUpperInvariant();
        decimal? scale = unit.Length == 0 ? 1m : field.Key switch
        {
            "gross" or "customer_weight" or "cost_weight" or "volume_weight" => unit switch {
                "KG" or "KGS" or "公斤" or "千克" => 1m, "LB" or "LBS" => 0.45359237m, _ => null },
            "volume" => unit switch { "CBM" or "M3" or "M³" or "立方米" => 1m, "L" => 0.001m, _ => null },
            "pieces" => unit is "PCS" or "PC" or "PCE" or "CTN" or "CTNS" or "PLT" or "PLTS" or "PKG" or "PKGS" or "件" or "箱" or "托" ? 1m : null,
            _ => null
        };
        return scale is { } factor ? (number * factor).ToString("0.################", CultureInfo.InvariantCulture) : value;
    }
    public static string Normalize(string kind, string raw)
    {
        var value = raw.Trim();
        if (kind is "airport" or "currency") return value.ToUpperInvariant();
        if (kind == "date" && DateOnly.TryParseExact(value,
            ["yyyy-MM-dd", "yyyy/M/d", "yyyy年M月d日", "yyyy.MM.dd"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return value;
    }
}
