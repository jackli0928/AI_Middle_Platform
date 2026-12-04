using System.Text.Json;
using System.Text.RegularExpressions;

namespace AiBot.Application;

public static class ConversationRoute
{
    private static readonly Regex Exit = new(@"^(?:取消(?:这票|本次|这个)?(?:询价|报价)?|先?停止(?:这票|这个)?(?:询价|报价)|换个话题|不聊报价了|先不报价了|不报价了)[。！!\s]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex QuoteFollowup = new(@"\b[A-Z]{3}\b|改成|更正|确认|提货|货好|出货|机场到机场|门到门|^是的[。！!\s]*$|^对[。！!\s]*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Amendment = new(@"增加到|改成|更新为|调整到|调整为|更改为|修改为", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex NewTicketChoice = new(@"(?:^|[，,、\s])(?:新票|新的一票|作为新票|新询价|另开一票)(?:$|[。！!\s])", RegexOptions.Compiled);
    private static readonly Regex RevisionChoice = new(@"(?:^|[，,、\s])(?:修改上一票|更新上一票|修订上一票|还是同一票|同一票|原票修改)(?:$|[。！!\s])", RegexOptions.Compiled);

    public static bool IsExit(string message) => Exit.IsMatch(message.Trim());
    public static bool IsQuoteFollowup(string message) => QuoteInquiryParser.Parse(message).Count > 0
        || QuoteFollowup.IsMatch(message.Trim()) || QuoteRouteResolver.ParseAlternativeOrigins(message) is not null;
    public static bool IsAmendment(string message) => Amendment.IsMatch(message);
    public static string? TicketChoice(string message) => NewTicketChoice.IsMatch(message.Trim()) ? "new"
        : RevisionChoice.IsMatch(message.Trim()) ? "revision" : null;
    public static bool ConfirmsDestination(string message, string? airport, bool allowBare = false)
    {
        if (airport is null) return false;
        if (allowBare && Regex.IsMatch(message.Trim(), @"^(?:是|是的|对|确认|没错)[。！!\s]*$")) return true;
        var code = Regex.Escape(airport);
        return Regex.IsMatch(message, @"(?:是|对|确认|没错|就是)\s*(?:的[，,、\s]*)?" + code + @"(?![A-Za-z])|(?<![A-Za-z])"
            + code + @"\s*(?:是)?目的地", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
    public static string TicketChoiceQuestion(QuoteDialogueState state)
    {
        var airport = state.Fields.GetValueOrDefault("destination");
        var destination = state.DestinationConfirmed ? "" : airport is null
            ? "请补充目的地机场三字码。" : $"请确认 {airport} 是目的地机场。";
        var relation = state.TicketRelation.Length == 0 ? "请说明是「新票」还是「修改上一票」。" : "";
        return "收到货物数据。" + destination + relation
            + (airport is not null && !state.DestinationConfirmed && state.TicketRelation.Length == 0
                ? $"例如回复「{airport} 是目的地，新票」。" : "") + "确认前不会查询运价。";
    }

    public static string Parse(string response, string? customerMessage = null)
    {
        var value = response.Trim();
        if (value.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewline = value.IndexOf('\n');
            var close = value.LastIndexOf("```", StringComparison.Ordinal);
            if (firstNewline < 0 || close <= firstNewline) throw new JsonException("消息意图格式无效。");
            value = value[(firstNewline + 1)..close].Trim();
        }
        using var json = JsonDocument.Parse(value);
        if (json.RootElement.ValueKind != JsonValueKind.Object
            || !json.RootElement.TryGetProperty("route", out var route)
            || route.ValueKind != JsonValueKind.String
            || route.GetString() is not ("quote" or "tracking" or "chat" or "clarify" or "result"))
            throw new JsonException("消息意图格式无效。");
        var selected = route.GetString()!;
        if (customerMessage is not null && selected is ("quote" or "tracking"))
        {
            if (!json.RootElement.TryGetProperty("evidence", out var evidence)
                || evidence.ValueKind != JsonValueKind.String
                || evidence.GetString() is not { Length: > 0 and <= 80 } phrase
                || !customerMessage.Contains(phrase, StringComparison.OrdinalIgnoreCase))
                return "clarify";
        }
        return selected;
    }
}
