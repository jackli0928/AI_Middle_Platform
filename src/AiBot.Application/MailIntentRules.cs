using System.Text.RegularExpressions;
using AiBot.Domain;

namespace AiBot.Application;

public static class MailIntentRules
{
    public static string CurrentBody(string body) => Regex.Split(body,
        @"(?im)^(?:>\s*|-----\s*(?:Original Message|原始邮件)|On .{1,200}wrote:|发件人[:：])")[0];

    public static MailAnalysis Classify(MailAnalysis analysis, string subject, string? route, string? locked, string lockSource)
    {
        var current = CurrentBody(analysis.Body);
        var reply = Regex.IsMatch(subject, @"^\s*(?:re|fw|fwd|回复|转发)\s*[:：]", RegexOptions.IgnoreCase);
        var text = reply ? current : subject + "\n" + current;
        bool Has(string pattern) => Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase);
        var intents = new List<string>();
        // A rate already written in an instruction is a fact, not a request for a quote.
        if ((!reply && Regex.IsMatch(subject, @"询价|报价|quote|quotation", RegexOptions.IgnoreCase)) ||
            Has(@"询价|请.{0,10}(?:报价|报个价|查价)|(?:麻烦|需要|烦请).{0,10}(?:报价|询价)|(?:求|询)运价|rate inquiry|request.{0,8}(?:quote|quotation)")) intents.Add("inquiry");
        if (Has(@"订舱申请|新订舱|新托书|出货指令|空运.{0,4}指令|交接指令|booking request|空运委托|(?:请|麻烦).{0,10}(?:订舱|订仓|放舱)|安排订舱|安排订仓|请订[A-Z0-9]{2}|订.{0,10}航班")) intents.Add("request");
        if (Has(@"订舱确认|舱位已确认|booking confirm(?:ed|ation)")) intents.Add("confirmation");
        if (Has(@"取消订舱|航班变更|改航班|改为|更正|cancelled|rebook|amend")) intents.Add("exception");
        if (Has(@"装箱单|单证|packing list|awb draft|运单草稿|文件检查")) intents.Add("documents");
        if (Regex.IsMatch(subject, @"退订|unsubscribe|自动回复|out of office", RegexOptions.IgnoreCase) ||
            Regex.IsMatch(current[..Math.Min(200, current.Length)], @"自动回复|out of office|this is an automatic reply", RegexOptions.IgnoreCase)) intents.Add("other");
        var uncertain = Has(@"(?:是否|能否|可否|不要|请勿|暂不|无需|如果|若).{0,12}(?:取消|订舱|订仓|已确认)|(?:not|do not).{0,12}(?:cancel|confirmed)");
        var content = uncertain ? "review" : intents.Contains("exception") ? "exception" :
            intents.Contains("confirmation") ? "confirmation" : intents.Contains("request") ? "request" :
            intents.Contains("inquiry") ? "inquiry" : intents.Contains("other") ? "other" : locked is null ? analysis.Category : "review";
        // An inherited reply subject must not turn a conditional cancellation into a new booking.
        return analysis with { Category = locked ?? content,
            Classification = new(route, content, intents.Distinct().ToArray(), locked, locked is null ? "none" : lockSource),
            Warnings = uncertain ? analysis.Warnings.Append("当前意图包含否定或条件表达，请人工确认业务动作。").Distinct().ToArray() : analysis.Warnings };
    }
}
