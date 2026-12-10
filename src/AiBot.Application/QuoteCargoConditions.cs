using System.Text.RegularExpressions;
using System.Text.Json;

namespace AiBot.Application;

// A condition is a statement made by this customer for this ticket, not an inferred commodity class.
public sealed record QuoteCargoCondition(string Key, string Label, string Status, string Evidence);

public static class QuoteCargoConditions
{
    private static readonly HashSet<string> LithiumUnNumbers = ["3090", "3091", "3480", "3481"];
    private static readonly Regex UnNumberPattern = new(@"(?<![A-Za-z0-9])UN\s?(?<number>\d{4})(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex LithiumPiPattern = new(@"(?<![A-Za-z0-9])PI\s?(?<number>96[5-9]|970)(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string[] UnNumbers(IReadOnlyList<QuoteCargoCondition> conditions) => conditions
        .Where(x => x.Key == "un_number" && x.Status == "present")
        .SelectMany(x => UnNumberPattern.Matches(x.Evidence).Select(m => m.Groups["number"].Value))
        .Distinct(StringComparer.Ordinal).ToArray();

    public static bool IsRecognizedLithiumUn(string number) => LithiumUnNumbers.Contains(number);
    private sealed record Definition(string Key, string Label, string? CargoType, string Positive, string Negative = "", bool NeedsBaseRateConsent = false);

    private static readonly Definition[] Catalog =
    [
        new("battery", "带电", "带电", @"带电|含电|锂电|电池|充电宝|蓄电池|battery|batteries", @"不带电|无电池|不含电池|没有电池|不含锂电|非带电|without batteries?|no batteries?"),
        // 电子烟本身不直接映射货型：可能含电池（带电）也可能不含（普货），需客户确认后再定。
        new("ecig", "电子烟", null, @"电子烟|电子香烟|电子烟油|e[- ]?cigarette|vape", @"非电子烟|不是电子烟"),
        new("lithium", "锂电细类", "锂电", @"锂(?:离子|金属)?电(?:池)?|lithium(?:[- ]?ion|[- ]?metal)?(?: batteries?| battery)?|充电宝", @"不含锂电|无锂电|没有锂电|不是锂电|非锂电|non[- ]lithium", true),
        new("dangerous", "危险品", "危险品", @"危险品|危品|(?<![A-Za-z])DG(?![A-Za-z])|dangerous goods|hazardous cargo", @"非危险品|不是危险品|无危险品|non[- ]hazardous"),
        new("un_number", "UN 编号", null, @"(?<![A-Za-z0-9])UN\s?\d{4}(?!\d)", "", true),
        new("temperature", "温控", "温控", @"温控|恒温|控温|temperature[- ]controlled", @"不(?:需|要)温控|无需温控|非温控"),
        new("refrigerated", "冷藏", "冷藏", @"冷藏|refrigerated", @"不(?:需|要)冷藏|无需冷藏|非冷藏"),
        new("cold_chain", "冷链/冷冻", null, @"冷链|冷冻|frozen cargo", @"非冷链|无需冷链|不(?:需|要)冷冻", true),
        new("ecommerce", "电商", "电商", @"电商|跨境电商|e[- ]commerce", @"非电商|不是电商"),
        new("general", "普货", "普货", @"普货|普通货物|general cargo", @"非普货|不是普货|不按普货"),
        new("liquid", "液体", null, @"液体|液态|liquid cargo", @"非液体|不是液体|无液体", true),
        new("powder", "粉末", null, @"粉末|粉状|powder cargo", @"非粉末|无粉末|不含粉末", true),
        new("magnetic", "磁性", null, @"磁性|带磁|磁铁|magnetic cargo|magnetized", @"无磁|不带磁|非磁性", true),
        new("chemical", "化工品", null, @"化工品|化学品|chemical cargo", @"非化工品|非化学品|不含化学品", true),
        new("oversized", "超尺寸", null, @"超尺寸|超长|超宽|超高|超重|oversized cargo", @"不超长|不超宽|不超高|不超重|未超尺寸", true),
        new("live", "活体", null, @"活体|活物|活体动物|live animals?", @"非活体|不是活体", true),
        new("fragile", "易碎", null, @"易碎|fragile cargo", @"不易碎|非易碎", true)
    ];

    public static IReadOnlyList<QuoteCargoCondition> Scan(string message)
    {
        var correction = Regex.Matches(message, @"改成|改为|更正为|修改为").LastOrDefault();
        if (correction is { Success: true })
        {
            var revised = message[(correction.Index + correction.Length)..];
            if (Catalog.Any(definition => Regex.IsMatch(revised, definition.Positive, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
                || definition.Negative.Length > 0 && Regex.IsMatch(revised, definition.Negative, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)))
                message = revised;
        }
        var results = new List<QuoteCargoCondition>();
        foreach (var definition in Catalog)
        {
            var interrogative = Regex.IsMatch(message, @"(?:是不是|算不算)\s*(?:" + definition.Positive + @")",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var negative = definition.Negative.Length == 0 || interrogative ? Match.Empty
                : Regex.Match(message, definition.Negative, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var positiveText = definition.Negative.Length == 0 || interrogative ? message
                : Regex.Replace(message, definition.Negative, " ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (definition.Key == "battery")
                positiveText = Regex.Replace(positiveText, @"无锂电|没有锂电|不含锂电|不是锂电|非锂电", " ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var positive = Regex.Match(positiveText, definition.Positive, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var speculative = positive.Success && (interrogative || Regex.IsMatch(positiveText,
                @"(?:是否|是不是|算不算|能否|可能|疑似|不确定|如果|若)\s*(?:是|为|有|含)?\s*(?:" + definition.Positive + @")|(?:" + definition.Positive + @")\s*(?:吗|么|[?？])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
            if (positive.Success && negative.Success)
                results.Add(new(definition.Key, definition.Label, "conflict", message.Trim()[..Math.Min(message.Trim().Length, 120)]));
            else if (speculative)
                results.Add(new(definition.Key, definition.Label, "uncertain", positive.Value));
            else if (positive.Success) results.Add(new(definition.Key, definition.Label, "present", positive.Value));
            else if (negative.Success) results.Add(new(definition.Key, definition.Label, "absent", negative.Value));
        }
        var lithiumUn = UnNumberPattern.Matches(message).Select(x => x.Groups["number"].Value)
            .FirstOrDefault(IsRecognizedLithiumUn);
        var lithiumPi = LithiumPiPattern.Match(message);
        if ((lithiumUn is not null || lithiumPi.Success) && !results.Any(x => x.Key == "lithium"))
        {
            var evidence = lithiumUn is not null ? "UN" + lithiumUn : lithiumPi.Value.ToUpperInvariant();
            results.Add(new("lithium", "锂电细类", "present", evidence));
            if (!results.Any(x => x.Key == "battery"))
                results.Add(new("battery", "带电", "present", evidence));
        }
        return results;
    }

    public static bool IsModelCargoTypeSupported(string evidence, string cargoType) =>
        Catalog.Any(definition => definition.CargoType == cargoType
            && Scan(evidence).Any(condition => condition.Key == definition.Key && condition.Status == "present"));

    public static void Apply(List<QuoteCargoCondition> state, IEnumerable<QuoteCargoCondition> updates)
    {
        foreach (var update in updates)
        {
            state.RemoveAll(existing => existing.Key == update.Key);
            state.Add(update);
            if (update.Key == "battery" && update.Status == "absent")
                state.RemoveAll(existing => existing.Key == "lithium");
        }
    }

    public static IReadOnlyList<QuoteCargoCondition> ParseModelConditions(JsonElement conditions, string customerMessage)
    {
        if (conditions.ValueKind != JsonValueKind.Array) return [];
        var accepted = new List<QuoteCargoCondition>();
        foreach (var item in conditions.EnumerateArray().Take(6))
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("label", out var labelValue) || labelValue.ValueKind != JsonValueKind.String
                || !item.TryGetProperty("status", out var statusValue) || statusValue.ValueKind != JsonValueKind.String
                || !item.TryGetProperty("evidence", out var evidenceValue) || evidenceValue.ValueKind != JsonValueKind.String)
                continue;
            var label = labelValue.GetString()?.Trim() ?? "";
            var status = statusValue.GetString();
            var evidence = evidenceValue.GetString()?.Trim() ?? "";
            if (label.Length is < 2 or > 20 || evidence.Length is < 2 or > 80
                || status is not ("present" or "absent")
                || !customerMessage.Contains(evidence, StringComparison.OrdinalIgnoreCase)
                || !label.Any(char.IsLetter) || !evidence.Any(char.IsLetter)
                || !evidence.Contains(label, StringComparison.OrdinalIgnoreCase)
                || Regex.IsMatch(evidence, @"^\s*[A-Z]{3}\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
                || Scan(evidence).Count > 0
                || status == "absent" && !Regex.IsMatch(evidence, @"不|无|非|没有|无需|取消|without|no\s", RegexOptions.IgnoreCase)
                || status == "present" && Regex.IsMatch(evidence,
                    @"(?:不|无|非|没有|无需|取消)\s*(?:需要|含|带)?\s*" + Regex.Escape(label), RegexOptions.IgnoreCase)
                || status == "present" && Regex.IsMatch(evidence, @"^(?:是否|能否|可以|如果|若|假如)", RegexOptions.IgnoreCase))
                continue;
            accepted.Add(new("other:" + label.ToLowerInvariant(), label, status, evidence));
        }
        return accepted;
    }

    public static string? MappedCargoType(IReadOnlyList<QuoteCargoCondition> conditions)
    {
        var hasLithium = conditions.Any(x => x.Key == "lithium" && x.Status == "present");
        var kinds = conditions.Where(x => x.Status == "present")
            .Where(x => !(hasLithium && x.Key is "battery" or "dangerous"))
            .Join(Catalog, fact => fact.Key, definition => definition.Key, (_, definition) => definition.CargoType)
            .Where(x => x is not null).Distinct(StringComparer.Ordinal).ToArray();
        return kinds.Length == 1 ? kinds[0] : null;
    }

    public static string[] Unrepresentable(IReadOnlyList<QuoteCargoCondition> conditions)
    {
        var active = conditions.Where(x => x.Status == "present").ToArray();
        var hasLithium = active.Any(x => x.Key == "lithium");
        var mapped = active.Where(x => !(hasLithium && x.Key is "battery" or "dangerous"))
            .Join(Catalog, fact => fact.Key, definition => definition.Key,
            (_, definition) => definition.CargoType).Where(x => x is not null).Distinct(StringComparer.Ordinal).ToArray();
        var unsupported = active.Join(Catalog, fact => fact.Key, definition => definition.Key,
            (_, definition) => definition).Where(x => x.NeedsBaseRateConsent).Select(x => x.Label)
            .Concat(active.Where(x => x.Key.StartsWith("other:", StringComparison.Ordinal)).Select(x => x.Label));
        if (mapped.Length > 1) unsupported = unsupported.Concat(["多种货型（" + string.Join("、", mapped) + "）同时存在"]);
        return unsupported.Distinct(StringComparer.Ordinal).ToArray();
    }

    // Section II lithium can be checked against each returned rate's fees_remarks.
    // Other unsupported conditions still require explicit base-rate consent.
    public static string[] UnrepresentableForQuote(IReadOnlyList<QuoteCargoCondition> conditions,
        string lithiumSection)
    {
        var unNumbers = UnNumbers(conditions);
        var verifiedLithiumUn = unNumbers.Length > 0 && unNumbers.All(IsRecognizedLithiumUn);
        return lithiumSection == "II" && conditions.Any(x => x.Key == "lithium" && x.Status == "present")
            ? Unrepresentable(conditions).Where(x => x != "锂电细类"
                && !(x == "UN 编号" && verifiedLithiumUn)
                && !(verifiedLithiumUn && Regex.IsMatch(x, @"^(?:CLASS\s*9|第?9类)$", RegexOptions.IgnoreCase))).ToArray()
            : Unrepresentable(conditions);
    }

    public static string[] NeedClarification(IReadOnlyList<QuoteCargoCondition> conditions) =>
        conditions.Where(x => x.Status is "uncertain" or "conflict")
            .Select(x => x.Label + (x.Status == "conflict" ? "前后矛盾" : "尚未确认"))
            .Distinct(StringComparer.Ordinal).ToArray();

    public static bool IsBaseRateApproval(string message) =>
        Regex.IsMatch(message, @"^\s*(?:确认|同意|好的|可以)?\s*(?:仅|只)查基础(?:参考)?运价\s*[。.!！]?\s*$");
}
