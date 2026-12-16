using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AiBot.Application;

public sealed class QuoteDialogueState
{
    public Dictionary<string, string> Fields { get; set; } = new(StringComparer.Ordinal);
    public List<string> CustomerMessages { get; set; } = [];
    public List<QuoteDestinationRoute> DestinationRoutes { get; set; } = [];
    public string DimensionMessage { get; set; } = "";
    public double? DeclaredVolume { get; set; }
    public bool OriginNeedsConfirmation { get; set; }
    public bool AwaitingTicketChoice { get; set; }
    public bool DestinationConfirmed { get; set; }
    public Guid? PreviousQuoteId { get; set; }
    public string TicketRelation { get; set; } = "";
    public List<QuoteCargoCondition> CargoConditions { get; set; } = [];
    public string LithiumSection { get; set; } = "";
    public string LithiumPi { get; set; } = "";
    public bool BaseRateApproved { get; set; }
    public bool AwaitingEcigChoice { get; set; }
    public bool AwaitingCustomsChoice { get; set; }
    public bool CustomsClarified { get; set; }
    public bool AwaitingImageConfirmation { get; set; }
    public TransitFilterState Transit { get; set; } = new();
    public QuoteRouteOptionsState RouteOptions { get; set; } = new();
    public string CurrencyFilter { get; set; } = "";
    public bool CurrencyNeedsClarification { get; set; }
}

public sealed record QuoteDialogueStep(QuoteDialogueState State, string? Question, IReadOnlyList<Dictionary<string, object>> Calls)
{
    public bool Ready => Question is null && Calls.Count > 0;
}

