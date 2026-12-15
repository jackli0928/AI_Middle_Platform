using System.Globalization;
using System.Text.RegularExpressions;
using AiBot.Domain;

namespace AiBot.Application;

public static partial class BookingInstructionRules
{
    public static MailAnalysis Enrich(MailAnalysis analysis, string subject, DateOnly? mailDate, bool categoryLocked = false)
    {
        var freshSubject = !ReplySubject().IsMatch(subject);
        if (!categoryLocked && analysis.Category == "review" && freshSubject && TemplateIntent().IsMatch(subject) && !NonBookingIntent().IsMatch(subject) &&
            (TemplateRoute().IsMatch(subject) || CompactCargo().IsMatch(subject)))
            analysis = analysis with { Category = "request" };
        if (analysis.Category != "request") return analysis;
        var fields = analysis.Fields.ToDictionary(field => field.Key);
        foreach (var definition in MailFieldCatalog.Fields)
            fields.TryAdd(definition.Key, new MailField(definition.Key, definition.Label, []));
        List<MailCandidate> handling = [];
        void Add(string key, string value, string source, string quote)
        {
            var field = fields[key];
            var candidates = field.Candidates.Select(candidate =>
                candidate with { Value = CanonicalValue(key, candidate.Value) }).ToArray();
            value = CanonicalValue(key, value);
            if (candidates.Length < 8 && !candidates.Any(candidate => Equivalent(key, candidate.Value, value)))
                candidates = candidates.Append(new MailCandidate(value, source, quote)).ToArray();
            fields[key] = field with { Candidates = candidates };
        }

        void Read(string text, string source)
        {
            foreach (var line in text.Split('\n').Select(x => x.Trim()).Where(x => x.Length is > 0 and <= 1600))
            {
                foreach (Match flight in BookedRoute().Matches(line))
                {
                    var route = AirportCode().Matches(flight.Groups["route"].Value).Select(code => code.Value.ToUpperInvariant()).ToArray();
                    Add("origin", route[0], source, flight.Value);
                    Add("destination", route[^1], source, flight.Value);
                    if (route.Length == 3) Add("transit", route[1], source, flight.Value);
                    Add("carrier", flight.Groups["carrier"].Value.ToUpperInvariant(), source, flight.Value);
                    if (mailDate is { } anchor && int.TryParse(flight.Groups["day"].Value, out var day) && day is >= 1 and <= 31)
                    {
                        // A day-only BY carrier/day describes the next matching day, within an ordinary booking window.
                        for (var offset = 0; offset <= 21 && anchor.DayNumber + offset <= DateOnly.MaxValue.DayNumber; offset++)
                            if (anchor.AddDays(offset) is var date && date.Day == day)
                            {
                                Add("etd", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), source, flight.Value);
                                break;
                            }
                    }
                }
                foreach (Match plan in CarrierPlan().Matches(line))
                {
                    Add("carrier", plan.Groups["carrier"].Value.ToUpperInvariant(), source, plan.Value);
                    if (plan.Groups["other"].Success)
                        Add("carrier", plan.Groups["other"].Value.ToUpperInvariant(), source, plan.Value);
                }
                var alternative = AlternativeDestination().Match(line);
                if (source == "主题" && alternative.Success)
                {
                    Add("origin", alternative.Groups["origin"].Value.ToUpperInvariant(), source, alternative.Value);
                    Add("destination", alternative.Groups["first"].Value.ToUpperInvariant(), source, alternative.Value);
                    Add("destination", alternative.Groups["second"].Value.ToUpperInvariant(), source, alternative.Value);
                }
                if (source == "主题" && TemplateRoute().IsMatch(line))
                    foreach (Match party in CompactParty().Matches(line))
                        Add(party.Groups["role"].Value.Equals("S", StringComparison.OrdinalIgnoreCase) ?
                            "document_shipper" : "document_consignee", party.Groups["name"].Value.Trim(), source, party.Value.Trim());

                foreach (Match reference in InternalReference().Matches(line))
                    Add("internal_reference", reference.Groups["id"].Value.ToUpperInvariant(), source, reference.Value);
                var dispatch = Dispatch().Match(line);
                if (dispatch.Success) Add("carrier", dispatch.Groups["carrier"].Value.ToUpperInvariant(), source, dispatch.Value);
                var booking = PrepaidCustomer().Match(line);
                if (booking.Success && fields["customer"].Candidates.Count == 0 && !fields["customer"].HasConflict)
                    Add("customer", booking.Groups["customer"].Value.Trim(), source, booking.Value);
                if (line.Contains("直客预付货", StringComparison.Ordinal)) Add("freight_payment", "预付", source, "直客预付货");

                foreach (Match terms in Trade().Matches(line))
                    Add("trade", terms.Groups["code"].Value.ToUpperInvariant(), source, terms.Value);
                foreach (Match flightDate in FlightDate().Matches(line))
                    if (ResolveDate(flightDate, mailDate) is { } date)
                        Add("etd", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), source, flightDate.Value);
                var handover = Handover().Match(line);
                if (handover.Success)
                {
                    var when = ResolveDate(handover, mailDate)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    Add("cargo_handover", when is null ? handover.Value : $"{when} {handover.Groups["place"].Value.Trim()}", source, handover.Value);
                }

                foreach (Match cargo in CompactCargo().Matches(line).Concat(LabelledCargo().Matches(line)).Concat(CargoLine().Matches(line)))
                {
                    Add("gross", cargo.Groups["gross"].Value, source, cargo.Value);
                    Add("volume", cargo.Groups["volume"].Value, source, cargo.Value);
                    Add("pieces", cargo.Groups["pieces"].Value, source, cargo.Value);
                    var packing = cargo.Groups["packing"].Value;
                    if (packing is not ("" or "件") && !packing.StartsWith("PCS", StringComparison.OrdinalIgnoreCase))
                        Add("packaging", packing.ToUpperInvariant(), source, cargo.Value);
                    if (cargo.Groups["dimensions"].Success)
                        Add("dimensions", cargo.Groups["dimensions"].Value, source, cargo.Value);
                }
                var price = SellRate().Match(line);
                if (price.Success)
                {
                    Add("sell_rate", price.Groups["price"].Value, source, price.Value);
                    if (fields["quoted_freight"].Candidates.Count == 0)
                        Add("quoted_freight", price.Value, source, price.Value);
                }
                if (Regex.IsMatch(line, @"^卖价\s*[:：]"))
                {
                    var rates = Regex.Matches(line, @"(?<![\d.])(?<price>\d+(?:\.\d+)?)\s*/\s*(?:KGS?|K|公斤)(?![A-Z])", RegexOptions.IgnoreCase);
                    if (rates.Count == 1)
                    {
                        Add("sell_rate", rates[0].Groups["price"].Value, source, line);
                        if (fields["quoted_freight"].Candidates.Count == 0) Add("quoted_freight", line, source, line);
                    }
                }
                foreach (Match instruction in Handling().Matches(line))
                    if (handling.Count < 12 && !handling.Any(candidate => candidate.Value == instruction.Value))
                        handling.Add(new(instruction.Value, source, instruction.Value));
            }
        }

        Read(CurrentText().Split(analysis.Body, 2)[0], "正文");
        if (freshSubject) Read(subject, "主题");
        if (handling.Count > 0 && fields["handling"].Candidates.Count == 0 && !fields["handling"].HasConflict)
            Add("handling", string.Join("；", handling.Select(x => x.Value)), "操作要求",
                string.Join("；", handling.Select(x => $"{x.Source}：{x.Evidence}")));

        // Derived values should not present disputed weights or dimensions as settled.
        if (fields["gross"].HasConflict || fields["volume"].HasConflict)
            foreach (var key in new[] { "volume_weight", "customer_weight", "cost_weight" })
            {
                if (key == "volume_weight" && !fields["volume"].HasConflict) continue;
                var field = fields[key];
                fields[key] = field with { Candidates = field.Candidates.Where(candidate =>
                    !candidate.Source.Contains("自动计算", StringComparison.Ordinal) &&
                    !candidate.Evidence.Contains("自动计算", StringComparison.Ordinal)).ToArray() };
            }
        return analysis with { Fields = fields.Values.ToArray() };
    }

    internal static bool Equivalent(string key, string left, string right) =>
        left.Equals(right, StringComparison.OrdinalIgnoreCase) ||
        key == "packaging" && PackagingKind(left) == PackagingKind(right) ||
        key == "dimensions" && NormalizeDimensions(left) == NormalizeDimensions(right) ||
        (key is "pieces" or "gross" or "volume" or "sell_rate") &&
        decimal.TryParse(left, NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var a) &&
        decimal.TryParse(right, NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var b) && a == b;

    internal static string CanonicalValue(string key, string value)
    {
        if (key == "trade" && TradeCode().Matches(value) is { Count: 1 } terms)
            return terms[0].Value.ToUpperInvariant();
        if (key == "sell_rate" && RateValue().Match(value) is { Success: true } price)
            return price.Groups["price"].Value;
        if (key == "dimensions" && DimensionValue().Matches(value) is { Count: 1 } measured)
            return NormalizeDimensions(measured[0].Value);
        if (key is "origin" or "destination" or "transit" && !AlternativeDestination().IsMatch(value) &&
            TemplateRoute().Matches(value) is { Count: 1 } routes)
        {
            var stops = AirportCode().Matches(routes[0].Value).Select(airport => airport.Value.ToUpperInvariant()).ToArray();
            if (key == "origin") return stops[0];
            if (key == "destination") return stops[^1];
            if (stops.Length == 3) return stops[1];
        }
        return value;
    }

    private static string PackagingKind(string value) => value.Trim().ToUpperInvariant() switch
    {
        "CTN" or "CTNS" or "箱" or "纸箱" => "CTN",
        "PLT" or "PLTS" or "托" or "托盘" => "PLT",
        "PKG" or "PKGS" or "件" => "PKG",
        var other => other
    };

    private static string NormalizeDimensions(string value) => string.Concat(value
        .ToUpperInvariant().Replace('×', '*').Replace('X', '*').Where(c => !char.IsWhiteSpace(c)));

    private static DateOnly? ResolveDate(Match match, DateOnly? mailDate)
    {
        if (mailDate is not { } anchor || !int.TryParse(match.Groups["month"].Value, out var month) ||
            !int.TryParse(match.Groups["day"].Value, out var day) || month is < 1 or > 12) return null;
        return new[] { anchor.Year - 1, anchor.Year, anchor.Year + 1 }.Where(year =>
                year is >= 1 and <= 9999 && day >= 1 && day <= DateTime.DaysInMonth(year, month))
            .Select(year => (DateOnly?)new DateOnly(year, month, day))
            .OrderBy(candidate => Math.Abs(candidate!.Value.DayNumber - anchor.DayNumber)).FirstOrDefault();
    }

    private const string Terms = "EXW|FCA|FAS|FOB|CFR|CIF|CPT|CIP|DAP|DPU|DDP|DAT|DDU";
    private const string MonthDay = @"(?<![\d./])(?<month>\d{1,2})\s*[月./]\s*(?<day>\d{1,2})\s*(?:日|号)?";
    [GeneratedRegex(@"(?im)^(?:--完\s*$|>\s*|-----\s*(?:Original Message|原始邮件)|On .{1,200}wrote:|发件人[:：].*\n\s*(?:发送时间|日期)[:：])")]
    private static partial Regex CurrentText();
    [GeneratedRegex(@"^\s*(?:RE|FW|FWD|回复|转发)\s*[:：]", RegexOptions.IgnoreCase)]
    private static partial Regex ReplySubject();
    [GeneratedRegex(@"(?:预订|订|定|安排)\s*(?:自己\s*)?(?<carrier>[A-Z][A-Z0-9]|[0-9][A-Z])\s*(?:直飞|转飞)\s*[A-Z]{3}\s*[-–→]\s*[A-Z]{3}", RegexOptions.IgnoreCase)]
    private static partial Regex Dispatch();
    [GeneratedRegex(@"直客预付货[，,]\s*(?<customer>[\p{IsCJKUnifiedIdeographs}A-Za-z0-9（）() ·]{2,40})[，,]\s*(?:定|订|安排)")]
    private static partial Regex PrepaidCustomer();
    [GeneratedRegex(@"(?:贸易条款|条款)\s*[:：]?\s*(?<code>"+Terms+@")(?![A-Z])", RegexOptions.IgnoreCase)]
    private static partial Regex Trade();
    [GeneratedRegex(@"(?<![A-Z])(?:"+Terms+@")(?![A-Z])", RegexOptions.IgnoreCase)]
    private static partial Regex TradeCode();
    [GeneratedRegex(MonthDay + @"\s*(?:的\s*)?航班")]
    private static partial Regex FlightDate();
    [GeneratedRegex(@"预计\s*" + MonthDay + @"\s*(?<place>交[^,，。；;!\r\n]{1,24})")]
    private static partial Regex Handover();
    [GeneratedRegex(@"(?<![\d.])(?<gross>\d+(?:\.\d+)?)\s*(?:kgs?|公斤|千克)\s+(?<volume>\d+(?:\.\d+)?)\s*(?:cbm|m³|立方米)\s+(?<pieces>\d+)\s*(?<packing>箱|桶|袋|托|件)", RegexOptions.IgnoreCase)]
    private static partial Regex CargoLine();
    [GeneratedRegex(@"卖价\s*(?:\+?\d+(?:\.\d+)?\s*kg\s*)?[:：]?\s*(?<price>\d+(?:\.\d+)?)\s*/\s*(?:kg|公斤)(?![A-Z])", RegexOptions.IgnoreCase)]
    private static partial Regex SellRate();
    [GeneratedRegex(@"(?:需要|务必|请)\s*[^，,。；;：:！!\r\n]{0,20}?(?:倒车|倒货|缠膜|贴唛(?:\s*\+\s*拍照)?|发入仓图|确认鉴定\s*\+\s*报关资料)|(?:不能|禁止)打托")]
    private static partial Regex Handling();
    private const string AirRoute = @"(?<![A-Z0-9])[A-Z]{3}(?:\s*(?:[-–→]|TO)\s*[A-Z]{3}){1,3}(?![A-Z0-9])";
    private const string CarrierCode = @"(?:[A-Z][A-Z0-9]|[0-9][A-Z])";
    private const string DecimalValue = @"\d+(?:\.\d+)?";
    private const string Delimiter = @"(?:\s*(?:[,，/_–-])\s*|\s+)";
    [GeneratedRegex(@"出货指令|出口指令|交接指令|客服订舱|新订舱|新托书|订舱申请|booking\s+request", RegexOptions.IgnoreCase)]
    private static partial Regex TemplateIntent();
    [GeneratedRegex(@"订舱确认|舱位确认|航班变更|取消订舱|booking\s+confirm", RegexOptions.IgnoreCase)]
    private static partial Regex NonBookingIntent();
    [GeneratedRegex(AirRoute, RegexOptions.IgnoreCase)]
    private static partial Regex TemplateRoute();
    [GeneratedRegex(@"(?<route>" + AirRoute + @")\s+(?:BY|VIA)\s+(?<carrier>" + CarrierCode + @")(?![A-Z0-9])(?:\s*/\s*(?<day>\d{1,2})(?![\d+接]))?", RegexOptions.IgnoreCase)]
    private static partial Regex BookedRoute();
    [GeneratedRegex(@"(?:请订|订|定|安排)\s*(?:[\u3400-\u9fff]{1,6}\s*)?(?<carrier>" + CarrierCode + @")(?![A-Z0-9])(?:\s*[+/]\s*(?<other>" + CarrierCode + @")(?![A-Z0-9])|(?=\s*(?:/|" + Terms + @")?\s*" + AirRoute + @")|\s*(?=直飞|转飞))", RegexOptions.IgnoreCase)]
    private static partial Regex CarrierPlan();
    [GeneratedRegex(@"(?<![A-Z0-9])(?<origin>[A-Z]{3})\s*[-–→]\s*(?<first>[A-Z]{3})\s*/\s*(?<second>[A-Z]{3})(?![A-Z0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex AlternativeDestination();
    [GeneratedRegex(@"[A-Z]{3}", RegexOptions.IgnoreCase)]
    private static partial Regex AirportCode();
    [GeneratedRegex(@"(?<![\w])(?<role>S|C)\s*[/：:]\s*(?<name>[^/|，,;；\r\n]{2,65}?)(?=\s+[A-Z]\s*[/：:]|[/|，,;；]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex CompactParty();
    [GeneratedRegex(@"(?:业务编号|内部业务编号|出货指令\s*编码)\s*[:：]?\s*(?<id>(?=[A-Z0-9-]*\d)[A-Z][A-Z0-9-]{4,30})(?![A-Z0-9-])", RegexOptions.IgnoreCase)]
    private static partial Regex InternalReference();
    [GeneratedRegex(@"(?<![\d.])(?<pieces>\d+)\s*(?<packing>CTNS?|PCS?|PLTS?|PKGS?|箱|桶|托|袋|件)" + Delimiter +
        @"(?:(?<dimensions>" + DecimalValue + @"\s*[*x×]\s*" + DecimalValue + @"\s*[*x×]\s*" + DecimalValue +
        @"\s*(?:cm|mm))" + Delimiter + @")?(?:GW\s*[:：]?\s*)?(?<gross>" + DecimalValue + @")\s*(?:KGS?|公斤|千克)" +
        Delimiter + @"(?<volume>" + DecimalValue + @")\s*(?:CBM|M3|M³|立方米)", RegexOptions.IgnoreCase)]
    private static partial Regex CompactCargo();
    [GeneratedRegex(@"件数\s*[:：]?\s*(?<pieces>\d+)\s*(?:件\s*)?(?:重量|毛重)\s*[:：]?\s*(?<gross>" + DecimalValue +
        @")\s*(?:KGS?\s*)?体积\s*[:：]?\s*(?<volume>" + DecimalValue + @")(?:\s*CBM)?", RegexOptions.IgnoreCase)]
    private static partial Regex LabelledCargo();
    [GeneratedRegex(@"^\s*(?<price>" + DecimalValue + @")\s*/\s*(?:kg|公斤)(?![A-Z])", RegexOptions.IgnoreCase)]
    private static partial Regex RateValue();
    [GeneratedRegex(DecimalValue + @"\s*[*x×]\s*" + DecimalValue + @"\s*[*x×]\s*" + DecimalValue +
        @"\s*(?:cm|mm)", RegexOptions.IgnoreCase)]
    private static partial Regex DimensionValue();
}
