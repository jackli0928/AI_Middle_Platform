using System.Text.RegularExpressions;

namespace AiBot.Application;

public static class ChatWebSearchPolicy
{
    private static readonly Regex Current = new(@"今天|今日|昨天|明天|现在|当前|目前|最新|近期|实时|今年|本周|本月|刚刚|最近|截至|截止|查(?:询|一?下|找)|搜索|上网|联网|官网|新闻|天气|预警|航班动态|现任|现价|汇率|股价|政策|法规|规定|清关要求",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool NeedsSearch(string message) => Current.IsMatch(message);
    public static bool ShouldSearch(string route, string message, bool enabled) =>
        enabled && route == "chat" && NeedsSearch(message);

    public static bool ShouldSearchInformation(string route, string message, bool enabled, bool modelNeedsWeb) =>
        enabled && (route == "chat" && (modelNeedsWeb || NeedsSearch(message))
            || route == "result" && modelNeedsWeb);

    public static bool Supports(AiBot.Domain.AiModelEndpoint model) => model.ApiStyle == "responses"
        && model.ModelId.StartsWith("qwen4-", StringComparison.OrdinalIgnoreCase)
        && Uri.TryCreate(model.Endpoint, UriKind.Absolute, out var endpoint)
        && endpoint.Scheme == Uri.UriSchemeHttps
        && (endpoint.Host.Equals("maas.qianwenaiapi.com", StringComparison.OrdinalIgnoreCase)
            || endpoint.Host.Equals("dashscope.aliyuncs.com", StringComparison.OrdinalIgnoreCase)
            || endpoint.Host.EndsWith(".maas.aliyuncs.com", StringComparison.OrdinalIgnoreCase));
}
