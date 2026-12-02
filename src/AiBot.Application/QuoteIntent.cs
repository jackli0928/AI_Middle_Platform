using System.Text.RegularExpressions;

namespace AiBot.Application;

public static class QuoteIntent
{
    private static readonly Regex CapabilityQuestion = new(@"^(?:你好[，,！!。\s]*)?(?:你|您|这个机器人|机器人).{0,12}(?:能|可以|会|支持).{0,20}(?:报价|询价|查价|查询价格|查询运价).{0,8}[？?]?\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex BusinessTerms = new(@"报价|询价|查价|运价|空运|货运|运费|运到|发往|目的地|起运地|毛重|体积|\b(?:CBM|KGS?|M3|CTN|PKG|PCS)\b|\d+\s*(?:件|托|箱|方|公斤|千克)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool IsInquiry(string content) => QuoteInquiryParser.IsCompleteInquiry(content)
        || (!(CapabilityQuestion.IsMatch(content.Trim()) && QuoteInquiryParser.Parse(content).Count == 0)
            && BusinessTerms.IsMatch(content));

    public static bool IsStructuredCargo(string content)
    {
        var fields = QuoteInquiryParser.Parse(content);
        return fields.ContainsKey("piece") && fields.ContainsKey("gross_weight")
            && fields.ContainsKey("volume") && (fields.ContainsKey("destination")
                || Regex.IsMatch(content, @"(?<![A-Za-z])[A-Z]{3}(?![A-Za-z])", RegexOptions.CultureInvariant));
    }
}
