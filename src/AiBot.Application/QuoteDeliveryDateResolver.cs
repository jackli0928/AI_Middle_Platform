using System.Globalization;
using System.Text.RegularExpressions;

namespace AiBot.Application;

public static class QuoteDeliveryDateResolver
{
    // Keep the date grammar separate from the cargo-ready context so dimensions, flights and rate expiry are ignored.
    private static readonly Regex Date = new(@"(?<![\dA-Za-z])(?:(?<year>\d{4})\s*(?:年|[-/.])\s*)?(?:(?<month>\d{1,2})\s*(?:月|[-/.])\s*)?(?<day>\d{1,2})\s*(?:号|日)(?!\d)|(?<![\dA-Za-z])(?:(?<numericYear>\d{4})\s*[-/.]\s*)?(?<numericMonth>\d{1,2})\s*[-/.]\s*(?<numericDay>\d{1,2})(?!\d)|(?<![\dA-Za-z])(?:(?<chineseMonth>[一二三四五六七八九十]{1,3})月)?(?<chineseDay>初?[一二三四五六七八九十]{1,3})(?:号|日)", RegexOptions.Compiled);
    private static readonly Regex Relative = new(@"今天|明天|后天|大后天", RegexOptions.Compiled);
    // Weekday cargo-ready wording: bare "周一" means the nearest upcoming weekday,
    // while "下周/下个星期" shifts by one ISO week (Monday is the first day).
    private static readonly Regex Weekday = new(
        @"(?<shift>下下|下个|下|本|这)?\s*(?:星期|周|礼拜)\s*(?<dow>[一二三四五六日天1-7])",
        RegexOptions.Compiled);
    private static readonly Regex Before = new(@"(?:货(?:物)?(?:好|齐|备好|备齐)?|备货(?:完成)?|交货|出货|提货|到货|cargo\s*ready|ready)(?:时间|日期)?\s*(?:在|于|是|为|到|[:：]|改成|改为|调整到|提前到|推迟到)?\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex After = new(@"^\s*(?:货(?:物)?(?:才)?(?:好|齐|备好|备齐)|备好|备齐|ready|提货|可(?:以)?(?:提货|交货|出货|出)|能好|好)(?!时间|日期|吗|么|不)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    // "周日可以到上海": the arrival-at-place wording after a weekday is a cargo-ready statement,
    // not a destination-price inquiry. It must not swallow "可以到上海的价格".
    private static readonly Regex ReadyToArrive = new(
        @"^\s*可(?:以)?\s*(?:到|送到|送抵|抵达|运到)\s*[^的\s，,。]{2,4}\s*(?!.*(?:价格|报价|运价|运费))",
        RegexOptions.Compiled);
    private static readonly Regex AfterPickupPlace = new(@"^\s*(?!(?:如果|假如|可能|预计|预估|暂定|是否|能否|可否))(?:(?:在|于|从)\s*)?[\p{IsCJKUnifiedIdeographs}]{2,10}\s*(?:上门)?提货(?!时间|日期|吗|么|不)", RegexOptions.Compiled);
    private static readonly Regex Tentative = new(@"(?:预计|预估|大约|可能|也许|待定|不确定|暂定|约)\s*(?:货(?:在|好)?\s*)?$|^\s*(?:左右|前后|待定|不确定|吗|？|\?)", RegexOptions.Compiled);
    private static readonly Regex MonthQualifier = new(@"(?:本月|这个月|下月|下个月)\s*$", RegexOptions.Compiled);
    private static readonly Regex YearQualifier = new(@"明年\s*$", RegexOptions.Compiled);
    private static readonly Regex Withdrawn = new(@"(?:货好|货齐|备货|交货|出货|提货|货期)(?:时间|日期)?\s*(?:还没|尚未|未|不)?(?:确定|定下来|定|待定|不确定|未知|改期|延后)|(?:货好|货期)(?:时间|日期)?\s*(?:取消|作废)", RegexOptions.Compiled);

    public static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));

    public static bool IsWithdrawn(string message) => Withdrawn.IsMatch(message);

    public static DateOnly? Resolve(string message, DateOnly today)
    {
        var candidates = new List<DateOnly>();
        foreach (Match match in Date.Matches(message))
        {
            if (!IsCargoReadyContext(message, match, out var prefix)) continue;
            if (TryResolveDate(match, prefix, today) is { } date) candidates.Add(date);
        }
        foreach (Match match in Relative.Matches(message))
        {
            if (!IsCargoReadyContext(message, match, out _)) continue;
            candidates.Add(today.AddDays(match.Value switch { "今天" => 0, "明天" => 1, "后天" => 2, _ => 3 }));
        }
        foreach (Match match in Weekday.Matches(message))
        {
            if (!IsCargoReadyContext(message, match, out _)) continue;
            if (ResolveWeekday(match, today) is { } date) candidates.Add(date);
        }
        return candidates.Distinct().Count() == 1 ? candidates[0] : null;
    }

    private static bool IsCargoReadyContext(string message, Match match, out string prefix)
    {
        var before = message[..match.Index];
        var after = message[(match.Index + match.Length)..];
        prefix = before.Length > 24 ? before[^24..] : before;
        var suffix = after.Length > 16 ? after[..16] : after;
        var beforeMatch = Before.Match(prefix);
        var afterMatch = After.IsMatch(suffix) || AfterPickupPlace.IsMatch(suffix) || ReadyToArrive.IsMatch(suffix);
        if (!beforeMatch.Success && !afterMatch) return false;
        if (Tentative.IsMatch(prefix) || Tentative.IsMatch(suffix)) return false;
        // A bare "货" before a date is only sufficient when followed by a ready expression.
        if (beforeMatch.Success && beforeMatch.Value.Trim() is "货" or "货物" && !afterMatch) return false;
        return true;
    }

    private static DateOnly? ResolveWeekday(Match match, DateOnly today)
    {
        var raw = match.Groups["dow"].Value;
        int target;
        if (int.TryParse(raw, out var numeric)) target = numeric;
        else if (raw is "日" or "天") target = 7;
        else target = "一二三四五六七八九".IndexOf(raw, StringComparison.Ordinal) + 1;
        if (target is < 1 or > 7) return null;

        // ISO week: Monday is day 1, Sunday is day 7.
        var isoWeekday = today.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)today.DayOfWeek;
        var monday = today.AddDays(1 - isoWeekday);
        var currentWeek = monday.AddDays(target - 1);
        var shift = match.Groups["shift"].Value;
        if (shift.StartsWith("下下", StringComparison.Ordinal)) return currentWeek.AddDays(14);
        if (shift.StartsWith("下", StringComparison.Ordinal)) return currentWeek.AddDays(7);
        // Bare weekday or "本周/这周": nearest upcoming occurrence, including today.
        return currentWeek < today ? currentWeek.AddDays(7) : currentWeek;
    }

    private static DateOnly? TryResolveDate(Match match, string prefix, DateOnly today)
    {
        var day = match.Groups["day"].Success ? int.Parse(match.Groups["day"].Value, CultureInfo.InvariantCulture)
            : match.Groups["numericDay"].Success ? int.Parse(match.Groups["numericDay"].Value, CultureInfo.InvariantCulture)
            : ChineseNumber(match.Groups["chineseDay"].Value);
        var monthGroup = match.Groups["month"].Success ? match.Groups["month"] : match.Groups["numericMonth"];
        var yearGroup = match.Groups["year"].Success ? match.Groups["year"] : match.Groups["numericYear"];
        var hasMonth = monthGroup.Success || match.Groups["chineseMonth"].Success;
        var month = monthGroup.Success ? int.Parse(monthGroup.Value, CultureInfo.InvariantCulture)
            : match.Groups["chineseMonth"].Success ? ChineseNumber(match.Groups["chineseMonth"].Value) : today.Month;
        var year = yearGroup.Success ? int.Parse(yearGroup.Value, CultureInfo.InvariantCulture) : today.Year;
        if (!hasMonth && !yearGroup.Success && !YearQualifier.IsMatch(prefix) && !MonthQualifier.IsMatch(prefix))
        {
            for (var offset = 0; offset <= 1; offset++)
            {
                var calendarMonth = today.AddMonths(offset);
                if (ParseDate(calendarMonth.Year, calendarMonth.Month, day) is { } candidate
                    && candidate >= today && candidate.DayNumber - today.DayNumber <= 31) return candidate;
            }
            return null;
        }
        if (!yearGroup.Success && YearQualifier.IsMatch(prefix)) year++;
        if (!hasMonth && MonthQualifier.Match(prefix) is { Success: true } qualifier)
        {
            var shifted = today.AddMonths(qualifier.Value.StartsWith("下", StringComparison.Ordinal) ? 1 : 0);
            month = shifted.Month;
            year = shifted.Year;
        }
        var date = ParseDate(year, month, day);
        if (date is null) return null;
        if (!yearGroup.Success && !YearQualifier.IsMatch(prefix) && !MonthQualifier.IsMatch(prefix) && date < today)
        {
            date = ParseDate(year + 1, month, day);
            if (date is null) return null;
        }
        // Do not invent a distant year/month for a short date. Explicit dates can be farther in the future.
        if (date < today || !yearGroup.Success && !YearQualifier.IsMatch(prefix) && !MonthQualifier.IsMatch(prefix)
            && date.Value.DayNumber - today.DayNumber > (hasMonth ? 90 : 31)) return null;
        return date;
    }

    private static DateOnly? ParseDate(int year, int month, int day) =>
        DateOnly.TryParseExact($"{year:D4}-{month:D2}-{day:D2}", "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date) ? date : null;

    private static int ChineseNumber(string text)
    {
        text = text.TrimStart('初');
        const string digits = "一二三四五六七八九";
        var tens = text.IndexOf('十');
        if (tens < 0) return digits.IndexOf(text) + 1;
        var first = tens == 0 ? 1 : digits.IndexOf(text[0]) + 1;
        var ones = tens == text.Length - 1 ? 0 : digits.IndexOf(text[^1]) + 1;
        return first * 10 + ones;
    }
}
