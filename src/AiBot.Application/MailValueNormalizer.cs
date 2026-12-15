using System.Globalization;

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
    public static bool Equivalent(string key, string left, string right) => BookingInstructionRules.Equivalent(key,
        BookingInstructionRules.CanonicalValue(key, left), BookingInstructionRules.CanonicalValue(key, right));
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
