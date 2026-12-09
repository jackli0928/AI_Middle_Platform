using System.Text.RegularExpressions;

namespace AiBot.Application;

public static class AirlineCodeResolver
{
    private static readonly (string Code, string[] Names)[] Airlines =
    [
        ("CA", ["中国国际航空", "中国国航", "国航", "Air China"]),
        ("CZ", ["中国南方航空", "南方航空", "南航", "China Southern"]),
        ("MU", ["中国东方航空", "东方航空", "东航", "China Eastern"]),
        ("ZH", ["深圳航空", "深航", "Shenzhen Airlines"]),
        ("MF", ["厦门航空", "厦航", "Xiamen Airlines"]),
        ("HU", ["海南航空", "海航", "Hainan Airlines"]),
        ("3U", ["四川航空", "川航", "Sichuan Airlines"]),
        ("O3", ["顺丰航空", "SF Airlines"]),
        ("QR", ["卡塔尔航空", "卡航", "Qatar Airways"]),
        ("TK", ["土耳其航空", "土航", "Turkish Airlines"]),
        ("LH", ["汉莎航空", "德国汉莎", "Lufthansa"]),
        ("EK", ["阿联酋航空", "阿联酋航", "Emirates"]),
        ("SQ", ["新加坡航空", "新航", "Singapore Airlines"]),
        ("CX", ["国泰航空", "国泰", "Cathay Pacific"]),
        ("KE", ["大韩航空", "大韩航", "Korean Air"]),
        ("JL", ["日本航空", "日航", "Japan Airlines"])
    ];

    public static string? ParsePositive(string message)
    {
        var result = new List<string>();
        foreach (var clause in Regex.Split(message, @"[，,；;。\n]"))
        {
            if (Regex.IsMatch(clause, @"不要|不走|排除|避开|别用|不考虑|不能走|不用|是否|能否|[?？]")) continue;
            foreach (var (code, names) in Airlines)
            {
                if (names.Any(name => clause.Contains(name, StringComparison.OrdinalIgnoreCase))
                    || Regex.IsMatch(clause, @"(?<![A-Za-z0-9])" + code + @"(?![A-Za-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                    result.Add(code);
            }
            var explicitCodes = Regex.Match(clause, @"(?:航司|航空公司|指定|只看|改走|走)\s*[:：]?\s*(?<codes>[A-Z0-9]{2}(?:\s*[/、，,]\s*[A-Z0-9]{2})*)\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (explicitCodes.Success)
                result.AddRange(Regex.Split(explicitCodes.Groups["codes"].Value.ToUpperInvariant(), @"\s*[/、，,]\s*")
                    .Where(x => x is not ("TO" or "KG" or "CB")));
        }
        return result.Count == 0 ? null : string.Join(',', result.Distinct(StringComparer.Ordinal));
    }

    public static bool ClearsPreference(string message) =>
        Regex.IsMatch(message, @"(?:取消|不指定|不限|不限制|任意|均可|都可以|随便)\s*(?:航司|航空公司)|(?:航司|航空公司)\s*(?:不限|不限制|任意|均可|都可以|随便)");

    public static string? NormalizeCodes(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var codes = value.Split(',').Select(x => x.Trim().ToUpperInvariant()).ToArray();
        return codes.Length is < 1 or > 20 || codes.Any(x => x.Length != 2 || x.Any(c => !char.IsAsciiLetterOrDigit(c)))
            ? null : string.Join(',', codes.Distinct(StringComparer.Ordinal));
    }
}
