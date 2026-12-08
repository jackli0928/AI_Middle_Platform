using System.Text.RegularExpressions;

namespace AiBot.Application;

public static class QuoteIntent
{
    private static readonly Regex CapabilityQuestion = new(@"^(?:你好[，,！!。\s]*)?(?:你|您|这个机器人|机器人).{0,12}(?:能|可以|会|支持).{0,20}(?:报价|询价|查价|查询价格|查询运价).{0,8}[？?]?\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex BusinessTerms = new(@"报价|询价|查价|运价|空运|货运|运费|运到|发往|目的地|起运地|毛重|体积|\b(?:CBM|KGS?|M3|CTN|PKG|PCS)\b|\d+\s*(?:件|托|箱|方|公斤|千克)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ExplicitNewInquiry = new(@"新询价|新的一票|另一票|另外一票|重新询价|重新报价|(?:请|帮我|我要)\s*(?:帮我)?\s*(?:查价|询价|报价|(?:查询|查一下)(?:这一票|这票|最新)?(?:的)?(?:运价|价格|报价))",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PriorResultReference = new(@"刚才|上面|上一份|前一份|之前|那条报价", RegexOptions.Compiled);
    private static readonly Regex Requery = new(@"重新|最新|再查|新询价|新的一票|另一票|另外一票", RegexOptions.Compiled);
    private static readonly Regex PublicInformation = new(@"清关(?:要求|规定|政策|规则)|通关(?:要求|规定|政策|规则)|(?:机场|航空|货运|出口|进口).{0,12}(?:政策|法规|规定|要求)|天气|新闻|预警",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PriceRequest = new(@"报价|询价|查价|运价|运费|价格|多少钱|费率", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool IsExplicitNewInquiry(string content) => ExplicitNewInquiry.IsMatch(content)
        && !TrackingIntent.IsLikelyTracking(content)
        && (!PriorResultReference.IsMatch(content) || Requery.IsMatch(content));

    public static bool IsInquiry(string content) => QuoteInquiryParser.IsCompleteInquiry(content)
        || (!(CapabilityQuestion.IsMatch(content.Trim()) && QuoteInquiryParser.Parse(content).Count == 0)
            && BusinessTerms.IsMatch(content));

    public static bool IsPublicInformationQuestion(string content) => PublicInformation.IsMatch(content)
        && !PriceRequest.IsMatch(content) && !IsStructuredCargo(content)
        && !QuoteInquiryParser.IsCompleteInquiry(content);

    public static bool IsExecutionRequest(string content) => IsInquiry(content) && !IsInformationQuestion(content)
        && !TrackingIntent.IsExecutionRequest(content)
        && (!BusinessResultConversation.IsFollowup(content) || IsExplicitNewInquiry(content))
        && (IsStructuredCargo(content) || QuoteInquiryParser.IsCompleteInquiry(content)
            || IsExplicitNewInquiry(content) || HasCargoProfile(content) || HasPartialCargoProfile(content)
            || Regex.IsMatch(content,
                @"(?:只需要|直接|麻烦|请|帮我|我要|给我).{0,40}(?:报|查询|查).{0,24}(?:价|运费)|(?:价|运费).{0,16}(?:查询|查)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
    public static bool IsInformationQuestion(string content) => PriceRequest.IsMatch(content)
        && Regex.IsMatch(content, @"怎么|如何|为什么|什么是|规则|公式|计算方式|有哪些|能不能|可不可以",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool IsStructuredCargo(string content)
    {
        if (TrackingIntent.IsExecutionRequest(content)) return false;
        if (BusinessResultConversation.IsFollowup(content) && !IsExplicitNewInquiry(content)) return false;
        var fields = QuoteInquiryParser.Parse(content);
        return fields.ContainsKey("piece") && fields.ContainsKey("gross_weight")
            && fields.ContainsKey("volume") && (fields.ContainsKey("destination")
                || Regex.IsMatch(content, @"(?<![A-Za-z])[A-Z]{3}(?![A-Za-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
    }

    private static bool HasCargoProfile(string content)
    {
        var fields = QuoteInquiryParser.Parse(content);
        return (fields.ContainsKey("destination") || Regex.IsMatch(content,
                @"(?:到|至|去|飞往|飞到|目的地)\s*(?:[A-Za-z]{3}|[\u4e00-\u9fff]{2,12})",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) && fields.ContainsKey("piece")
            && (fields.ContainsKey("gross_weight") || QuoteInquiryParser.HasAmbiguousGrossWeight(content))
            && Regex.IsMatch(content, @"\d\s*[x×*]\s*\d", RegexOptions.CultureInvariant);
    }

    private static bool HasPartialCargoProfile(string content)
    {
        var fields = QuoteInquiryParser.Parse(content);
        return fields.ContainsKey("destination")
            && new[] { "piece", "gross_weight", "volume" }.Count(fields.ContainsKey) >= 2;
    }
}
