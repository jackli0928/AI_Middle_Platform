using System.Text.RegularExpressions;

namespace AiBot.Application;

public static class QuoteCurrencyPreference
{
    private static readonly (string Code, Regex Pattern)[] Currencies =
    [
        ("USD", new(@"美元|美金|(?<![A-Za-z])USD(?![A-Za-z])", RegexOptions.Compiled | RegexOptions.IgnoreCase)),
        ("CNY", new(@"人民币|(?<![A-Za-z])CNY(?![A-Za-z])", RegexOptions.Compiled | RegexOptions.IgnoreCase)),
        ("EUR", new(@"欧元|(?<![A-Za-z])EUR(?![A-Za-z])", RegexOptions.Compiled | RegexOptions.IgnoreCase)),
        ("GBP", new(@"英镑|(?<![A-Za-z])GBP(?![A-Za-z])", RegexOptions.Compiled | RegexOptions.IgnoreCase))
    ];

    public static IReadOnlyList<string> Mentioned(string message) => Currencies
        .Where(currency => currency.Pattern.IsMatch(message)).Select(currency => currency.Code).ToArray();
}