public static class QuoteDialogue
{
    private static readonly string[] Required = ["destination", "piece", "gross_weight", "volume"];
    private static readonly HashSet<string> TextFields = ["origin", "destination", "cargo_type", "company_code", "server_type", "packing", "customs", "delivery_time"];
    private static readonly HashSet<string> NumericFields = ["piece", "gross_weight", "volume"];
    private static readonly Regex NewTicket = new(@"新询价|另一票|另外一票|重新询价|新的一票", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    public static bool IsExplicitNewTicket(string message) => NewTicket.IsMatch(message);
    private static readonly Regex Dimensions = new(@"尺寸|规格|长\s*\d.{0,20}宽\s*\d|\d\s*[x×*]\s*\d", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex AirportOriginList = new(@"(?<![A-Za-z])(?<list>[A-Za-z]{3}(?:\s*[,，/／、]\s*[A-Za-z]{3}){1,4})\s+to\s+[A-Za-z]{3}(?![A-Za-z])", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PieceEvidence = new(@"件|箱|托|(?<![A-Za-z])" + QuoteInquiryParser.PieceUnitPattern + @"(?![A-Za-z])", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ModelPieceUnit = new(@"(?<![\d.])(?<count>\d{1,9})\s*(?<unit>[A-Za-z][A-Za-z()]{1,20})(?![A-Za-z])", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex StandaloneAirport = new(@"(?<![A-Za-z])(?<code>[A-Z]{3})(?![A-Za-z])", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ConfirmedAirport = new(@"^\s*(?:是|对|确认|没错|就是)\s*(?<code>[A-Za-z]{3})(?![A-Za-z])", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex BareAirportReply = new(@"^\s*(?<code>[A-Za-z]{3})\s*[。.!！]?[\s]*$", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex OnlyDestination = new(@"(?:只要|仅查|仅需|目的地改为|目的地改成|目的地更正为)\s*(?<code>[A-Za-z]{3})(?![A-Za-z])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Affirmative = new(@"^\s*(?:是|对|确认|没错|正确)\s*(?:$|[，,。\s])", RegexOptions.Compiled);
    private static readonly Regex KnownPieceUnit = new(@"^" + QuoteInquiryParser.PieceUnitPattern + "$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly HashSet<string> ModelUnitKinds = ["piece", "package", "carton", "box", "pallet", "bag", "crate", "drum", "roll", "bundle"];
    private static readonly HashSet<string> NonPieceUnits = ["kg", "kgs", "g", "cbm", "m3", "cm", "mm", "m", "pcs", "psc"];
    private static readonly Regex WeightEvidence = new(@"KGS?|公斤|千克", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex VolumeEvidence = new(@"CBM|M3|M³|立方|方", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static bool StartsNewTicket(string message, QuoteDialogueState? existing, IReadOnlyDictionary<string, object>? modelPatch = null)
    {
        if (existing is null || IsExplicitNewTicket(message)) return true;
        var fields = QuoteInquiryParser.Parse(message);
        if (modelPatch is not null)
            foreach (var field in modelPatch) fields.TryAdd(field.Key, field.Value);
        var route = QuoteRouteResolver.Parse(message);
        if (route.Destination is not null) fields["destination"] = route.Destination;
        if (!fields.ContainsKey("destination") && QuoteRouteResolver.InferTrailingDestination(message) is { } inferred)
            fields["destination"] = inferred;
        if (fields.ContainsKey("gross_weight") && fields.ContainsKey("volume")
            && UnknownPieceHints(message).Length == 1 && AirportHints(message).Length == 1) return true;
        return fields.ContainsKey("destination") && fields.ContainsKey("piece") && fields.ContainsKey("gross_weight")
            || fields.ContainsKey("piece") && fields.ContainsKey("gross_weight")
                && (fields.ContainsKey("volume") || Dimensions.IsMatch(message));
    }

    public static Dictionary<string, object> ParseModelPatch(string response, string customerMessage)
    {
        var text = response.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var lineEnd = text.IndexOf('\n'); var closing = text.LastIndexOf("```", StringComparison.Ordinal);
            if (lineEnd < 0 || closing <= lineEnd) throw new JsonException("模型未返回完整 JSON。");
            text = text[(lineEnd + 1)..closing].Trim();
        }
        using var document = JsonDocument.Parse(text);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Object)
            throw new JsonException("模型未返回字段对象。");
        var patch = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var property in fields.EnumerateObject())
        {
            if (!TextFields.Contains(property.Name) && !NumericFields.Contains(property.Name)) continue;
            if (property.Value.ValueKind != JsonValueKind.Object
                || !property.Value.TryGetProperty("value", out var value)
                || !property.Value.TryGetProperty("evidence", out var evidence)
                || evidence.ValueKind != JsonValueKind.String) continue;
            var source = evidence.GetString();
            if (string.IsNullOrWhiteSpace(source) || !customerMessage.Contains(source, StringComparison.OrdinalIgnoreCase)) continue;
            if (TextFields.Contains(property.Name) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
                && (property.Name != "delivery_time" || DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", out var modelDate)
                    && QuoteDeliveryDateResolver.Resolve(customerMessage, QuoteDeliveryDateResolver.Today) == modelDate)
                && (property.Name != "cargo_type" || QuoteCargoConditions.IsModelCargoTypeSupported(source, value.GetString()!.Trim()))
                && (property.Name != "company_code" || AirlineCodeResolver.NormalizeCodes(value.GetString()) is { } modelCodes
                    && modelCodes == AirlineCodeResolver.ParsePositive(source)))
                patch[property.Name] = value.GetString()!.Trim();
            else if (property.Name == "piece" && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var pieces) && pieces > 0
                && ValidPieceEvidence(source, pieces, property.Value)) patch[property.Name] = pieces;
            else if (NumericFields.Contains(property.Name) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
                && double.IsFinite(number) && number > 0 && HasNumber(source)
                && (property.Name == "gross_weight" ? WeightEvidence : VolumeEvidence).IsMatch(source)) patch[property.Name] = number;
        }
        if (document.RootElement.TryGetProperty("conditions", out var conditions))
        {
            var extracted = QuoteCargoConditions.ParseModelConditions(conditions, customerMessage);
            if (extracted.Count > 0) patch["__conditions"] = extracted;
        }
        if (TransitQuoteFilter.ParseModelUpdate(document.RootElement, customerMessage) is { } transit)
            patch["__transit"] = transit;
        if (QuoteRouteOptions.ParseModelUpdate(document.RootElement, customerMessage) is { } routeOptions)
            patch["__route_options"] = routeOptions;
        return patch;
    }

    public static QuoteDialogueStep Apply(QuoteDialogueState state, string message, IReadOnlyDictionary<string, object> modelPatch)
    {
        NormalizeSavedAirports(state);
        if (state.CustomerMessages.Count >= 12 || state.CustomerMessages.Sum(x => x.Length) + message.Length > 12000)
            return new(state, "本票补充信息过长，请重新发送一条完整询价。", []);

        var priorAirportHints = state.Fields.ContainsKey("destination") || state.CustomerMessages.Count == 0
            ? [] : AirportHints(state.CustomerMessages[^1]);
        var hasPriorMessage = state.CustomerMessages.Count > 0;
        state.CustomerMessages.Add(message);
        var routeOptionsUpdated = modelPatch.TryGetValue("__route_options", out var routeOptionsValue)
            && routeOptionsValue is IReadOnlyList<QuoteRouteAlternative>;
        if (routeOptionsUpdated)
        {
            state.RouteOptions.Alternatives = ((IReadOnlyList<QuoteRouteAlternative>)routeOptionsValue!).ToList();
            state.RouteOptions.NeedsClarification = false;
            state.Transit = new();
            state.Fields.Remove("server_type");
        }
        else if (QuoteRouteOptions.MayContainRestrictedAlternatives(message))
        {
            state.RouteOptions.Alternatives.Clear();
            state.RouteOptions.NeedsClarification = true;
        }
        if (!routeOptionsUpdated && modelPatch.TryGetValue("__transit", out var transitValue)
            && transitValue is TransitFilterUpdate transitUpdate)
        {
            TransitQuoteFilter.Apply(state.Transit, transitUpdate);
            state.RouteOptions = new();
        }
        else if (!routeOptionsUpdated && TransitQuoteFilter.MayContainRestriction(message)
            && !(state.DestinationRoutes.Count > 0 && Regex.IsMatch(message,
                @"^\s*(?:只要|仅查|仅需)\s*[A-Za-z]{3}\s*[。.!！]?\s*$", RegexOptions.IgnoreCase)))
            state.Transit.NeedsClarification = true;
        var currencies = QuoteCurrencyPreference.Mentioned(message);
        if (currencies.Count > 1) state.CurrencyNeedsClarification = true;
        else if (currencies.Count == 1)
        {
            state.CurrencyFilter = currencies[0];
            state.CurrencyNeedsClarification = false;
        }
        var conditionUpdates = QuoteCargoConditions.Scan(message).ToList();
        if (modelPatch.TryGetValue("__conditions", out var extra) && extra is IReadOnlyList<QuoteCargoCondition> modelConditions)
            conditionUpdates.AddRange(modelConditions);
        if (conditionUpdates.Count > 0) state.BaseRateApproved = false;
        if (QuoteCargoConditions.IsBaseRateApproval(message)) state.BaseRateApproved = true;
        QuoteCargoConditions.Apply(state.CargoConditions, conditionUpdates);
        ResolveEcigCargoType(state, message);
        if (Regex.IsMatch(message, @"(?:第二部分|第\s*二\s*部分|section\s*ii)", RegexOptions.IgnoreCase))
            state.LithiumSection = "II";
        else if (Regex.IsMatch(message, @"(?:第一部分|第\s*一\s*部分|section\s*i(?!i))", RegexOptions.IgnoreCase))
            state.LithiumSection = "I";
        var piCodes = Regex.Matches(message, @"(?i)(?:\bPI\s*|包装(?:说明|指令)\s*)(9\d{2})(?!\d)")
            .Select(x => x.Groups[1].Value).Distinct(StringComparer.Ordinal).ToArray();
        if (piCodes.Length == 0 && state.CargoConditions.Any(x => x.Key == "lithium" && x.Status == "present")
            && Regex.Match(message.Trim(), @"^(?:PI\s*)?(9\d{2})[。.!！]?\s*$", RegexOptions.IgnoreCase) is { Success: true } barePi)
            piCodes = [barePi.Groups[1].Value];
        if (piCodes.Length == 1) state.LithiumPi = piCodes[0];
        else if (piCodes.Length > 1) state.LithiumPi = "";
        if (Regex.IsMatch(message, @"更正为无电池|不含锂电|无锂电|非锂电|不带锂电"))
        { state.LithiumSection = ""; state.LithiumPi = ""; }
        if (message.Contains("货型不确定", StringComparison.Ordinal)) state.CargoConditions.Clear();
        if (!state.CargoConditions.Any(x => x.Key == "lithium" && x.Status == "present"))
        { state.LithiumSection = ""; state.LithiumPi = ""; }
        var patch = modelPatch.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        foreach (var field in QuoteInquiryParser.Parse(message)) patch[field.Key] = field.Value;
        if (state.DestinationRoutes.Count > 0 && OnlyDestination.Match(message) is { Success: true } onlyDestination)
            patch["destination"] = onlyDestination.Groups["code"].Value.ToUpperInvariant();
        var destinationRoutes = QuoteDestinationRoutes.Parse(message);
        if (destinationRoutes.Count == 0 && QuoteDestinationRoutes.LooksLikeMultipleDestinations(message))
            return new(state, "请确认本票要报价的起运地和目的地对应关系；每条配对航线请分别写出，或明确哪些起运地均可发往哪些目的地。", []);
        if (destinationRoutes.Count > 0)
        {
            state.DestinationRoutes = destinationRoutes.ToList();
            patch["destination"] = destinationRoutes[0].Destination;
            if (destinationRoutes[0].Origin is { } routeOrigins) patch["origin"] = routeOrigins;
        }
        else if (state.DestinationRoutes.Count > 0
            && patch.TryGetValue("destination", out var updatedDestination)
            && updatedDestination is string code
            && (code != state.DestinationRoutes[0].Destination
                || Regex.IsMatch(message, @"(?:只要|仅查|改为|改成|更正为)\s*" + Regex.Escape(code), RegexOptions.IgnoreCase)))
            state.DestinationRoutes.Clear();
        if (AirlineCodeResolver.ParsePositive(message) is { } airlineCodes) patch["company_code"] = airlineCodes;
        if (AirlineCodeResolver.ClearsPreference(message))
        {
            patch.Remove("company_code");
            state.Fields.Remove("company_code");
        }
        if (QuoteInquiryParser.HasAmbiguousGrossWeight(message))
        {
            patch.Remove("gross_weight");
            state.Fields.Remove("gross_weight");
        }
        // Ground the optional MCP date in the current customer's cargo-ready wording, even when the model is unavailable.
        patch.Remove("delivery_time");
        if (QuoteDeliveryDateResolver.IsWithdrawn(message)) state.Fields.Remove("delivery_time");
        if (QuoteDeliveryDateResolver.Resolve(message, QuoteDeliveryDateResolver.Today) is { } deliveryDate)
            patch["delivery_time"] = deliveryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (!patch.ContainsKey("destination") && QuoteRouteResolver.InferTrailingDestination(message) is { } inferred)
            patch["destination"] = inferred;
        if (!patch.ContainsKey("destination") && !state.Fields.ContainsKey("destination") && hasPriorMessage)
        {
            var reply = BareAirportReply.Match(message);
            if (!reply.Success) reply = ConfirmedAirport.Match(message);
            if (reply.Success)
            {
                var code = reply.Groups["code"].Value.ToUpperInvariant();
                if (!QuoteRouteResolver.IsNonAirportToken(code) && !NonPieceUnits.Contains(code.ToLowerInvariant())
                    && !KnownPieceUnit.IsMatch(code)) patch["destination"] = code;
            }
        }
        if (priorAirportHints.Length == 1 && !patch.ContainsKey("destination"))
        {
            var confirmation = ConfirmedAirport.Match(message);
            if (confirmation.Success && confirmation.Groups["code"].Value.Equals(priorAirportHints[0], StringComparison.OrdinalIgnoreCase)
                || Affirmative.IsMatch(message)) patch["destination"] = priorAirportHints[0];
        }
        if (state.OriginNeedsConfirmation && state.Fields.ContainsKey("destination"))
        {
            var reply = BareAirportReply.Match(message);
            if (!reply.Success) reply = ConfirmedAirport.Match(message);
            if (reply.Success)
            {
                var code = reply.Groups["code"].Value.ToUpperInvariant();
                if (!QuoteRouteResolver.IsNonAirportToken(code) && !NonPieceUnits.Contains(code.ToLowerInvariant())
                    && !KnownPieceUnit.IsMatch(code))
                {
                    patch["origin"] = code;
                    if (patch.TryGetValue("destination", out var replyDestination)
                        && replyDestination is string destinationCode && destinationCode.Equals(code, StringComparison.OrdinalIgnoreCase))
                        patch.Remove("destination");
                }
            }
        }
        var route = QuoteRouteResolver.Parse(message);
        if (route.OriginNeedsConfirmation)
        {
            state.Fields.Remove("origin");
            state.OriginNeedsConfirmation = true;
        }
        if (destinationRoutes.Count == 0 && route.Origin is not null && !(patch.TryGetValue("origin", out var modelOrigin)
            && modelOrigin is string { } modelOrigins && modelOrigins.Contains(',')))
            patch["origin"] = route.Origin;
        if (destinationRoutes.Count == 0 && route.Destination is not null) patch["destination"] = route.Destination;
        var airportList = AirportOriginList.Matches(message);
        if (airportList.Count == 1)
            patch["origin"] = string.Join(',', Regex.Split(airportList[0].Groups["list"].Value, @"\s*[,，/／、]\s*")
                .Select(x => x.ToUpperInvariant()).Distinct(StringComparer.Ordinal));
        else if (QuoteRouteResolver.ParseOrigins(message) is { } origins) patch["origin"] = origins;
        else if (!(patch.TryGetValue("origin", out var existingOriginPatch)
            && existingOriginPatch is string { } existingOriginCodes && existingOriginCodes.Contains(',')))
        {
            if (Regex.IsMatch(message, @"(?:深圳|SZX)\s*(?:出|起飞|机场)", RegexOptions.IgnoreCase)) patch["origin"] = "SZX";
            else if (Regex.IsMatch(message, @"(?:广州|CAN)\s*(?:出|起飞|机场)", RegexOptions.IgnoreCase)) patch["origin"] = "CAN";
        }
        if (destinationRoutes.Count == 0 && state.DestinationRoutes.Count > 0
            && patch.TryGetValue("origin", out var updatedOrigin) && updatedOrigin is string newOrigin
            && !newOrigin.Equals(state.Fields.GetValueOrDefault("origin"), StringComparison.OrdinalIgnoreCase))
        {
            var routeOrigins = state.DestinationRoutes.Select(x => x.Origin).Distinct(StringComparer.Ordinal).ToArray();
            if (routeOrigins.Length > 1)
                return new(state, "请确认更正后的每条起运地与目的地对应关系。", []);
            var normalizedOrigin = string.Join(',', Regex.Split(newOrigin, @"\s*[,，/／、]\s*")
                .Select(QuoteRouteResolver.Normalize));
            if (normalizedOrigin.Split(',').All(x => x.Length == 3))
                state.DestinationRoutes = state.DestinationRoutes.Select(x => x with { Origin = normalizedOrigin }).ToList();
        }
        if (Regex.IsMatch(message, @"(?<![A-Za-z])(?:PLTS?|PALLETS?)(?![A-Za-z])|托盘|\d\s*(?:托|拖(?![\p{L}]))", RegexOptions.IgnoreCase)) patch["packing"] = "托盘";
        ResolveCustoms(state, message, patch);
        var clearService = Regex.IsMatch(message, @"不要直飞|不要求直飞|直飞转飞均可");
        var clearCargo = Regex.IsMatch(message, @"不带电|无电池|不要带电|货型不确定");

        foreach (var (name, value) in patch)
        {
            if (TextFields.Contains(name) && value is string text && text.Length is > 0 and <= 256)
            {
                if (name is "origin" or "destination") text = QuoteRouteResolver.Normalize(text) ?? text.ToUpperInvariant();
                if (name == "company_code") text = AirlineCodeResolver.NormalizeCodes(text) ?? "";
                if (name == "delivery_time" && !DateOnly.TryParseExact(text, "yyyy-MM-dd", out _)) continue;
                if (!Allowed(name, text)) continue;
                state.Fields[name] = text;
            }
            else if (name == "piece" && value is int count && count > 0) state.Fields[name] = count.ToString(CultureInfo.InvariantCulture);
            else if (name is "gross_weight" or "volume" && value is double number && double.IsFinite(number) && number > 0)
                state.Fields[name] = number.ToString(CultureInfo.InvariantCulture);
        }
        if (clearService) state.Fields.Remove("server_type");
        // Deterministic fallback: the model may return valid JSON that simply omits server_type.
        // When the message is an unambiguous single-value direct request and no route-choice
        // state exists, fill it from the original text so direct filtering cannot silently vanish.
        if (!clearService && !routeOptionsUpdated && !state.RouteOptions.Active
            && !state.Fields.ContainsKey("server_type")
            && !QuoteRouteOptions.MayContainRestrictedAlternatives(message)
            && QuoteRouteOptions.IsUnambiguousDirect(message))
            state.Fields["server_type"] = "直飞";
        if (!routeOptionsUpdated && (clearService || patch.ContainsKey("server_type"))
            && !QuoteRouteOptions.MayContainRestrictedAlternatives(message)) state.RouteOptions = new();
        if (state.RouteOptions.Active) state.Fields.Remove("server_type");
        if (clearCargo) state.Fields.Remove("cargo_type");
        if (state.CargoConditions.Count > 0)
        {
            state.Fields.Remove("cargo_type");
            if (QuoteCargoConditions.MappedCargoType(state.CargoConditions) is { } cargoType)
                state.Fields["cargo_type"] = cargoType;
        }
        if (state.Fields.ContainsKey("origin")) state.OriginNeedsConfirmation = false;

        if (patch.TryGetValue("volume", out var suppliedVolume) && suppliedVolume is double declared)
            state.DeclaredVolume = declared;
        if (Dimensions.IsMatch(message)) state.DimensionMessage = message;
        string? dimensionClarification = null;
        if (state.DimensionMessage.Length > 0)
        {
            var pieces = state.Fields.TryGetValue("piece", out var pieceText) && int.TryParse(pieceText, out var piece) ? piece : (int?)null;
            var volume = QuoteVolumeResolver.Resolve(state.DimensionMessage, pieces, state.DeclaredVolume, trustedDeclaredVolume: true);
            if (volume.Pieces is { } resolvedPieces) state.Fields["piece"] = resolvedPieces.ToString(CultureInfo.InvariantCulture);
            if (volume.Volume is { } resolvedVolume) state.Fields["volume"] = resolvedVolume.ToString(CultureInfo.InvariantCulture);
            else state.Fields.Remove("volume");
            dimensionClarification = volume.Clarification;
        }

        var destinationHint = !state.Fields.ContainsKey("destination") ? AirportHints(message) : [];
        var unknownPiece = !state.Fields.ContainsKey("piece") ? UnknownPieceHints(message) : [];
        var missing = Required.Where(x => !state.Fields.ContainsKey(x) && !(x == "volume" && dimensionClarification is not null)).Select(x => x switch
        {
            "destination" when destinationHint.Length == 1 => $"目的地是否为 {destinationHint[0]}？",
            "piece" when unknownPiece.Length == 1 => $"{unknownPiece[0]} 中的单位代表什么包装或件数单位？",
            "destination" => "目的地机场", "piece" => "总件数", "gross_weight" => "总毛重（kg）", _ => "总体积（m³）或完整尺寸和各组件数"
        }).ToArray();
        if (missing.Length > 0 || dimensionClarification is not null || state.OriginNeedsConfirmation)
        {
            var questions = missing.Append(dimensionClarification)
                .Append(state.OriginNeedsConfirmation ? "起运地机场三字码" : null).Where(x => x is not null).ToArray();
            return destinationHint.Length == 1 || unknownPiece.Length == 1
                ? new(state, "请确认询价信息：" + string.Join(" ", questions) + " 直接回复确认或补充信息即可。", [])
                : Question(state, string.Join("、", questions));
        }

        var unclearConditions = QuoteCargoConditions.NeedClarification(state.CargoConditions);
        if (unclearConditions.Length > 0)
            return new(state, "请确认本票货物条件：" + string.Join("、", unclearConditions)
                + "。直接回复实际情况即可；确认前不会查询运价。", []);

        // 电子烟：含电与否决定带电/普货两种不同询价，必须先确认，不静默按空货型查价。
        if (state.CargoConditions.Any(x => x.Key == "ecig" && x.Status == "present")
            && !state.Fields.ContainsKey("cargo_type") && !state.BaseRateApproved)
        {
            state.AwaitingEcigChoice = true;
            return new(state, "已识别本票为电子烟。电子烟可能含电池（按带电货询价），也可能不含电池（按普货询价），两者适用运价不同。"
                + "请确认：回复“带电”按含电货查询，回复“不带电”按普货查询；如暂时无法确认，可回复“仅查基础运价”。", []);
        }

        // 跨境电商本身不是报关方式；未明确快件或 9610 时先确认，避免把报关条件静默留空。
        if (state.AwaitingCustomsChoice && !state.BaseRateApproved)
            return new(state, "已识别本票为跨境电商。报关方式会影响适用运价，请确认：回复“9610”按 9610 报关询价，"
                + "回复“快件”按快件询价；如果都不是或暂不按报关方式询价，请直接说明。", []);

        var unNumbers = QuoteCargoConditions.UnNumbers(state.CargoConditions);
        var unverifiedUn = unNumbers.Where(x => !QuoteCargoConditions.IsRecognizedLithiumUn(x)).ToArray();
        if (unverifiedUn.Length > 0 && !state.BaseRateApproved)
            return new(state, (state.LithiumSection.Length > 0 ? $"已记录本票为锂电第{(state.LithiumSection == "II" ? "二" : "一")}部分；" : "")
                + "UN " + string.Join("、UN ", unverifiedUn)
                + " 未能从已核对的锂电 UN 编号对照中确认。请核对运输文件上的 UN 编号及正式运输品名；仅有 CLASS9 不能确定锂电分类。若只需不保证适用性的基础参考价，可回复“仅查基础运价”。", []);

        if (state.CargoConditions.Any(x => x.Key == "lithium" && x.Status == "present")
            && state.LithiumSection.Length == 0 && !state.BaseRateApproved)
        {
            var question = state.LithiumPi.Length > 0
                ? $"已记录本票含锂电，包装指令为 PI{state.LithiumPi}。PI 编号不能单独确定锂电属于第几部分。请确认本票适用第一部分（Section I）还是第二部分（Section II）？可直接回复“第一部分”或“第二部分”。"
                : "已记录本票含锂电。请提供已确认的锂电分类：适用第一部分（Section I）还是第二部分（Section II），以及 PI 包装指令编号？";
            return new(state, question + "如暂时无法确认，可回复“仅查基础运价”；该价格仅供参考，实际承运及适用价格仍需人工确认。", []);
        }
        if (piCodes.Length > 1 && !state.BaseRateApproved)
            return new(state, "本票出现多个 PI 编号，请确认当前这票货物适用的单一编号；若为混装，请分别提供各组货物资料。", []);
        if (state.CargoConditions.Any(x => x.Key == "lithium" && x.Status == "present")
            && state.LithiumSection == "I" && !state.BaseRateApproved)
            return new(state, "已记录本票为第一部分锂电。当前报价备注筛选不能确认该分类的适用价格；如只需基础参考运价，请回复“仅查基础运价”，实际承运需与航线确认。", []);

        var unrepresentable = QuoteCargoConditions.UnrepresentableForQuote(state.CargoConditions, state.LithiumSection);
        if (unrepresentable.Length > 0 && !state.BaseRateApproved)
            return new(state, "已识别本票条件：" + string.Join("、", unrepresentable)
                + "。当前报价接口无法单独筛选这些条件，直接查询不能保证适用价格。若只需要基础参考价，请回复“仅查基础运价”；实际承运和适用价格仍需人工确认。", []);

        if (state.CurrencyNeedsClarification)
            return new(state, "请确认本票需要哪一种报价币种；未确认前不会展示其他币种的价格。", []);
        if (state.RouteOptions.NeedsClarification)
            return new(state, "请确认可接受的航程选项，例如直飞、经哪些机场中转，以及这些选项是任选其一还是必须同时满足；确认前不会展示未筛选的报价。", []);
        if (state.Transit.NeedsClarification)
            return new(state, "请确认本票的中转点限制：哪些机场必须经过，哪些机场不能经过？可直接回复机场三字码及要求。确认前不会返回未筛选的报价。", []);
        if (state.Transit.Include.Count > 0 && state.Fields.GetValueOrDefault("server_type") == "直飞")
            return new(state, "本票同时要求直飞和经过指定中转点，请确认以哪项为准。", []);
        var routeEndpoints = state.DestinationRoutes.Count > 0
            ? state.DestinationRoutes.SelectMany(x => new[] { x.Destination }.Concat(x.Origin?.Split(',') ?? []))
            : new[] { state.Fields["destination"] }.Concat(state.Fields.TryGetValue("origin", out var transitOrigin)
                ? transitOrigin.Split(',') : []);
        if (routeEndpoints.Any(code => state.Transit.Include.Contains(code) || state.Transit.Exclude.Contains(code)))
            return new(state, "中转点不能与本票起运地或目的地相同，请确认实际要限制的中转机场。", []);
        if (state.RouteOptions.Alternatives.Where(x => x.Kind == "transit")
            .SelectMany(x => x.Include.Concat(x.Exclude)).Any(routeEndpoints.Contains))
            return new(state, "中转点不能与本票起运地或目的地相同，请确认实际要限制的中转机场。", []);

        var args = new Dictionary<string, object>();
        foreach (var (name, value) in state.Fields)
        {
            args[name] = name == "piece" ? int.Parse(value, CultureInfo.InvariantCulture)
                : name is "gross_weight" or "volume" ? double.Parse(value, CultureInfo.InvariantCulture) : value;
        }
        args["all_content"] = string.Join("\n", state.CustomerMessages);
        if (state.BaseRateApproved) args["base_rate_only"] = true;
        if (state.LithiumSection.Length > 0 && !state.BaseRateApproved)
            args["cargo_filter"] = new { lithiumSection = state.LithiumSection,
                pi = state.LithiumPi.Length > 0 ? state.LithiumPi : null };
        if (state.Transit.Active)
            args["transit_filter"] = new { include = state.Transit.Include,
                exclude = state.Transit.Exclude, includeMode = state.Transit.IncludeMode };
        if (state.RouteOptions.Active)
            args["route_options"] = state.RouteOptions.Alternatives.Select(x => new
            { kind = x.Kind, include = x.Include, exclude = x.Exclude, includeMode = x.IncludeMode }).ToArray();
        if (state.CurrencyFilter.Length > 0) args["currency_filter"] = state.CurrencyFilter;
        if (state.DestinationRoutes.Count == 0) return new(state, null, [args]);
        var calls = state.DestinationRoutes.Select(route =>
        {
            var call = new Dictionary<string, object>(args, StringComparer.Ordinal)
            { ["destination"] = route.Destination };
            if (route.Origin is { } origin) call["origin"] = origin;
            return call;
        }).ToArray();
        return new(state, null, calls);
    }

    // 电子烟含电池与否决定不同货型：含电按“带电”，不含电按“普货”；锂电只是带电的细类，不单独追问 Section。
    private static readonly Regex EcigPowered = new(
        @"带电|含电|有电|含电池|有电池|带电池|内置电池|可充电|含锂电|有锂电|带锂电|battery|batteries|powered",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex EcigUnpowered = new(
        @"不带电|无电池|不含电池|没有电池|不带电池|非带电|不含锂电|无锂电|普通电子烟|不带电源|without batter|no batter|unpowered",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // 报关方式只接受 API 枚举：快件 / 9610。自然表达映射到枚举，否定、歧义与枚举外值不静默猜填。
    private static readonly Regex CustomsExpress = new(@"快件", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex CustomsCode9610 = new(@"(?<![0-9])9610(?![0-9])", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex CustomsExpressNegated = new(
        @"(?:不|非|取消|不用|无需|不需要|不是|并非)\s*(?:按|走|采用|用)?\s*快件",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex CustomsCode9610Negated = new(
        @"(?:不|非|取消|不用|无需|不需要|不是|并非)\s*(?:按|走|采用|用)?\s*9610",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex CustomsCleared = new(
        @"(?:取消|不用|无需|不需要|不按|不走)\s*(?:报关方式|报关)|报关方式\s*(?:不限|取消|不需要)|不\s*报关",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex CustomsDeclined = new(
        @"都不是|都不|一般贸易|普通报关|按普货报关|不报关|无需报关|不需要报关|暂不|跳过",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex CustomsEcommerceHint = new(
        @"跨境电商|跨境电子商务|电商|e[- ]?commerce",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CustomsAmbiguous = new(
        @"还是|或者|任选|均可|都可以", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static void ResolveCustoms(QuoteDialogueState state, string message, Dictionary<string, object> patch)
    {
        var awaiting = state.AwaitingCustomsChoice;
        var negatedExpress = CustomsExpressNegated.IsMatch(message);
        var negatedCode = CustomsCode9610Negated.IsMatch(message);
        var express = CustomsExpress.IsMatch(message) && !negatedExpress;
        var code9610 = CustomsCode9610.IsMatch(message) && !negatedCode;
        var cleared = CustomsCleared.IsMatch(message)
            || negatedExpress && state.Fields.GetValueOrDefault("customs") == "快件"
            || negatedCode && state.Fields.GetValueOrDefault("customs") == "9610";
        if (cleared && !express && !code9610)
        {
            state.Fields.Remove("customs");
            state.AwaitingCustomsChoice = false;
            state.CustomsClarified = true;
            return;
        }
        if (express && code9610)
        {
            if (CustomsAmbiguous.IsMatch(message)) { state.AwaitingCustomsChoice = true; return; }
            patch["customs"] = CustomsExpress.Match(message).Index > CustomsCode9610.Match(message).Index
                ? "快件" : "9610";
            state.AwaitingCustomsChoice = false;
            state.CustomsClarified = true;
            return;
        }
        if (express || code9610)
        {
            patch["customs"] = express ? "快件" : "9610";
            state.AwaitingCustomsChoice = false;
            state.CustomsClarified = true;
            return;
        }
        if (awaiting && CustomsDeclined.IsMatch(message))
        {
            state.AwaitingCustomsChoice = false;
            state.CustomsClarified = true;
            return;
        }
        if (!state.CustomsClarified && !state.Fields.ContainsKey("customs") && CustomsEcommerceHint.IsMatch(message))
            state.AwaitingCustomsChoice = true;
    }

    private static void ResolveEcigCargoType(QuoteDialogueState state, string message)
    {
        var ecig = state.CargoConditions.FirstOrDefault(x => x.Key == "ecig" && x.Status == "present");
        if (ecig is null) return;
        // 客户确认“不带电/普货”：把电子烟条件替换成明确的普货货型。
        if (EcigUnpowered.IsMatch(message))
        {
            state.CargoConditions.RemoveAll(x => x.Key == "ecig");
            // 走 general 条件让后续 MappedCargoType 统一映射为“普货”，避免被 Remove("cargo_type") 抹掉。
            state.CargoConditions.RemoveAll(x => x.Key == "general");
            state.CargoConditions.Add(new("general", "普货", "present", ecig.Evidence));
            state.Fields.Remove("cargo_type");
            state.AwaitingEcigChoice = false;
            return;
        }
        // 客户确认“含电/带电”：按带电处理；锂电属带电细类，不进入锂电 Section 追问。
        if (state.AwaitingEcigChoice && EcigPowered.IsMatch(message))
        {
            state.CargoConditions.RemoveAll(x => x.Key == "ecig");
            state.CargoConditions.RemoveAll(x => x.Key == "battery");
            state.CargoConditions.Add(new("battery", "带电", "present", ecig.Evidence));
            state.AwaitingEcigChoice = false;
        }
    }

    private static QuoteDialogueStep Question(QuoteDialogueState state, string missing) =>
        new(state, "请补充或确认询价信息：" + missing + "。直接回复缺少的信息即可。", []);

    private static void NormalizeSavedAirports(QuoteDialogueState state)
    {
        if (state.Fields.TryGetValue("destination", out var destination))
        {
            if (QuoteRouteResolver.Normalize(destination) is { } code) state.Fields["destination"] = code;
            else state.Fields.Remove("destination");
        }
        if (state.Fields.TryGetValue("origin", out var origin))
        {
            var parts = Regex.Split(origin, @"\s*[,，/／、]\s*").Where(x => x.Length > 0).ToArray();
            var codes = parts.Select(QuoteRouteResolver.Normalize).ToArray();
            if (codes.Length > 0 && codes.All(x => x is not null))
            {
                state.Fields["origin"] = string.Join(',', codes.Distinct(StringComparer.Ordinal));
                state.OriginNeedsConfirmation = false;
            }
            else
            {
                state.Fields.Remove("origin");
                state.OriginNeedsConfirmation = true;
            }
        }
    }

    private static bool HasNumber(string text) => text.Any(char.IsDigit)
        || text.Any(c => "零一二三四五六七八九十两半".Contains(c));

    private static string[] AirportHints(string message) => StandaloneAirport.Matches(message).Cast<Match>()
        .Select(x => x.Groups["code"].Value).Where(x => !NonPieceUnits.Contains(x.ToLowerInvariant())
            && !KnownPieceUnit.IsMatch(x)).Distinct(StringComparer.Ordinal).ToArray();

    private static string[] UnknownPieceHints(string message) => ModelPieceUnit.Matches(message).Cast<Match>()
        .Where(x => !QuoteInquiryParser.IsDimensionCoordinate(message, x.Index)
            && !NonPieceUnits.Contains(x.Groups["unit"].Value.ToLowerInvariant())
            && !KnownPieceUnit.IsMatch(x.Groups["unit"].Value)
            && !x.Groups["unit"].Value.Equals(QuoteRouteResolver.InferTrailingDestination(message), StringComparison.OrdinalIgnoreCase))
        .Select(x => x.Value)
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static bool ValidPieceEvidence(string source, int pieces, JsonElement field)
    {
        var parsed = QuoteInquiryParser.Parse(source);
        if (parsed.TryGetValue("piece", out var count) && count is int known && known == pieces) return true;
        if (!source.Any(char.IsDigit)) return HasNumber(source) && PieceEvidence.IsMatch(source);
        if (!field.TryGetProperty("unit_kind", out var kind) || kind.ValueKind != JsonValueKind.String
            || !ModelUnitKinds.Contains(kind.GetString()!.Trim().ToLowerInvariant())) return false;
        var candidates = ModelPieceUnit.Matches(source).Cast<Match>()
            .Where(match => !QuoteInquiryParser.IsDimensionCoordinate(source, match.Index)
                && !NonPieceUnits.Contains(match.Groups["unit"].Value.ToLowerInvariant()))
            .Select(match => int.TryParse(match.Groups["count"].Value, out var count) ? count : 0)
            .Distinct().ToArray();
        if (candidates.Length > 0) return candidates.Length == 1 && candidates[0] == pieces;
        var numbers = Regex.Matches(source, @"(?<![\d.])\d{1,9}(?![\d.])").Cast<Match>()
            .Select(match => int.TryParse(match.Value, out var count) ? count : 0).Distinct().ToArray();
        return numbers.Length == 1 && numbers[0] == pieces && PieceEvidence.IsMatch(source)
            && !WeightEvidence.IsMatch(source) && !VolumeEvidence.IsMatch(source);
    }

    private static bool Allowed(string name, string value) => name switch
    {
        "cargo_type" => value is "普货" or "带电" or "锂电" or "温控" or "电商" or "冷藏" or "危险品",
        "server_type" => value is "转飞" or "直飞",
        "packing" => value is "托盘" or "卡板" or "超高托盘" or "桶" or "卷" or "袋" or "纸箱" or "木箱" or "框箱" or "捆包" or "散货",
        "customs" => value is "快件" or "9610",
        "origin" => value.Split(',').All(x => x.Length == 3 && x.All(char.IsAsciiLetter)),
        "destination" => value.Length == 3 && value.All(char.IsAsciiLetter),
        "company_code" => AirlineCodeResolver.NormalizeCodes(value) == value,
        _ => true
    };
}
