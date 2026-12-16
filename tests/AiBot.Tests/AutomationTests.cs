using System.Net;
using System.Text;
using System.Text.Json;
using AiBot.Application;
using AiBot.Domain;
using AiBot.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;

namespace AiBot.Tests;

internal static class AutomationTests
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        var sizeRule = new AirlineSizeRule();
        sizeRule.Update("qr", "b777f", "", "", "", "主舱门", "door", null, 372, 315, null,
            false, "https://www.qrcargo.com/s/network-and-fleet/fleet-cargo", "舱门参考", null, null, false, true);
        check(sizeRule.AirlineCode == "QR" && sizeRule.AircraftType == "B777F"
            && sizeRule.LimitType == "door" && !sizeRule.Verified && sizeRule.MaxHeightCm == 315,
            "航司尺寸规则规范化范围与舱门参考资料");
        var genericPlate = new AirlineSizeRule();
        genericPlate.Update("", "B-777F", "", "", "", "Q4", "uld", 244, 318, 290, null,
            false, "", "板尺寸表", null, null, true, true, "freighter");
        var qrFreighterDoor = new AirlineSizeRule();
        qrFreighterDoor.Update("QR", "B777F", "", "", "", "主舱门", "door", null, 372, 315, null,
            false, "", "舱门资料", null, null, true, true, "freighter");
        var czPassengerDoor = new AirlineSizeRule();
        czPassengerDoor.Update("CZ", "B777-300ER", "", "", "", "前下舱门", "door", null, 269, 170, null,
            false, "", "舱门资料", null, null, true, true, "widebody_passenger");
        var familyPlate = new AirlineSizeRule();
        familyPlate.Update("", "A330", "", "", "", "PMC", "uld", 318, 244, 239, null,
            false, "", "板尺寸表", null, null, true, true, "widebody_passenger");
        var czA330Door = new AirlineSizeRule();
        czA330Door.Update("CZ", "A330-300", "", "", "", "前下舱门", "door", null, 270, 170, null,
            false, "", "舱门资料", null, null, true, true, "widebody_passenger");
        var merged = AirlineAircraftSizeRuleSet.Build([genericPlate, familyPlate, qrFreighterDoor, czPassengerDoor, czA330Door]);
        check(merged.Count == 3 && merged.Single(x => x.AirlineCode == "QR").GenericUldReferences
                .Single().Id == genericPlate.Id
            && merged.Single(x => x.AirlineCode == "QR").AirlineRules.Single().Id == qrFreighterDoor.Id
            && merged.Single(x => x.AircraftType == "B777-300ER").GenericUldReferences.Count == 0
            && merged.Single(x => x.AircraftType == "A330-300").GenericUldReferences.Single().Id == familyPlate.Id
            && genericPlate.AirlineCode == "" && familyPlate.AirlineCode == ""
            && AirlineAircraftSizeRuleSet.NormalizeAircraftType("B-777F") == "B777F"
            && AirlineAircraftSizeRuleSet.IsGenericReferenceFor("A330", "A330-300")
            && AirlineAircraftSizeRuleSet.IsGenericReferenceFor("B-777F", "B777")
            && !AirlineAircraftSizeRuleSet.IsGenericReferenceFor("B737-800F", "B737-300F")
            && !AirlineAircraftSizeRuleSet.IsGenericReferenceFor("A330-300", "A330-200"),
            "航司机型聚合保留原始来源，通用板型按同机型或同系列关联且不混淆客货机");
        var plateLoad = new AirlineSizeRule();
        plateLoad.Update("NH", "B787-800", "", "", "", "板型限重", "plate_load",
            null, null, null, null, false, "", "PMC限重5T；须核对配载条件", null, null,
            false, true, "widebody_passenger");
        var plateWeightAsPiece = false;
        try { plateLoad.Update("NH", "B787-800", "", "", "", "板型限重", "plate_load",
            null, null, null, 5000, false, "", "PMC限重5T", null, null, false, true,
            "widebody_passenger"); }
        catch (ArgumentException) { plateWeightAsPiece = true; }
        check(plateLoad.LimitType == "plate_load" && plateLoad.MaxPieceKg is null && plateWeightAsPiece,
            "航司板型总重资料保留原文，禁止误存为单件重量上限");
        var invalidSizeRule = false;
        try { sizeRule.Update("QR", "B777F", "", "", "", "主舱门", "loadable", null, null, null, null,
            false, "javascript:alert(1)", "", null, null, true, true); }
        catch (ArgumentException) { invalidSizeRule = true; }
        check(invalidSizeRule, "航司尺寸规则拒绝没有数值的装载上限");
        check(AirlineCodeResolver.ParsePositive("只看国航、南航") == "CA,CZ"
            && AirlineCodeResolver.ParsePositive("只看 QR/TK 报价") == "QR,TK"
            && AirlineCodeResolver.ParsePositive("不走国航，改走南航") == "CZ"
            && AirlineCodeResolver.ParsePositive("航司 AA/BA") == "AA,BA"
            && AirlineCodeResolver.ParsePositive("LAX 2件80kg 0.3cbm") is null
            && AirlineCodeResolver.ParsePositive("是否可以走国航？") is null
            && AirlineCodeResolver.NormalizeCodes(" ca, CZ,ca ") == "CA,CZ"
            && AirlineCodeResolver.NormalizeCodes("CA,,CZ") is null,
            "航司中文名及二字码提取、否定与参数校验");
        var modelAirline = QuoteDialogue.ParseModelPatch(
            "{\"fields\":{\"company_code\":{\"value\":\"CA,CZ\",\"evidence\":\"国航、南航\"}}}", "国航、南航");
        var inventedAirline = QuoteDialogue.ParseModelPatch(
            "{\"fields\":{\"company_code\":{\"value\":\"QR\",\"evidence\":\"国航\"}}}", "国航");
        check((string)modelAirline["company_code"] == "CA,CZ" && !inventedAirline.ContainsKey("company_code"),
            "模型航司转换必须有当前消息证据且与已确认映射一致");
        var airlineFirst = QuoteDialogue.Apply(new QuoteDialogueState(), "LAX 2件/80kg/0.3cbm，国航或南航，请报价",
            new Dictionary<string, object>());
        check(airlineFirst.Ready && (string)airlineFirst.Calls[0]["company_code"] == "CA,CZ", "中文航司筛选透传");
        var airlineChanged = QuoteDialogue.Apply(airlineFirst.State, "更正只看 QR/TK", new Dictionary<string, object>());
        check(airlineChanged.Ready && (string)airlineChanged.Calls[0]["company_code"] == "QR,TK", "本票航司筛选更正");
        var airlineCleared = QuoteDialogue.Apply(airlineChanged.State, "航司不限", new Dictionary<string, object>());
        check(airlineCleared.Ready && !airlineCleared.Calls[0].ContainsKey("company_code"), "本票取消航司筛选");
        var airlineAbsent = QuoteDialogue.Apply(new QuoteDialogueState(), "LAX 2件/80kg/0.3cbm，请报价",
            new Dictionary<string, object>());
        check(airlineAbsent.Ready && !airlineAbsent.Calls[0].ContainsKey("company_code"), "未指定航司时保持默认查询");
        check(!QuoteIntent.IsInquiry("你好，今天怎么样？") && !QuoteIntent.IsInquiry("你能做什么？")
            && !QuoteIntent.IsInquiry("你可以帮我查询价格？")
            && !QuoteIntent.IsExplicitNewInquiry("帮我查询深圳机场出口电子烟的清关要求")
            && !QuoteIntent.IsInquiry("帮我查询深圳机场出口电子烟的清关要求")
            && !QuoteIntent.IsExplicitNewInquiry("请查询近期航空货运政策")
            && QuoteIntent.IsPublicInformationQuestion("帮我查询深圳机场出口电子烟的清关要求")
            && QuoteIntent.IsPublicInformationQuestion("请查询近期航空货运政策")
            && !QuoteIntent.IsPublicInformationQuestion("电子烟从深圳发 LAX，2件100kg1方，请报价")
            && QuoteIntent.IsInformationQuestion("帮我查询价格是怎么计算的？")
            && QuoteIntent.IsExplicitNewInquiry("帮我查询这一票的价格")
            && QuoteIntent.IsInquiry("请帮我报价") && QuoteIntent.IsInquiry("目的地 LAX，10件，200kg，2方")
            && QuoteIntent.IsInquiry("还差 2 CBM") && QuoteIntent.IsInquiry("FMO 97 CTN"), "普通对话与明确询价分流");
        var mxpFields = QuoteInquiryParser.Parse("MXP数据增加到3pallets/808kgs/2.6cbm");
        check(mxpFields.TryGetValue("destination", out var mxp) && (string)mxp == "MXP"
            && (int)mxpFields["piece"] == 3 && (double)mxpFields["gross_weight"] == 808
            && Math.Abs((double)mxpFields["volume"] - 2.6) < 0.000001
            && QuoteIntent.IsStructuredCargo("MXP数据增加到3pallets/808kgs/2.6cbm")
            && !QuoteIntent.IsStructuredCargo("你好，MXP 怎么样？"), "紧贴中文的机场码与货物字段优先识别为询价候选");
        const string ordInquiry = "ORD 4/4811/4.02 141*102*70，帮我查询这一票的价格";
        var ordFields = QuoteInquiryParser.Parse(ordInquiry);
        check(QuoteInquiryParser.IsCompleteInquiry(ordInquiry)
            && QuoteIntent.IsStructuredCargo(ordInquiry)
            && QuoteIntent.IsExplicitNewInquiry(ordInquiry)
            && !QuoteIntent.IsExplicitNewInquiry("帮我解释刚才的报价")
            && !QuoteIntent.IsExplicitNewInquiry("请报价刚才那票怎么选")
            && (string)ordFields["destination"] == "ORD"
            && (int)ordFields["piece"] == 4
            && (double)ordFields["gross_weight"] == 4811
            && Math.Abs((double)ordFields["volume"] - 4.02) < 0.000001
            && !QuoteInquiryParser.IsCompleteInquiry("刚才 ORD 4/4811/4.02 那条报价怎么样？")
            && !QuoteInquiryParser.IsCompleteInquiry("ORD 4/4811/4.02 那条报价怎么样？")
            && !QuoteInquiryParser.IsCompleteInquiry("刚才那票目的地 ORD，4件，4811kg，4.02方，报价怎么选"),
            "紧凑件数重量体积格式是新询价，引用旧结果的问句不误识别");
        var ordStep = QuoteDialogue.Apply(new QuoteDialogueState(), ordInquiry, new Dictionary<string, object>());
        check(ordStep.Ready && (string)ordStep.Calls[0]["destination"] == "ORD"
            && (int)ordStep.Calls[0]["piece"] == 4,
            "紧凑新询价进入独立报价草稿并生成 ORD 查询参数");
        const string optionalFieldsInquiry = "25件 / 6375kg / 44.5方，尺寸 1.02×1.02×1.71，目的站 ORD，8号操作。";
        var optionalFieldsStep = QuoteDialogue.Apply(new QuoteDialogueState(), optionalFieldsInquiry,
            new Dictionary<string, object>());
        check(QuoteInquiryParser.IsCompleteInquiry(optionalFieldsInquiry)
            && QuoteIntent.IsStructuredCargo(optionalFieldsInquiry)
            && optionalFieldsStep.Ready
            && optionalFieldsStep.Calls[0]["destination"].Equals("ORD")
            && !optionalFieldsStep.Calls[0].ContainsKey("origin")
            && !optionalFieldsStep.Calls[0].ContainsKey("delivery_time"),
            "目的地件重体积齐全时直接询价，不追问可选起运地或货好时间");
        const string actualOptionalFieldsInquiry = "25/6375/ 44.5方   1.02*1.02*1.71*25  ORD  8号操作吧  看看价格";
        var actualOptionalFieldsStep = QuoteDialogue.Apply(new QuoteDialogueState(), actualOptionalFieldsInquiry,
            new Dictionary<string, object>());
        check(QuoteInquiryParser.IsCompleteInquiry(actualOptionalFieldsInquiry)
            && QuoteIntent.IsStructuredCargo(actualOptionalFieldsInquiry)
            && actualOptionalFieldsStep.Ready
            && actualOptionalFieldsStep.Calls[0]["destination"].Equals("ORD")
            && actualOptionalFieldsStep.Calls[0]["piece"].Equals(25)
            && actualOptionalFieldsStep.Calls[0]["gross_weight"].Equals(6375d)
            && actualOptionalFieldsStep.Calls[0]["volume"].Equals(44.5d)
            && !actualOptionalFieldsStep.Calls[0].ContainsKey("origin")
            && !actualOptionalFieldsStep.Calls[0].ContainsKey("delivery_time"),
            "真实简写询价在未给起运地和货好时间时直接查价");
        check(!QuoteInquiryParser.IsCompleteInquiry("25/6375/44.5方，SZX起飞，看看价格")
            && !QuoteInquiryParser.IsCompleteInquiry("25/6375/44.5方，SZX ORD 哪个便宜")
            && !QuoteInquiryParser.IsCompleteInquiry("刚才那票 ORD 25/6375/44.5方，哪个方案便宜"),
            "简写货量不把起运地、多个机场或旧结果追问当作新票目的地");
        const string optionalDateInquiry = "PVG TO JED 3.43CBM/1433KGS(1:418KGS)/3PLT 普货\n146*91*74CM\n181*91*74CM*2看看上海飞的运费";
        var optionalDateStep = QuoteDialogue.Apply(new QuoteDialogueState(), optionalDateInquiry,
            new Dictionary<string, object>());
        check(QuoteInquiryParser.IsCompleteInquiry(optionalDateInquiry)
            && QuoteIntent.IsStructuredCargo(optionalDateInquiry)
            && optionalDateStep.Ready
            && optionalDateStep.Calls[0]["destination"].Equals("JED")
            && optionalDateStep.Calls[0]["gross_weight"].Equals(1433d)
            && !optionalDateStep.Calls[0].ContainsKey("delivery_time"),
            "完整询价包含运费措辞时也直达报价，不追问货好时间");
        const string directFlightInquiry = "urc 直飞ist ，总件数4个木箱总毛重2000kg，总体积4cbm ，单件尺寸长宽高各1米。近期什么价格";
        var directFlightPatch = QuoteDialogue.ParseModelPatch(
            "{\"fields\":{\"origin\":{\"value\":\"URC\",\"evidence\":\"urc 直飞ist\"},\"piece\":{\"value\":4,\"evidence\":\"总件数4个木箱\",\"unit_kind\":\"box\"}}}",
            directFlightInquiry);
        var directFlightStep = QuoteDialogue.Apply(new QuoteDialogueState(), directFlightInquiry, directFlightPatch);
        check(!QuoteInquiryParser.IsCompleteInquiry(directFlightInquiry)
            && !QuoteIntent.IsStructuredCargo(directFlightInquiry)
            && QuoteIntent.IsExecutionRequest(directFlightInquiry)
            && directFlightPatch["piece"].Equals(4)
            && directFlightStep.Ready
            && directFlightStep.Calls[0]["origin"].Equals("URC")
            && directFlightStep.Calls[0]["destination"].Equals("IST")
            && directFlightStep.Calls[0]["piece"].Equals(4)
            && directFlightStep.Calls[0]["gross_weight"].Equals(2000d)
            && directFlightStep.Calls[0]["volume"].Equals(4d)
            && !directFlightStep.Calls[0].ContainsKey("delivery_time"),
            "真实直飞询价由通用报价意图放行，AI 凭原文提取木箱件数和起运地");
        // Deterministic server_type fallback: the model may return valid JSON that omits
        // server_type ("需要直飞价格" present in text but not in fields).
        const string missedDirectInquiry = "CAN-FRA，22件，200KG，2.5CBM，24号货好，需要直飞价格";
        var missedDirectStep = QuoteDialogue.Apply(new QuoteDialogueState(), missedDirectInquiry,
            QuoteDialogue.ParseModelPatch(
                "{\"fields\":{\"piece\":{\"value\":22,\"evidence\":\"22件\"},\"gross_weight\":{\"value\":200,\"evidence\":\"200KG\"},\"volume\":{\"value\":2.5,\"evidence\":\"2.5CBM\"}}}",
                missedDirectInquiry));
        check(Equals(missedDirectStep.State.Fields.GetValueOrDefault("server_type"), "直飞")
            && missedDirectStep.Calls.Count > 0 && Equals(missedDirectStep.Calls[0]["server_type"], "直飞"),
            "模型漏抽直飞字段时由原文确定补齐直飞，避免静默返回全部航程");
        var negatedDirect = QuoteDialogue.Apply(new QuoteDialogueState(),
            "CAN-FRA 2件/80kg/0.3cbm，不要直飞", new Dictionary<string, object>());
        check(!negatedDirect.State.Fields.ContainsKey("server_type"),
            "明确不要直飞时不补齐直飞");
        var choiceFallbackInquiry = "PVG-FRA/AMS,49 CTNS/400 KGS/4.13 CBM，需要美元报价，直飞或者从LEJ中转的方案";
        var choiceFallback = QuoteDialogue.Apply(new QuoteDialogueState(), choiceFallbackInquiry,
            new Dictionary<string, object>());
        check(!choiceFallback.Ready && choiceFallback.Question!.Contains("航程选项")
            && choiceFallback.Calls.Count == 0,
            "直飞或中转二选一不补单值直飞，保持追问航程选项");
        var directFollowup = QuoteDialogue.Apply(missedDirectStep.State, "毛重改成250KG", new Dictionary<string, object>());
        check(directFollowup.Calls.Count > 0 && Equals(directFollowup.Calls[0]["server_type"], "直飞"),
            "后续补充信息不含直飞关键词时继承已补齐的直飞条件");
        var boxedPatch = QuoteDialogue.ParseModelPatch(
            "{\"fields\":{\"piece\":{\"value\":4,\"evidence\":\"4个加固纸箱\",\"unit_kind\":\"box\"}}}",
            "LAX，4个加固纸箱/80kg/0.3cbm");
        var flightPatch = QuoteDialogue.ParseModelPatch(
            "{\"fields\":{\"piece\":{\"value\":4,\"evidence\":\"4个航班\",\"unit_kind\":\"box\"}}}",
            "LAX，4个航班/80kg/0.3cbm");
        check(boxedPatch["piece"].Equals(4) && !flightPatch.ContainsKey("piece")
            && !QuoteIntent.IsStructuredCargo("订阅 LHR 轨迹，2件150KG，1.5CBM")
            && !QuoteIntent.IsExecutionRequest("订阅 LHR 轨迹，2件150KG，1.5CBM")
            && QuoteIntent.IsExecutionRequest("目的地 LAX，4个木箱，2000kg，2cbm")
            && QuoteIntent.IsInquiry("目的地 IST，4个木箱总毛重2000kg，报价看下")
            && !QuoteIntent.IsExecutionRequest("目的地 IST，4个木箱总毛重2000kg，报价看下")
            && !QuoteIntent.IsExecutionRequest("空运价格怎么计算？"),
            "AI 提取不同包装表达需证据，部分询价留在报价流程，轨迹和说明性提问不误入报价");
        const string schemeInquiry = "广州 或者 深圳机场，直飞 或者转飞方式，要达到 巴西GRU机场 有方案吗";
        var schemePatch = QuoteDialogue.ParseModelPatch(
            "{\"fields\":{\"origin\":{\"value\":\"SZX,CAN\",\"evidence\":\"广州 或者 深圳机场\"},\"destination\":{\"value\":\"GRU\",\"evidence\":\"巴西GRU机场\"}}}",
            schemeInquiry);
        var schemeStep = QuoteDialogue.Apply(new QuoteDialogueState(), schemeInquiry, schemePatch);
        check(!QuoteIntent.IsInquiry(schemeInquiry)
            && ConversationRoute.Parse("{\"route\":\"quote\",\"evidence\":\"有方案吗\"}", schemeInquiry) == "quote"
            && schemeStep.State.Fields.GetValueOrDefault("origin") == "SZX,CAN"
            && schemeStep.State.Fields.GetValueOrDefault("destination") == "GRU"
            && !schemeStep.Ready && schemeStep.Question!.Contains("总件数")
            && schemeStep.Question.Contains("总毛重") && schemeStep.Question.Contains("总体积"),
            "航线方案请求由模型意图进入报价草稿，只追问件重体");
        const string szxOrdInquiry = "SZX-ORD 4/4811/4.02 141*102*70，帮我查询这一票的价格";
        var szxOrdStep = QuoteDialogue.Apply(new QuoteDialogueState(), szxOrdInquiry, new Dictionary<string, object>());
        check(QuoteInquiryParser.IsCompleteInquiry(szxOrdInquiry)
            && QuoteIntent.IsStructuredCargo(szxOrdInquiry)
            && szxOrdStep.Ready
            && (string)szxOrdStep.Calls[0]["origin"] == "SZX"
            && (string)szxOrdStep.Calls[0]["destination"] == "ORD"
            && (int)szxOrdStep.Calls[0]["piece"] == 4
            && (double)szxOrdStep.Calls[0]["gross_weight"] == 4811
            && Math.Abs((double)szxOrdStep.Calls[0]["volume"] - 4.02) < 0.000001,
            "起运地-目的地航线与无单位紧凑货物数据共同进入报价查询");
        const string transitInquiry = "SZX-SIN 3件750KG5.63方，只经TPE，不要经多哈，报价";
        var transitPatch = QuoteDialogue.ParseModelPatch("""
            {"fields":{},"transit":{"evidence":"只经TPE，不要经多哈","include":[{"code":"TPE","evidence":"只经TPE"}],"exclude":[{"code":"DOH","evidence":"不要经多哈"}],"includeMode":"any","replace":true}}
            """, transitInquiry);
        var transitStep = QuoteDialogue.Apply(new QuoteDialogueState(), transitInquiry, transitPatch);
        using var transitCall = JsonSerializer.SerializeToDocument(transitStep.Calls.Single());
        var filter = transitCall.RootElement.GetProperty("transit_filter");
        check(transitStep.Ready && filter.GetProperty("include")[0].GetString() == "TPE"
            && filter.GetProperty("exclude")[0].GetString() == "DOH"
            && !transitCall.RootElement.TryGetProperty("transit", out _),
            "自然语言中的指定和排除中转点经原文证据进入 MCP 本地筛选参数");
        var ungroundedTransit = QuoteDialogue.ParseModelPatch("""
            {"fields":{},"transit":{"evidence":"只经TPE","include":[{"code":"DOH","evidence":"只经TPE"}],"exclude":[]}}
            """, transitInquiry);
        var unsafeTransit = QuoteDialogue.Apply(new QuoteDialogueState(), transitInquiry, ungroundedTransit);
        check(!ungroundedTransit.ContainsKey("__transit") && !unsafeTransit.Ready
            && unsafeTransit.Question!.Contains("中转点限制"),
            "模型虚构机场或不可用时不忽略客户中转限制直接返回未筛选报价");
        check(!QuoteDialogue.ParseModelPatch("""
            {"fields":{},"transit":{"evidence":"不要经DOH","include":[{"code":"DOH","evidence":"不要经DOH"}],"exclude":[]}}
            """, "不要经DOH").ContainsKey("__transit")
            && !QuoteDialogue.ParseModelPatch("""
            {"fields":{},"transit":{"evidence":"不要经DOH","clear":true}}
            """, "不要经DOH").ContainsKey("__transit"),
            "拒绝模型把排除中转点误判为必须经过或取消限制");
        var transitState = new TransitFilterState();
        TransitQuoteFilter.Apply(transitState, new TransitFilterUpdate(["TPE"], [], "any", true, false));
        TransitQuoteFilter.Apply(transitState, new TransitFilterUpdate([], ["DOH"], "any", false, false));
        check(transitState.Include.SequenceEqual(["TPE"]) && transitState.Exclude.SequenceEqual(["DOH"]),
            "后续补充排除条件保留同票已确认的允许中转点");
        TransitQuoteFilter.Apply(transitState, new TransitFilterUpdate(["HKG"], [], "any", true, false));
        check(transitState.Include.SequenceEqual(["HKG"]) && transitState.Exclude.Count == 0,
            "明确更正整套中转要求时清除旧票条件");
        const string routeChoiceInquiry = "PVG-FRA/AMS,49 CTNS/400 KGS/4.13 CBM，我需要美元报价，直飞或者从LEJ中转的方案";
        var routeChoicePatch = QuoteDialogue.ParseModelPatch("""
            {"fields":{},"routeOptions":{"evidence":"直飞或者从LEJ中转","alternatives":[{"kind":"direct","evidence":"直飞"},{"kind":"transit","evidence":"从LEJ中转","include":[{"code":"LEJ","evidence":"从LEJ中转"}],"exclude":[],"includeMode":"any"}]}}
            """, routeChoiceInquiry);
        var routeChoiceStep = QuoteDialogue.Apply(new QuoteDialogueState(), routeChoiceInquiry, routeChoicePatch);
        check(routeChoiceStep.Ready && routeChoiceStep.Calls.Count == 2
            && routeChoiceStep.Calls.Select(call => call["destination"]).SequenceEqual(["FRA", "AMS"])
            && routeChoiceStep.Calls.All(call => call.ContainsKey("route_options")
                && call.TryGetValue("currency_filter", out var currency) && Equals(currency, "USD")
                && !call.ContainsKey("server_type") && !call.ContainsKey("transit_filter")),
            "多个目的地的首轮询价保留直飞或指定中转的备选条件及明确币种");
        var routeChoiceMissing = QuoteDialogue.Apply(new QuoteDialogueState(), routeChoiceInquiry,
            new Dictionary<string, object>());
        check(!routeChoiceMissing.Ready && routeChoiceMissing.Question!.Contains("航程选项"),
            "替代航程条件提取失败时追问，不返回未筛选价格");
        var inventedRouteChoice = QuoteDialogue.ParseModelPatch("""
            {"fields":{},"routeOptions":{"evidence":"直飞或者从LEJ中转","alternatives":[{"kind":"direct","evidence":"直飞"},{"kind":"transit","evidence":"从LEJ中转","include":[{"code":"DOH","evidence":"从LEJ中转"}]}]}}
            """, routeChoiceInquiry);
        check(!inventedRouteChoice.ContainsKey("__route_options"),
            "替代航程中的每个中转机场必须由客户原文支持");
        var conjunctionRouteChoice = QuoteDialogue.ParseModelPatch("""
            {"fields":{},"routeOptions":{"evidence":"直飞且经LEJ中转","alternatives":[{"kind":"direct","evidence":"直飞"},{"kind":"transit","evidence":"经LEJ中转","include":[{"code":"LEJ","evidence":"经LEJ中转"}]}]}}
            """, "直飞且经LEJ中转");
        check(!conjunctionRouteChoice.ContainsKey("__route_options"),
            "同时满足的航程要求不能误解为任选其一");
        check(QuoteDialogue.ParseModelPatch("""
            {"fields":{},"routeOptions":{"evidence":"直达或经LEJ","alternatives":[{"kind":"direct","evidence":"直达"},{"kind":"transit","evidence":"经LEJ","include":[{"code":"LEJ","evidence":"经LEJ"}]}]}}
            """, "直达或经LEJ").ContainsKey("__route_options")
            && QuoteDialogue.ParseModelPatch("""
            {"fields":{},"routeOptions":{"evidence":"从LEJ中转或者经DOH","alternatives":[{"kind":"transit","evidence":"从LEJ中转","include":[{"code":"LEJ","evidence":"从LEJ中转"}]},{"kind":"transit","evidence":"经DOH","include":[{"code":"DOH","evidence":"经DOH"}]}]}}
            """, "从LEJ中转或者经DOH").ContainsKey("__route_options"),
            "不同自然表述及多个转飞备选均可转为有证据的航程选项");
        var roleTurns = ChatConversation.CreateTurns([("你好", "你好！"), ("我叫什么？", "你还没有告诉我名字。")], "继续聊");
        check(roleTurns.Count == 5 && roleTurns[0] == new ChatTurn("user", "你好")
            && roleTurns[1] == new ChatTurn("assistant", "你好！")
            && roleTurns[2] == new ChatTurn("user", "我叫什么？")
            && roleTurns[^1] == new ChatTurn("user", "继续聊"), "多轮对话使用正式角色消息顺序");
        var priorResultId = Guid.NewGuid();
        var newTopicHistory = ChatConversation.SelectHistory(
            [("把刚才的报价精简一下", "报价摘要", priorResultId), ("你好", "你好", null)], null);
        var resultHistory = ChatConversation.SelectHistory(
            [("那只看 MXP 的呢", "MXP 方案", priorResultId), ("天气怎么样", "天气交流", null)], priorResultId);
        var weatherHistory = ChatConversation.SelectHistory(
            [("深圳今天的天气呢", "需要实时天气源", null), ("那只看 MXP 的呢", "MXP 方案", priorResultId)], null);
        check(newTopicHistory.Count == 0 && resultHistory.Count == 1 && resultHistory[0].User.Contains("MXP")
            && weatherHistory.Count == 1 && weatherHistory[0].User.Contains("天气"),
            "普通新话题切断旧报价上下文，报价追问和连续普通对话各自保留相关历史");
        check(ConversationRoute.Parse("{\"route\":\"chat\"}") == "chat"
            && ConversationRoute.Parse("{\"route\":\"quote\"}") == "quote"
            && ConversationRoute.Parse("{\"route\":\"tracking\",\"evidence\":\"订阅\"}", "帮我订阅轨迹") == "tracking"
            && ConversationRoute.Parse("{\"route\":\"quote\",\"evidence\":\"不存在\"}", "查运价") == "clarify"
            && TrackingIntent.IsExplicitOperation("帮我订阅 545-98910626 的轨迹")
            && !TrackingIntent.IsExplicitOperation("怎么订阅 545-98910626 的轨迹？")
            && TrackingIntent.IsInformationQuestion("怎么订阅轨迹？")
            && !TrackingIntent.IsInformationQuestion("帮我订阅这票轨迹")
            && ConversationRoute.Parse("{\"route\":\"result\"}") == "result"
            && ConversationRoute.Parse("```json\n{\"route\":\"clarify\"}\n```") == "clarify"
            && ConversationRoute.IsExit("换个话题") && ConversationRoute.IsExit("取消这票报价")
            && ConversationRoute.IsExit("先停止这个询价")
            && !ConversationRoute.IsExit("取消订阅") && ConversationRoute.IsQuoteFollowup("2方")
            && ConversationRoute.IsQuoteFollowup("改成3件")
            && ConversationRoute.IsQuoteFollowup("可深圳广州出")
            && !ConversationRoute.IsQuoteFollowup("周末聊聊电影"),
            "业务意图与报价会话退出及补充信息分离");
        check(BusinessResultConversation.IsFollowup("把刚才的报价精简一下")
            && BusinessResultConversation.IsFollowup("那只看 MXP 的呢")
            && !BusinessResultConversation.IsFollowup("那就取消订阅")
            && !BusinessResultConversation.IsFollowup("重新查询最新运价")
            && !BusinessResultConversation.IsFollowup("为什么天空是蓝色的")
            && !BusinessResultConversation.IsFollowup("总结今天的工作"),
            "结果追问与新的业务操作保持不同路由");
        check(BusinessResultConversation.IsFollowup("需要上海起运的价格")
            && BusinessResultConversation.IsFollowup("我只要PVG出发的价格")
            && BusinessResultConversation.IsFollowup("需要广深起运的运价")
            && BusinessResultConversation.IsFollowup("只要北京出发的价格")
            && !BusinessResultConversation.IsFollowup("需要上海起运的价格，55件479KG，2.5cbm")
            && !BusinessResultConversation.IsFollowup("到上海的价格"),
            "中文城市起运地筛选走结果通道，带货物数据的完整询价不被误判");
        check(SavedQuoteSelection.FromOriginsInMessage("需要上海起运的价格").IncludeOrigins.SequenceEqual(["PVG", "SHA"])
            && SavedQuoteSelection.FromOriginsInMessage("需要广深起运的运价").IncludeOrigins.SequenceEqual(["SZX", "CAN"])
            && SavedQuoteSelection.FromOriginsInMessage("只要北京出发的价格").IncludeOrigins.SequenceEqual(["PEK", "PKX"])
            && SavedQuoteSelection.FromOriginsInMessage("到上海的价格").IncludeOrigins.Count == 0
            && SavedQuoteSelection.FromOriginsInMessage("看看价格").IncludeOrigins.Count == 0,
            "起运地兜底把中文城市展开为全部机场码，目的地语境不误判");
        check(InformationContextDecision.Parse("{\"resultIndex\":0,\"needsWeb\":true,\"evidence\":\"BR 的 TPE-SIN\"}",
                "BR 的 TPE-SIN续程是什么机型？", 2) is { ResultIndex: 0, NeedsWeb: true }
            && InformationContextDecision.Parse("{\"resultIndex\":null,\"needsWeb\":false,\"evidence\":\"\"}",
                "周末聊聊电影", 2).ResultIndex is null,
            "结果关联与外部资料需求分别判定");
        try
        {
            InformationContextDecision.Parse("{\"resultIndex\":2,\"needsWeb\":true,\"evidence\":\"BR\"}", "BR 机型", 2);
            check(false, "不得引用候选范围之外的结果");
        }
        catch (JsonException) { check(true, "拒绝越界的结果关联"); }
        try
        {
            InformationContextDecision.Parse("{\"resultIndex\":0,\"needsWeb\":false,\"evidence\":\"不存在\"}", "BR 机型", 1);
            check(false, "结果关联必须有原文证据");
        }
        catch (JsonException) { check(true, "拒绝虚构的结果关联证据"); }
        check(InformationContextDecision.MatchesExplicitCodes("BR 的 TPE-SIN续程是什么机型？", "方案 BR SZX-TPE-SIN")
            && !InformationContextDecision.MatchesExplicitCodes("BR 的 TPE-SIN续程是什么机型？", "方案 CI SZX-TPE-SIN")
            && InformationContextDecision.MatchesExplicitCodes("这条航线是什么机型？", "方案 BR SZX-TPE-SIN"),
            "明确航司和航线代码时拒绝模型关联不匹配的旧结果");
        var savedSelection = SavedQuoteSelection.Parse(
            "{\"includeAirlines\":[{\"code\":\"LH\",\"evidence\":\"汉莎 LH\"},{\"code\":\"CV\",\"evidence\":\"卢森堡货航 CV\"}],\"excludeAirlines\":[],\"lowestOnly\":false,\"baseRateOnly\":false,\"ambiguity\":\"\"}",
            "看看汉莎 LH、卢森堡货航 CV 方案");
        check(savedSelection.Active && savedSelection.IncludeAirlines.SequenceEqual(["LH", "CV"])
            && savedSelection.MissingAirlines("[{\"response\":{\"quotes\":[{\"company_code\":\"LH\"}]}}]")
                .SequenceEqual(["CV"]),
            "二次筛选保留原文航司依据，并区分原始 API 中缺失的航司");
        var routeSelection = SavedQuoteSelection.Parse(
            "{\"includeAirlines\":[],\"excludeAirlines\":[],\"includeOrigins\":[],\"includeDestinations\":[{\"code\":\"FRA\",\"evidence\":\"FRA\"}],\"includeRoutes\":[{\"code\":\"PVG-LEJ-FRA\",\"evidence\":\"PVG-LEJ-FRA\"}],\"lowestOnly\":false,\"baseRateOnly\":false}",
            "只看 FRA 的 PVG-LEJ-FRA 线路");
        check(routeSelection.Active && routeSelection.IncludeDestinations.SequenceEqual(["FRA"])
            && routeSelection.IncludeRoutes.SequenceEqual(["PVG-LEJ-FRA"]),
            "目的地和完整航程筛选只接受当前消息中的证据");
        var transferSelection = SavedQuoteSelection.Parse(
            "{\"includeAirlines\":[],\"excludeAirlines\":[],\"includeOrigins\":[],\"includeDestinations\":[],\"includeRoutes\":[],\"lowestOnly\":false,\"baseRateOnly\":false,\"transferCategories\":[\"RESTRICTION\",\"FEE\"],\"transferCargos\":[\"锂电\"],\"transferKeywords\":[\"不收电子烟\"]}",
            "只看有收货限制和费用、涉及锂电、备注写不收电子烟的方案");
        check(transferSelection.Active
            && transferSelection.TransferCategories.SequenceEqual(["RESTRICTION", "FEE"])
            && transferSelection.TransferCargos.SequenceEqual(["锂电"])
            && transferSelection.TransferKeywords.SequenceEqual(["不收电子烟"]),
            "中转备注三维筛选：类别用系统标签、货型和关键字需当前消息原文依据");
        try
        {
            SavedQuoteSelection.Parse(
                "{\"includeAirlines\":[],\"excludeAirlines\":[],\"includeOrigins\":[],\"includeDestinations\":[],\"includeRoutes\":[],\"lowestOnly\":false,\"baseRateOnly\":false,\"transferCategories\":[\"NOT_A_TAG\"]}",
                "只看中转备注");
            check(false, "不得接受未知中转备注类别标签");
        }
        catch (JsonException) { check(true, "未知中转备注类别标签被拒绝"); }
        try
        {
            SavedQuoteSelection.Parse(
                "{\"includeAirlines\":[],\"excludeAirlines\":[],\"includeOrigins\":[],\"includeDestinations\":[],\"includeRoutes\":[],\"lowestOnly\":false,\"baseRateOnly\":false,\"transferKeywords\":[\"不存在的关键字\"]}",
                "只看中转备注");
            check(false, "不得接受消息中不存在的关键字");
        }
        catch (JsonException) { check(true, "无消息原文依据的中转备注关键字被拒绝"); }
        var displayGroups = AiBot.Web.Models.QuotePriceDisplay.FromDataJson([
            "[{\"request\":{\"gross_weight\":1000,\"volume\":6},\"response\":{\"quotes\":[{\"company_code\":\"CZ\",\"line\":\"CAN-PKX-LHR-MST\",\"price\":\"34.79\",\"price_unit\":\"CNY/KG\",\"fees_remarks\":\"不分泡\",\"tran_remarks\":\"含锂电池货物收取610元/票检查费用null\"}]}}]"
        ]);
        check(displayGroups.Count == 1 && displayGroups[0].Rows.Count == 1
            && displayGroups[0].Rows[0].TransferRemarks == "含锂电池货物收取610元/票检查费用"
            && !displayGroups[0].Rows[0].TransferRemarks.Contains("null"),
            "消息详情读取中转备注并清除上游尾部 null");
        const string ambiguousWeightInquiry = "深圳或广州到新加坡，3托盘，600-750KG左右，5.63cbm，按当前价格查询";
        var ambiguousWeightFields = QuoteInquiryParser.Parse(ambiguousWeightInquiry);
        check(QuoteIntent.IsExecutionRequest(ambiguousWeightInquiry)
            && ambiguousWeightFields.ContainsKey("destination")
            && new[] { "piece", "gross_weight", "volume" }.Count(ambiguousWeightFields.ContainsKey) >= 2,
            "有独立航线和货物数据的重量区间询价继续进入报价澄清流程");
        try
        {
            SavedQuoteSelection.Parse(
                "{\"includeAirlines\":[{\"code\":\"CV\",\"evidence\":\"汉莎 LH\"}],\"excludeAirlines\":[],\"lowestOnly\":false,\"baseRateOnly\":false}",
                "看看汉莎 LH 方案");
            check(false, "不得把用户提供的 LH 映射成 CV");
        }
        catch (JsonException) { check(true, "明确航司代码与模型映射不符时拒绝筛选"); }
        var pendingTicket = QuoteDialogue.Apply(new QuoteDialogueState(), "MXP数据增加到3pallets/808kgs/2.6cbm", new Dictionary<string, object>());
        pendingTicket.State.AwaitingTicketChoice = true;
        check(pendingTicket.Ready && ConversationRoute.IsAmendment("MXP数据增加到3pallets/808kgs/2.6cbm")
            && ConversationRoute.TicketChoice("新票") == "new"
            && ConversationRoute.TicketChoice("修改上一票") == "revision"
            && ConversationRoute.TicketChoice("MXP 是目的地，新票") == "new"
            && ConversationRoute.ConfirmsDestination("MXP 是目的地，新票", "MXP")
            && !ConversationRoute.ConfirmsDestination("新票", "MXP")
            && ConversationRoute.ConfirmsDestination("是的", "MXP", true)
            && ConversationRoute.TicketChoice("MXP") is null
            && ConversationRoute.TicketChoiceQuestion(pendingTicket.State).Contains("MXP")
            && !ConversationRoute.TicketChoiceQuestion(pendingTicket.State).Contains("已查询"),
            "已完成报价的货物修订需先确认票据关系");
        check(TrackingIntent.IsLikelyTracking("帮我订阅 545-98910626 的轨迹")
            && !TrackingIntent.IsLikelyTracking("你好，聊聊天气")
            && !TrackingIntent.IsLikelyTracking("取消这票报价"), "轨迹模型故障时仅让明确轨迹消息停在轨迹流程");
        var robots = new MemoryRepository(); var repository = new MemoryAutomationRepository(robots);
        var secrets = new SecretProtector(new EphemeralDataProtectionProvider()); var ai = new FakeAiClient(); var gateway = new FakeGateway();
        var service = new AutoReplyService(repository, robots, secrets, ai, gateway);
        var robot = Robot.Create("回复测试", "auto-bot", secrets.Protect("test-secret"), "", true); robots.Add(robot);
        ReceivedMessage Message(string chat = "single", string sender = "user", string type = "text", string payload = "{}", string text = "你好") =>
            new(robot.Id, robot.Name, Guid.NewGuid().ToString(), "req", sender, chat == "group" ? "chat-test" : "", chat, type, text, payload, null);
        Task Handle(ReceivedMessage message) => service.HandleAsync(robot.Id, robot.BotId, message, default);
        await Handle(Message()); check(gateway.Calls == 0 && repository.Replies.Count == 0, "新机器人默认不自动回复");
        var global = new KnowledgeEntry(); global.Update(null, "你好", "hello", "全局答案", "exact", 100, true); repository.Add(global);
        var scoped = new KnowledgeEntry(); scoped.Update(robot.Id, "你好", "", "专属答案", "exact", 100, true); repository.Add(scoped);
        check(KnowledgeMatcher.Find(repository.Entries, robot.Id, "  ＨＥＬＬＯ  ") == global, "知识库规范化全角、大小写和首尾空格");
        check(KnowledgeMatcher.Find(repository.Entries, robot.Id, "你好") == scoped && KnowledgeMatcher.Find(repository.Entries, Guid.NewGuid(), "你好") == global, "同优先级使用机器人专属知识，其他机器人仅使用全局知识");
        robot.ConfigureAutoReply(true, "knowledge", true, "", []);
        var first = Message(); await Handle(first); await Handle(first);
        check(gateway.Calls == 1 && robots.Messages.Single().Content == "专属答案" && repository.Replies.Single().Status == "accepted", "知识库匹配后只发送一次，重复事件不重发");
        await Handle(Message("group")); check(gateway.LastTargetType == "group" && gateway.LastTargetId == "chat-test", "群聊自动回复发送到原 Chat ID");
        var before = gateway.Calls;
        robot.ConfigureAutoReply(true, "knowledge", false, "", []); await Handle(Message("group"));
        await Handle(Message(sender: robot.BotId)); await Handle(Message(payload: "{\"from\":{\"is_bot\":true}}")); await Handle(Message(type: "image"));
        check(gateway.Calls == before, "关闭群聊、机器人自身及非文本消息不触发回复");
        await Handle(Message(text: "没有匹配的内容")); check(repository.Replies.Last().Status == "skipped" && gateway.Calls == before, "知识库未匹配时不发送兜底废话");
        var a = new AiModelEndpoint(); a.Update("模型一", "测试", "https://example.invalid/v1/responses", "model-a", "responses", secrets.Protect("test-key"), true, 5, 128);
        var b = new AiModelEndpoint(); b.Update("模型二", "测试", "https://example.invalid/chat/completions", "model-b", "chat", secrets.Protect("test-key"), true, 5, 128);
        repository.Add(a); repository.Add(b); robot.ConfigureAutoReply(true, "ai", true, "请简洁回复", [a.Id, b.Id]);
        ai.Generate = model => model.Id == a.Id ? throw new AiCompletionException("模拟失败") : "模型二的答案";
        await Handle(Message());
        check(ai.Calls.SequenceEqual(new[] { a.Id, b.Id }) && gateway.Calls == before + 1 && repository.Replies.Last().ModelName == b.Name, "AI 按优先级尝试，首选失败后切换次选且只发送最终答案");
        before = gateway.Calls; ai.Generate = _ => throw new OperationCanceledException(); await Handle(Message());
        check(gateway.Calls == before && repository.Replies.Last().Status == "failed", "所有模型超时后不发送，记录失败原因");
        ai.Generate = _ => { robot.ConfigureAutoReply(false, "ai", true, "", [a.Id]); return "迟到答案"; }; await Handle(Message());
        check(gateway.Calls == before && repository.Replies.Last().Status == "skipped", "生成期间关闭自动回复阻止迟到发送");
        robot.ConfigureAutoReply(true, "ai", true, "", [a.Id]); ai.Generate = _ => "模拟回答"; gateway.Result = new(false, "send-unknown", "模拟回执超时");
        var uncertain = Message(); await Handle(uncertain); await Handle(uncertain);
        check(gateway.Calls == before + 1 && repository.Replies.Last().Status == "unknown", "发送回执未知时记录状态并阻止重试");
        robot.ConfigureAutoReply(true, "quote", false, "", [a.Id]);
        before = gateway.Calls;
        var quoteMessage = Message(text: "上海到洛杉矶，10 件，200 kg，2 m³");
        await Handle(quoteMessage); await Handle(quoteMessage);
        await Handle(Message("group")); await Handle(Message(type: "voice"));
        check(gateway.Calls == before && repository.Replies.Count(x => x.ReceivedMessageId == quoteMessage.Id) == 1
            && repository.Replies.Last(x => x.ReceivedMessageId == quoteMessage.Id).Status == "queued", "报价单聊只登记一次后台任务，不阻塞接收或直接发送");
        robot.ConfigureAutoReply(true, "quote", true, "", [a.Id]);
        var groupQuote = Message("group", text: "目的地 LAX，10件，200kg，2方");
        await Handle(groupQuote); await Handle(groupQuote);
        check(repository.Replies.Count(x => x.ReceivedMessageId == groupQuote.Id && x.Status == "queued") == 1,
            "开启群聊回复后，群聊询价只登记一次报价任务");
        robot.ConfigureAutoReply(true, "quote", false, "", [a.Id]);
        var disabledGroupQuote = Message("group", text: "目的地 LAX，10件，200kg，2方");
        await Handle(disabledGroupQuote);
        check(repository.Replies.All(x => x.ReceivedMessageId != disabledGroupQuote.Id), "关闭群聊回复后不登记群聊报价任务");
        robot.ConfigureAutoReply(true, "quote", false, "", []);
        check(robot.GetModelPriority().Count == 0, "报价模式可以不配置 AI 模型");
        var parsedInquiry = QuoteInquiryParser.Parse("上海到洛杉矶，10件，200kg，2方");
        check((string)parsedInquiry["destination"] == "LAX" && (int)parsedInquiry["piece"] == 10
            && (double)parsedInquiry["gross_weight"] == 200 && (double)parsedInquiry["volume"] == 2,
            "报价 MCP 可从明确格式询价提取必填字段");
        check(!QuoteInquiryParser.Parse("到洛杉矶，10件，200kg").ContainsKey("volume"), "缺失体积时不会猜测报价参数");
        var perPiece = QuoteVolumeResolver.Resolve("目的地 LAX，2件80kg，每件尺寸60×40×50cm", 2, null);
        check(perPiece.Pieces == 2 && Math.Abs(perPiece.Volume!.Value - 0.24) < 0.000001 && perPiece.Clarification is null,
            "完整单组尺寸与每件数量可计算总体积");
        var grouped = QuoteVolumeResolver.Resolve("目的地 LAX，总件数5件，80kg，2件 60x40x50cm，3件 50x40x40cm", 5, null);
        check(grouped.Pieces == 5 && Math.Abs(grouped.Volume!.Value - 0.48) < 0.000001,
            "多组尺寸按各组件数计算并核对总件数");
        var listed = QuoteVolumeResolver.Resolve("目的地 LAX，2件80kg，尺寸60x40x50cm，70x50x40cm", 2, null);
        check(listed.Pieces == 2 && Math.Abs(listed.Volume!.Value - 0.26) < 0.000001,
            "尺寸清单与总件数一致时每组按一件计算");
        var labelled = QuoteVolumeResolver.Resolve("目的地 LAX，1件80kg，长60cm宽40cm高50cm", 1, null);
        check(labelled.Volume is { } labelledVolume && Math.Abs(labelledVolume - 0.12) < 0.000001,
            "长宽高分别标注单位也可计算总体积");
        var axisUnits = QuoteVolumeResolver.Resolve("目的地 LAX，2件80kg，每件尺寸60cm×40cm×50cm", 2, null);
        var palletTypoInquiry = "1200KG 6.4CBM 10拖 0.8*0.8*1 LAX 麻烦看看";
        var palletTypo = QuoteDialogue.Apply(new QuoteDialogueState(), palletTypoInquiry, new Dictionary<string, object>());
        check(palletTypo.Ready && (int)palletTypo.Calls[0]["piece"] == 10
            && (double)palletTypo.Calls[0]["gross_weight"] == 1200
            && (double)palletTypo.Calls[0]["volume"] == 6.4
            && (string)palletTypo.Calls[0]["destination"] == "LAX"
            && (string)palletTypo.Calls[0]["packing"] == "托盘",
            "10拖识别为10托，尺寸末尾的1 LAX不作为未知包装单位追问");
        var anotherTrailingAirport = QuoteDialogue.Apply(new QuoteDialogueState(),
            "1200KG 6.4CBM 10托 0.8×0.8×1 JFK", new Dictionary<string, object>());
        check(anotherTrailingAirport.Ready && (int)anotherTrailingAirport.Calls[0]["piece"] == 10
            && (string)anotherTrailingAirport.Calls[0]["destination"] == "JFK",
            "任意尺寸末位数字加机场码不触发未知包装单位追问");
        check(!QuoteInquiryParser.Parse("1200KG 6.4CBM 0.8*0.8*1 PCS LAX").ContainsKey("piece")
            && !QuoteInquiryParser.Parse("1200KG 6.4CBM 10拖车 LAX").ContainsKey("piece"),
            "尺寸坐标和拖车不冒充货物件数");
        var unknownUnitAfterDimension = QuoteDialogue.Apply(new QuoteDialogueState(),
            "LAX 1200KG 6.4CBM 10 CTQ 0.8*0.8*1", new Dictionary<string, object>());
        check(!unknownUnitAfterDimension.Ready && unknownUnitAfterDimension.Question!.Contains("CTQ"),
            "真正未知的包装单位仍需确认");
        check(axisUnits.Volume is { } axisVolume && Math.Abs(axisVolume - 0.24) < 0.000001,
            "三边分别标注单位的尺寸可计算总体积");
        var implicitCm = QuoteDialogue.Apply(new QuoteDialogueState(), "深圳发MUC，2件500kg，每件尺寸60x40x50，普货", new Dictionary<string, object>());
        check(implicitCm.Ready && Math.Abs((double)implicitCm.Calls[0]["volume"] - 0.24) < 0.000001,
            "未标注单位的完整尺寸按厘米计算并进入报价调用");
        var implicitList = QuoteVolumeResolver.Resolve("目的地 MUC，2件500kg，60x40x50+70x50x40", 2, null);
        check(implicitList.Volume is { } listVolume && Math.Abs(listVolume - 0.26) < 0.000001,
            "逐件尺寸清单未标注单位时按厘米计算");
        check(QuoteVolumeResolver.Resolve("目的地 LAX，2件80kg，尺寸待确认，总体积0.24方", 2, 0.24).Volume == 0.24,
            "客户已明确申报总体积时不因未提供尺寸而拦截");
        check(QuoteVolumeResolver.Resolve("目的地 LAX，2件80kg，尺寸60x40x50cm", 2, null).Clarification is not null
            && QuoteVolumeResolver.Resolve("目的地 LAX，2件80kg，每件尺寸60x40x50", 2, 0.24).Volume == 0.24,
            "件数分配不明时追问，未标单位按厘米且与申报体积一致时通过");
        check(QuoteVolumeResolver.Resolve("目的地 LAX，1件80kg，长60cm宽40m高50", 1, null).Clarification is not null,
            "已标注单位互相冲突且有缺失时要求确认");
        check(QuoteVolumeResolver.Resolve("目的地 LAX，2件80kg，2件60x40x50cm，1件70x50cm", 2, null).Volume is null,
            "尺寸清单存在不完整分组时不只按已识别分组报价");
        var conflicting = QuoteVolumeResolver.Resolve("目的地 LAX，2件80kg，每件尺寸60x40x50cm，总体积0.5方", 2, 0.5);
        check(conflicting.Volume == 0.5 && conflicting.Clarification is null,
            "明确申报总体积与尺寸计算值不同时以申报值为准");
        var declaredQuote = QuoteDialogue.Apply(new QuoteDialogueState(),
            "目的地 LAX，2件80kg，每件尺寸60x40x50cm，总体积0.5方", new Dictionary<string, object>());
        check(declaredQuote.Ready && (double)declaredQuote.Calls[0]["volume"] == 0.5,
            "总体积与尺寸计算值不同时直接按总体积进入报价");
        var dimensionsFirst = QuoteDialogue.Apply(new QuoteDialogueState(),
            "目的地 LAX，2件80kg，每件尺寸60x40x50cm", new Dictionary<string, object>());
        var declaredLater = QuoteDialogue.Apply(dimensionsFirst.State, "总体积按0.5方查价", new Dictionary<string, object>());
        check(declaredLater.Ready && (double)declaredLater.Calls[0]["volume"] == 0.5,
            "同票后续明确总体积时覆盖先前尺寸计算值并直接查价");
        check(QuoteVolumeResolver.Resolve("目的地 LAX，2件80kg，每件尺寸60x40x50cm，总体积0.24方", 2, 0.24).Volume == 0.24,
            "申报总体积与尺寸计算值一致时保留客户申报值");
        var shorthand = "2pallets/589.19kgs/120x100x106cm+120x100x102cm，货在东莞，可深圳/广州出，飞HYD，货好了";
        var shorthandFields = QuoteInquiryParser.Parse(shorthand);
        check((int)shorthandFields["piece"] == 2 && (double)shorthandFields["gross_weight"] == 589.19
            && (string)shorthandFields["destination"] == "HYD", "英文托盘、kgs 和飞往机场的简写可识别");
        const string adjacentOrigins = "JFK，4件，555KG，2.5CBM，7号货好，可深圳广州出";
        var adjacentStep = QuoteDialogue.Apply(new QuoteDialogueState(), adjacentOrigins,
            new Dictionary<string, object> { ["origin"] = "CAN" });
        check(adjacentStep.Ready && adjacentStep.Calls.Count == 1
            && adjacentStep.Calls[0]["origin"].Equals("SZX,CAN")
            && adjacentStep.Calls[0]["destination"].Equals("JFK")
            && adjacentStep.Calls[0]["all_content"].Equals(adjacentOrigins),
            "相邻深圳广州明确可出时保留双起运地并覆盖模型给出的单一广州");
        var adjacentBattery = QuoteDialogue.Apply(new QuoteDialogueState(),
            "JFK，带电，4件，555KG，2.5CBM，7号货好，可深圳广州出", new Dictionary<string, object>());
        check(adjacentBattery.Ready && adjacentBattery.Calls[0]["origin"].Equals("SZX,CAN")
            && adjacentBattery.Calls[0]["cargo_type"].Equals("带电"),
            "带电货型和相邻双起运地各自保留，不相互覆盖");
        check(QuoteRouteResolver.ParseAlternativeOrigins("可广州深圳出") == "SZX,CAN"
            && QuoteRouteResolver.ParseAlternativeOrigins("深圳或者广州到新加坡") == "SZX,CAN"
            && QuoteRouteResolver.ParseAlternativeOrigins("深圳、广州机场飞到新加坡SIN") == "SZX,CAN"
            && QuoteRouteResolver.ParseAlternativeOrigins("深圳广州都能出") == "SZX,CAN"
            && QuoteRouteResolver.ParseAlternativeOrigins("深圳广州出") == "SZX,CAN"
            && QuoteRouteResolver.ParseAlternativeOrigins("起运地深圳/广州") == "SZX,CAN"
            && QuoteRouteResolver.ParseAlternativeOrigins("货在深圳，广州出") is null
            && QuoteRouteResolver.ParseAlternativeOrigins("不可深圳广州出") is null,
            "双起运地兼容反向、无分隔符和明确起运地，同时不把货在深圳广州出误读为双起运地");
        check(QuoteRouteResolver.ParseAlternativeOrigins("货交深圳广州") == "SZX,CAN"
            && QuoteRouteResolver.ParseAlternativeOrigins("TO ORD，明天11号货交深圳广州") == "SZX,CAN"
            && QuoteRouteResolver.ParseAlternativeOrigins("交货深圳、广州") == "SZX,CAN"
            && QuoteRouteResolver.ParseAlternativeOrigins("货在深圳广州") is null,
            "货交/交货两地按双起运地识别，货在仓库不误读");
        const string deliveredToBoth = "1350KGS/9PLTS/5.55CBM\n\nSIZE:\n1079mmx961mmx595mm\n\nTO ORD， 明天11号货交深圳广州，看看价格和舱位。";
        var deliveredStep = QuoteDialogue.Apply(new QuoteDialogueState(), deliveredToBoth,
            new Dictionary<string, object> { ["destination"] = "ORD" });
        check(deliveredStep.Ready && deliveredStep.Calls.Count == 1
            && deliveredStep.Calls[0]["origin"].Equals("SZX,CAN")
            && deliveredStep.Calls[0]["destination"].Equals("ORD"),
            "货交深圳广州的实际询价按双起运地查价，不再发空起运地");
        const string multiCityInquiry = "17 cartons/364 Kgs/1.5 CBM MAD\n看下广深，跟北京，重庆等地最好的价格仓位";
        var multiCityStep = QuoteDialogue.Apply(new QuoteDialogueState(), multiCityInquiry, new Dictionary<string, object>());
        check(multiCityStep.Ready && multiCityStep.Calls.Count == 1
            && multiCityStep.Calls[0]["origin"].Equals("SZX,CAN,PEK,PKX,CKG")
            && multiCityStep.Calls[0]["destination"].Equals("MAD"),
            "广深+北京+重庆列举按五机场起运地查价，等地不额外扩展");
        check(QuoteRouteResolver.ParseListedOrigins("广深看下MAD价格") == "SZX,CAN"
            && QuoteRouteResolver.ParseListedOrigins("看下MAD的价格，广深跟北京重庆都可以") == "SZX,CAN,PEK,PKX,CKG"
            && QuoteRouteResolver.ParseListedOrigins("重庆看下MAD价格") == "CKG"
            && QuoteRouteResolver.ParseListedOrigins("广深北京重庆 MAD 价格仓位") == "SZX,CAN,PEK,PKX,CKG",
            "列举起运地不限目的地前后顺序、标点或城市数量");
        check(QuoteRouteResolver.ParseListedOrigins("SZX-ORD 看看价格") is null
            && QuoteRouteResolver.ParseListedOrigins("看下PEK到重庆的价格") is null
            && QuoteRouteResolver.ParseListedOrigins("货在深圳看下MAD价格") is null
            && QuoteRouteResolver.ParseListedOrigins("广深北京重庆 MAD") is null,
            "目的地城市、货在仓库或无询价语境时不误判列举起运地");
        check(QuoteRouteResolver.ParseListedOrigins("货交广深，到AMS，55件，479KG，2.5cbm，13号货好") == "SZX,CAN"
            && QuoteRouteResolver.ParseListedOrigins("交货北京重庆，到FRA，20箱3000KGS") == "PEK,PKX,CKG"
            && QuoteRouteResolver.ParseListedOrigins("深圳到LHR，55件479KG") == "SZX",
            "货交/交货缩写城市+货物数据但无询价词也识别为列举起运地；单个城市同样识别");
        const string cargoNoInquiryWord = "货交广深，到AMS，55件，479KG，2.5cbm，13号货好";
        var cargoStep = QuoteDialogue.Apply(new QuoteDialogueState(), cargoNoInquiryWord, new Dictionary<string, object>());
        check(cargoStep.Ready && cargoStep.Calls.Count == 1
            && cargoStep.Calls[0]["origin"].Equals("SZX,CAN")
            && cargoStep.Calls[0]["destination"].Equals("AMS"),
            "真实询价：货交广深无询价词，按 SZX,CAN 双起运地查价");
        var arrivalDay = new DateOnly(2026, 12, 3);
        const string arrivalInquiry = "9PLTS /1732KGS /13.12CBM CDG 尺寸大概都是120x80x150-155 周日可以到上海 帮看看是否一批";
        check(QuoteDeliveryDateResolver.Resolve(arrivalInquiry, arrivalDay) == new DateOnly(2026, 12, 6)
            && QuoteRouteResolver.ParseOrigins(arrivalInquiry) == "PVG,SHA",
            "周日可以到上海同时解析为货好日期与起运地 PVG,SHA");
        var arrivalStep = QuoteDialogue.Apply(new QuoteDialogueState(), arrivalInquiry, new Dictionary<string, object>());
        check(arrivalStep.Ready && arrivalStep.Calls.Count == 1
            && arrivalStep.Calls[0]["origin"].Equals("PVG,SHA")
            && arrivalStep.Calls[0]["destination"].Equals("CDG"),
            "模型不可用时周日可到上海仍按双机场起运地查价");
        check(QuoteDeliveryDateResolver.Resolve("周日可以到上海的价格", arrivalDay) is null
            && QuoteDeliveryDateResolver.Resolve("周日可以飞到上海的价格", arrivalDay) is null
            && QuoteRouteResolver.ParseOrigins("周日可以到上海的价格") is null
            && QuoteRouteResolver.ParseOrigins("周日可以飞到上海的价格") is null,
            "可到上海的价格/可飞到上海的价格仍是目的地询价，不误判起运地和货好时间");
        const string singaporeRequest = "只需要报深圳、广州机场飞到新加坡SIN的空运费即可，不需要考虑始发港和目的港的杂费";
        const string singaporeCargo = "深圳或者广州到新加坡，3托盘/750KG/110*110*155CM，货好时间11号";
        var singaporeFirst = QuoteDialogue.Apply(new QuoteDialogueState(), singaporeRequest, new Dictionary<string, object>());
        var singaporeSecond = QuoteDialogue.Apply(singaporeFirst.State, singaporeCargo, new Dictionary<string, object>());
        check(QuoteIntent.IsExecutionRequest(singaporeRequest)
            && QuoteIntent.IsExecutionRequest(singaporeCargo)
            && QuoteIntent.IsExecutionRequest("深圳或广州到新加坡，预计12月14日到机场，可以按照当前价格查询。3托盘/750KG/5.63cbm")
            && !QuoteIntent.IsExecutionRequest("帮我查询价格是怎么计算的？")
            && !QuoteIntent.IsExecutionRequest("你可以帮我查询价格？")
            && !QuoteIntent.IsExecutionRequest("把刚才的报价精简一下")
            && (string)QuoteInquiryParser.Parse(singaporeRequest)["destination"] == "SIN"
            && singaporeFirst.State.Fields["destination"] == "SIN"
            && singaporeSecond.Ready && singaporeSecond.Calls[0]["origin"].Equals("SZX,CAN")
            && singaporeSecond.Calls[0]["destination"].Equals("SIN")
            && (int)singaporeSecond.Calls[0]["piece"] == 3
            && (double)singaporeSecond.Calls[0]["gross_weight"] == 750,
            "空运费请求和带尺寸货物信息进入同票报价流程，同时保留价格规则咨询为对话");
        var uncertainWeight = QuoteDialogue.Apply(new QuoteDialogueState(),
            "深圳或广州到新加坡，3托盘，600-750KG左右，5.63cbm，按当前价格查询", new Dictionary<string, object>());
        check(!uncertainWeight.Ready && uncertainWeight.Question!.Contains("总毛重")
            && uncertainWeight.State.Fields["destination"] == "SIN",
            "重量区间只确认总毛重，不把区间上限猜作报价重量");
        const string naturalRange = "询空运方案价格，要深圳、广州飞出的，11号珠海提货 3托盘 /600-750KG左右/ 110*110*155 CM 去新加坡 美容仪配件无电池电机";
        var naturalStep = QuoteDialogue.Apply(new QuoteDialogueState(), naturalRange, new Dictionary<string, object>());
        check(QuoteIntent.IsExecutionRequest(naturalRange)
            && QuoteRouteResolver.ParseAlternativeOrigins(naturalRange) == "SZX,CAN"
            && !naturalStep.Ready && naturalStep.Question!.Contains("总毛重")
            && naturalStep.State.Fields["destination"] == "SIN"
            && naturalStep.State.Fields["origin"] == "SZX,CAN",
            "自然语言方案询价含重量区间时进入报价草稿并只确认毛重");
        // Use a date relative to today so this regression does not rot over time.
        var readyDay = QuoteDeliveryDateResolver.Today.AddDays(1);
        var readyFollowupText = $"{readyDay.Month}月{readyDay.Day}日提货,只要机场到机场价格";
        var naturalFollowup = QuoteDialogue.Apply(naturalStep.State,
            readyFollowupText, new Dictionary<string, object>());
        check(ConversationRoute.IsQuoteFollowup(readyFollowupText)
            && !naturalFollowup.Ready && naturalFollowup.Question!.Contains("总毛重")
            && naturalFollowup.State.CustomerMessages.Count == 2
            && naturalFollowup.State.Fields.GetValueOrDefault("delivery_time") == readyDay.ToString("yyyy-MM-dd")
            && naturalFollowup.State.Fields["destination"] == "SIN",
            "待补报价的日期与价格范围回复继续关联同一草稿");
        var boxesInquiry = "10boxes/960kg /6.11cbm 147*99*42 货好 TO BUD 麻烦帮看看价格含仓位";
        var boxesStep = QuoteDialogue.Apply(new QuoteDialogueState(), boxesInquiry, new Dictionary<string, object>());
        check(boxesStep.Ready && (int)boxesStep.Calls[0]["piece"] == 10
            && boxesStep.Calls[0]["destination"].Equals("BUD")
            && Math.Abs((double)boxesStep.Calls[0]["volume"] - 6.11) < 0.000001,
            "10boxes 的完整英文询价通过件数与尺寸校验");
        var ctnStep = QuoteDialogue.Apply(new QuoteDialogueState(), "FMO 97 CTN / 1260 KG / 10.49 CBM", new Dictionary<string, object>());
        check(ctnStep.Ready && ctnStep.Calls[0]["destination"].Equals("FMO")
            && ctnStep.Calls[0]["piece"].Equals(97),
            "单一前置机场码加完整货物数据可直接识别目的地和件数");
        var jfkInquiry = "JFK，4PKGS/590KGS/3.867CBM\n181.8x112x85CMX2,\n307X22X30CM X2., 电子卡内置锂电池";
        var sinInquiry = "SIN 1CASE / 80KG / 0.08CBM (体积重13.36KG) / 船配件 / 68 x 43 x 28 cm";
        var sinFields = QuoteInquiryParser.Parse(sinInquiry);
        var sinStep = QuoteDialogue.Apply(new QuoteDialogueState(), sinInquiry, new Dictionary<string, object>());
        check(QuoteInquiryParser.IsCompleteInquiry(sinInquiry) && sinStep.Ready
            && (string)sinFields["destination"] == "SIN" && (double)sinFields["gross_weight"] == 80
            && (string)sinStep.Calls[0]["destination"] == "SIN"
            && (double)sinStep.Calls[0]["gross_weight"] == 80,
            "体积重另列时仍识别唯一机场码和实际毛重");
        var barePieceInquiry = "SIN 1 / 80KG / 0.08CBM / 船配件 / 68 x 43 x 28 cm";
        var barePieceStep = QuoteDialogue.Apply(new QuoteDialogueState(), barePieceInquiry, new Dictionary<string, object>());
        check(barePieceStep.Ready && (int)barePieceStep.Calls[0]["piece"] == 1
            && (string)barePieceStep.Calls[0]["destination"] == "SIN"
            && (int)QuoteInquiryParser.Parse("到JFK，件数：3，120KG，0.5CBM")["piece"] == 3
            && !QuoteInquiryParser.Parse("到JFK，80KG，0.5CBM，68 x 43 x 28 cm").ContainsKey("piece"),
            "件数单位省略时按件处理，尺寸数字不充当件数");
        const string lowercaseAirportInquiry = "icn 105kg 0.28cbm 4桶";
        var lowercaseAirportStep = QuoteDialogue.Apply(new QuoteDialogueState(), lowercaseAirportInquiry,
            new Dictionary<string, object>());
        check(QuoteIntent.IsStructuredCargo(lowercaseAirportInquiry)
            && QuoteInquiryParser.IsCompleteInquiry(lowercaseAirportInquiry)
            && lowercaseAirportStep.Ready
            && (string)lowercaseAirportStep.Calls[0]["destination"] == "ICN"
            && (int)lowercaseAirportStep.Calls[0]["piece"] == 4
            && !QuoteInquiryParser.Parse("dhl 105kg 0.28cbm 4桶").ContainsKey("destination"),
            "小写唯一机场码的货物询价直接进入报价，非机场缩写不误认");
        var jfkWithoutModel = QuoteDialogue.Apply(new QuoteDialogueState(), jfkInquiry, new Dictionary<string, object>());
        var jfkPatch = QuoteDialogue.ParseModelPatch("{\"fields\":{\"destination\":{\"value\":\"JFK\",\"evidence\":\"JFK\"}}}", jfkInquiry);
        var jfkWithModel = QuoteDialogue.Apply(new QuoteDialogueState(), jfkInquiry, jfkPatch);
        check(!jfkWithoutModel.Ready && jfkWithoutModel.Question!.Contains("Section")
            && QuoteInquiryParser.IsCompleteInquiry(jfkInquiry)
            && !jfkWithModel.Ready && jfkWithModel.Question!.Contains("仅查基础运价")
            && (string)jfkWithModel.State.Fields["destination"] == "JFK"
            && jfkWithModel.State.CargoConditions.Any(x => x.Key == "lithium" && x.Evidence == "锂电池"),
            "完整询价保留机场与货物字段，笼统锂电先确认运输分类");
        var jfkApproved = QuoteDialogue.Apply(jfkWithModel.State, "仅查基础运价", new Dictionary<string, object>());
        check(jfkApproved.Ready && (string)jfkApproved.Calls[0]["destination"] == "JFK"
            && (int)jfkApproved.Calls[0]["piece"] == 4
            && (string)jfkApproved.Calls[0]["cargo_type"] == "锂电"
            && (string)jfkApproved.Calls[0]["all_content"] == jfkInquiry + "\n仅查基础运价",
            "客户确认后保留锂电原文并按锂电类型查询基础运价");
        var sectionTwo = QuoteDialogue.Apply(new QuoteDialogueState(),
            "DOH 2件/500kg/2cbm，第二部分锂电", new Dictionary<string, object>());
        check(sectionTwo.Ready && sectionTwo.Calls[0]["cargo_type"].Equals("锂电")
            && sectionTwo.Calls[0]["all_content"].Equals("DOH 2件/500kg/2cbm，第二部分锂电"),
            "明确第二部分锂电可查询并交由 MCP 按逐条备注确认适用性");
        var lithiumDangerous = QuoteDialogue.Apply(new QuoteDialogueState(),
            "DOH 2件/500kg/2cbm，第二部分锂电危险品", new Dictionary<string, object>());
        check(lithiumDangerous.Ready && lithiumDangerous.Calls[0]["cargo_type"].Equals("锂电"),
            "锂电同时标注危险品时仍按具体锂电货型传输");
        var unOnly = QuoteDialogue.Apply(new QuoteDialogueState(),
            "YVR 1件/282kg/5.645cbm UN3841 CLASS9，请报价", new Dictionary<string, object>());
        check(!unOnly.Ready && unOnly.Question!.Contains("UN 3841")
            && unOnly.Question.Contains("正式运输品名") && !unOnly.Question.Contains("第一部分"),
            "未经核对的 UN 编号和 CLASS9 不被猜成锂电分类");
        var unSection = QuoteDialogue.Apply(unOnly.State, "属于锂电第二部分", new Dictionary<string, object>());
        check(!unSection.Ready && unSection.State.LithiumSection == "II"
            && unSection.Question!.Contains("已记录本票为锂电第二部分")
            && unSection.Question.Contains("UN 3841") && !unSection.Question.Contains("已识别本票条件"),
            "补充第二部分后保留已确认信息并明确指出仍需核对的 UN 编号");
        var correctedUn = QuoteDialogue.Apply(unSection.State, "UN3481", new Dictionary<string, object>());
        check(correctedUn.Ready && correctedUn.State.LithiumSection == "II"
            && correctedUn.Calls[0]["cargo_type"].Equals("锂电")
            && correctedUn.Calls[0].ContainsKey("cargo_filter"),
            "更正为已核对锂电 UN 后沿用第二部分信息查价");
        var knownUn = QuoteDialogue.Apply(new QuoteDialogueState(),
            "YVR 1件/282kg/5.645cbm UN3481 CLASS9，请报价", new Dictionary<string, object>());
        check(!knownUn.Ready && knownUn.Question!.Contains("第一部分")
            && knownUn.State.CargoConditions.Any(x => x.Key == "lithium" && x.Status == "present"),
            "已核对锂电 UN 编号即使没有锂电字样也会追问 Section");
        var knownPi = QuoteDialogue.Apply(new QuoteDialogueState(),
            "YVR 1件/282kg/5.645cbm PI966，请报价", new Dictionary<string, object>());
        check(!knownPi.Ready && knownPi.State.LithiumPi == "966"
            && knownPi.Question!.Contains("第一部分"),
            "已核对的锂电 PI 编号也能触发分类追问，不要求锂电关键词");
        var knownUnConfirmed = QuoteDialogue.Apply(knownUn.State, "第二部分", new Dictionary<string, object>());
        check(knownUnConfirmed.Ready && knownUnConfirmed.Calls[0]["cargo_type"].Equals("锂电")
            && knownUnConfirmed.Calls[0].ContainsKey("cargo_filter"),
            "已核对 UN 和第二部分不再被通用 UN 条件重复拦截");
        var classNinePatch = QuoteDialogue.ParseModelPatch(
            "{\"fields\":{},\"conditions\":[{\"label\":\"CLASS9\",\"status\":\"present\",\"evidence\":\"CLASS9\"}]}",
            "YVR 1件/282kg/5.645cbm UN3481 CLASS9，请报价");
        var classNineInquiry = QuoteDialogue.Apply(new QuoteDialogueState(),
            "YVR 1件/282kg/5.645cbm UN3481 CLASS9，请报价", classNinePatch);
        check(QuoteDialogue.Apply(classNineInquiry.State, "第二部分", new Dictionary<string, object>()).Ready,
            "已核对锂电 UN 对应的 CLASS9 标签不造成第二次通用追问");
        var revisedSection = QuoteDialogue.Apply(knownUnConfirmed.State, "更正为第一部分", new Dictionary<string, object>());
        check(!revisedSection.Ready && revisedSection.Question!.Contains("第一部分锂电"),
            "更正 Section 后按当前草稿状态判断，不沿用历史第二部分放行");
        var sectionTwoPi = QuoteDialogue.Apply(sectionTwo.State, "966", new Dictionary<string, object>());
        check(sectionTwoPi.Ready && sectionTwoPi.State.LithiumPi == "966",
            "客户按追问只回复 PI 数字时可继续本票筛选");
        var lithiumQuestion = QuoteDialogue.Apply(new QuoteDialogueState(),
            "DOH 2件/500kg/2cbm，货物锂电", new Dictionary<string, object>());
        check(!lithiumQuestion.Ready && lithiumQuestion.Question!.Contains("PI")
            && lithiumQuestion.Question.Contains("Section")
            && lithiumQuestion.Question.Contains("第一部分")
            && lithiumQuestion.Question.Contains("第二部分"),
            "笼统锂电先询问已确认的运输分类而非假定适用价格");
        var pi970Question = QuoteDialogue.Apply(new QuoteDialogueState(),
            "BCN,49 CTNS/289 KGS/2.13 CBM\n含锂电 PI970", new Dictionary<string, object>());
        check(!pi970Question.Ready && pi970Question.Calls.Count == 0
            && pi970Question.State.LithiumPi == "970"
            && pi970Question.Question!.Contains("PI970")
            && pi970Question.Question.Contains("第一部分")
            && pi970Question.Question.Contains("第二部分")
            && pi970Question.Question.Contains("？"),
            "已有 PI970 时明确追问 Section，不重复索要 PI 或只给基础运价选项");
        var pi970Confirmed = QuoteDialogue.Apply(pi970Question.State, "第二部分", new Dictionary<string, object>());
        check(pi970Confirmed.Ready && pi970Confirmed.State.LithiumPi == "970"
            && pi970Confirmed.Calls[0].ContainsKey("cargo_filter"),
            "客户补充第二部分后沿用已记录的 PI970 查询");
        var lithiumDetails = QuoteDialogue.Apply(lithiumQuestion.State,
            "Section II，PI966", new Dictionary<string, object>());
        check(lithiumDetails.Ready && lithiumDetails.Calls[0].ContainsKey("cargo_filter"),
            "同票补充的锂电细类进入本地备注筛选");
        var pendingDraft = new QuoteDraft(Guid.NewGuid(), "single", "", "cargo-user");
        pendingDraft.Save("{}");
        pendingDraft.BeginQuote();
        pendingDraft.RequireCargoDetails("[]");
        pendingDraft.Save("{\"LithiumPi\":\"966\"}");
        pendingDraft.BeginQuote();
        pendingDraft.Complete();
        check(pendingDraft.Status == "quoted" && pendingDraft.PendingQuoteJson.Length == 0,
            "货物条件待补时草稿可继续，完成报价后清理临时报价快照");
        var batteryOnly = QuoteDialogue.Apply(new QuoteDialogueState(), "LAX 2件/80kg/0.3cbm，货物带电", new Dictionary<string, object>());
        check(batteryOnly.Ready && batteryOnly.Calls[0]["cargo_type"].Equals("带电")
            && QuoteDialogue.Apply(new QuoteDialogueState(), "LAX 2件/80kg/0.3cbm，普货", new Dictionary<string, object>()).Ready,
            "单一明确货型直接按现有 MCP 枚举询价，普通结构化询价保持原路径");
        var special = QuoteDialogue.Apply(new QuoteDialogueState(), "LAX 2件/80kg/0.3cbm，液体带磁", new Dictionary<string, object>());
        check(!special.Ready && special.Question!.Contains("液体") && special.Question.Contains("磁性")
            && special.State.CargoConditions.Count(x => x.Status == "present") == 2,
            "多个无法由 MCP 表达的条件同时保留证据并提示边界");
        var specialApproved = QuoteDialogue.Apply(special.State, "仅查基础运价", new Dictionary<string, object>());
        check(specialApproved.Ready && !specialApproved.Calls[0].ContainsKey("cargo_type")
            && specialApproved.Calls[0]["all_content"].Equals("LAX 2件/80kg/0.3cbm，液体带磁\n仅查基础运价"),
            "客户确认基础参考价后不伪造货型，MCP 保留本票原文");
        var conflictingKinds = QuoteDialogue.Apply(new QuoteDialogueState(),
            "LAX 2件/80kg/0.3cbm，带电并需温控", new Dictionary<string, object>());
        check(!conflictingKinds.Ready && conflictingKinds.Question!.Contains("多种货型")
            && !conflictingKinds.State.Fields.ContainsKey("cargo_type"),
            "多种同时存在的货型不压成单个 MCP cargo_type");
        var ecigInquiry = QuoteDialogue.Apply(new QuoteDialogueState(),
            "CAN-LHR,2PLT，350KG，1.5CBM， 电子烟", new Dictionary<string, object>());
        check(!ecigInquiry.Ready && ecigInquiry.Calls.Count == 0
            && ecigInquiry.Question!.Contains("电子烟") && ecigInquiry.Question.Contains("带电")
            && ecigInquiry.Question.Contains("不带电") && ecigInquiry.Question.Contains("仅查基础运价")
            && !ecigInquiry.State.Fields.ContainsKey("cargo_type")
            && ecigInquiry.State.AwaitingEcigChoice,
            "电子烟含电与否影响货型，先追问不静默按空货型询价");
        var ecigPowered = QuoteDialogue.Apply(ecigInquiry.State, "带电", new Dictionary<string, object>());
        check(ecigPowered.Ready && ecigPowered.Calls[0]["cargo_type"].Equals("带电")
            && !ecigPowered.State.AwaitingEcigChoice
            && !ecigPowered.State.CargoConditions.Any(x => x.Key == "ecig")
            && !ecigPowered.Calls[0].ContainsKey("cargo_filter"),
            "电子烟确认带电后按带电货询价，锂电细类不触发 Section 追问");
        var ecigUnpowered = QuoteDialogue.Apply(
            QuoteDialogue.Apply(new QuoteDialogueState(), "CAN-LHR,2PLT，350KG，1.5CBM， 电子烟", new Dictionary<string, object>()).State,
            "不带电", new Dictionary<string, object>());
        check(ecigUnpowered.Ready && ecigUnpowered.Calls[0]["cargo_type"].Equals("普货")
            && !ecigUnpowered.State.AwaitingEcigChoice
            && !ecigUnpowered.State.CargoConditions.Any(x => x.Key == "ecig"),
            "电子烟确认不带电后按普货询价");
        var ecigBaseRate = QuoteDialogue.Apply(
            QuoteDialogue.Apply(new QuoteDialogueState(), "CAN-LHR,2PLT，350KG，1.5CBM， 电子烟", new Dictionary<string, object>()).State,
            "仅查基础运价", new Dictionary<string, object>());
        check(ecigBaseRate.Ready && !ecigBaseRate.Calls[0].ContainsKey("cargo_type")
            && ecigBaseRate.Calls[0]["base_rate_only"].Equals(true),
            "电子烟无法确认时可退回基础参考价，不伪造货型");
        var ecigDirectPowered = QuoteDialogue.Apply(new QuoteDialogueState(),
            "CAN-LHR,2PLT，350KG，1.5CBM， 电子烟 含电池", new Dictionary<string, object>());
        check(ecigDirectPowered.Ready && ecigDirectPowered.Calls[0]["cargo_type"].Equals("带电"),
            "电子烟同句明确含电池时直接按带电询价，无需重复追问");
        var ecigDirectUnpowered = QuoteDialogue.Apply(new QuoteDialogueState(),
            "CAN-LHR,2PLT，350KG，1.5CBM， 不带电的电子烟", new Dictionary<string, object>());
        check(ecigDirectUnpowered.Ready && ecigDirectUnpowered.Calls[0]["cargo_type"].Equals("普货"),
            "电子烟同句明确不带电时直接按普货询价，无需重复追问");
        var customsExpress = QuoteDialogue.Apply(new QuoteDialogueState(),
            "PRG,49 PLT/400 KGS/4.13 CBM，货好时间15号，要鄂州出发的方案，快件货", new Dictionary<string, object>());
        check(customsExpress.Ready && customsExpress.Calls[0]["customs"].Equals("快件"),
            "快件货按报关方式快件透传给 MCP");
        var customsCode = QuoteDialogue.Apply(new QuoteDialogueState(),
            "LAX 2件/80kg/0.3cbm，9610报关", new Dictionary<string, object>());
        check(customsCode.Ready && customsCode.Calls[0]["customs"].Equals("9610"),
            "9610 报关识别为 customs=9610");
        var customsEcom = QuoteDialogue.Apply(new QuoteDialogueState(),
            "LAX 2件/80kg/0.3cbm，跨境电商", new Dictionary<string, object>());
        check(!customsEcom.Ready && customsEcom.Calls.Count == 0
            && customsEcom.Question!.Contains("9610") && customsEcom.Question.Contains("快件")
            && customsEcom.State.AwaitingCustomsChoice,
            "只说跨境电商时先追问报关方式，不静默留空查价");
        var customsEcomResolved = QuoteDialogue.Apply(customsEcom.State, "9610", new Dictionary<string, object>());
        check(customsEcomResolved.Ready && customsEcomResolved.Calls[0]["customs"].Equals("9610")
            && !customsEcomResolved.State.AwaitingCustomsChoice,
            "跨境电商追问后确认 9610 再查价");
        var customsDeclined = QuoteDialogue.Apply(
            QuoteDialogue.Apply(new QuoteDialogueState(), "LAX 2件/80kg/0.3cbm，跨境电商", new Dictionary<string, object>()).State,
            "一般贸易", new Dictionary<string, object>());
        check(customsDeclined.Ready && !customsDeclined.Calls[0].ContainsKey("customs")
            && !customsDeclined.State.AwaitingCustomsChoice && customsDeclined.State.CustomsClarified,
            "客户明确非枚举报关方式后不再追问，也不填 customs");
        var customsClear = QuoteDialogue.Apply(
            QuoteDialogue.Apply(new QuoteDialogueState(), "LAX 2件/80kg/0.3cbm，快件报关", new Dictionary<string, object>()).State,
            "不按快件报关", new Dictionary<string, object>());
        check(customsClear.Ready && !customsClear.Calls[0].ContainsKey("customs"),
            "取消快件报关后本票不再携带 customs");
        var customsBoth = QuoteDialogue.Apply(new QuoteDialogueState(),
            "LAX 2件/80kg/0.3cbm，快件还是9610", new Dictionary<string, object>());
        check(!customsBoth.Ready && customsBoth.State.AwaitingCustomsChoice,
            "快件与 9610 同时出现且未取舍时追问");
        var customsBaseRate = QuoteDialogue.Apply(
            QuoteDialogue.Apply(new QuoteDialogueState(), "LAX 2件/80kg/0.3cbm，跨境电商", new Dictionary<string, object>()).State,
            "仅查基础运价", new Dictionary<string, object>());
        check(customsBaseRate.Ready && customsBaseRate.Calls[0]["base_rate_only"].Equals(true)
            && !customsBaseRate.Calls[0].ContainsKey("customs"),
            "仅查基础运价时不追问报关方式");
        var uncertainBattery = QuoteDialogue.Apply(new QuoteDialogueState(),
            "LAX 2件/80kg/0.3cbm，可能带电", new Dictionary<string, object>());
        check(!uncertainBattery.Ready && uncertainBattery.Question!.Contains("尚未确认")
            && !uncertainBattery.State.Fields.ContainsKey("cargo_type"),
            "可能或疑似的货物条件不当作已确认货型传给 MCP");
        var uncertainApproval = QuoteDialogue.Apply(uncertainBattery.State, "仅查基础运价", new Dictionary<string, object>());
        check(!uncertainApproval.Ready && uncertainApproval.Question!.Contains("请确认本票货物条件")
            && !QuoteDialogue.Apply(new QuoteDialogueState(), "LAX 2件/80kg/0.3cbm，是不是普货",
                new Dictionary<string, object>()).Ready,
            "基础运价许可不能绕过货物条件歧义，询问句也不能当作已确认普货");
        var removedBattery = QuoteDialogue.Apply(batteryOnly.State, "更正：不带电", new Dictionary<string, object>());
        check(removedBattery.Ready && !removedBattery.Calls[0].ContainsKey("cargo_type")
            && removedBattery.State.CargoConditions.Any(x => x.Key == "battery" && x.Status == "absent"),
            "后续否定会撤销同票的带电条件，不推断成普货");
        var lithiumRemoved = QuoteDialogue.Apply(jfkWithoutModel.State, "更正为无电池", new Dictionary<string, object>());
        check(lithiumRemoved.Ready && !lithiumRemoved.Calls[0].ContainsKey("cargo_type")
            && !lithiumRemoved.State.CargoConditions.Any(x => x.Key == "lithium" && x.Status == "present"),
            "明确更正为无电池时撤销旧锂电细类及带电分类");
        var changedAfterApproval = QuoteDialogue.Apply(specialApproved.State, "更正为液体且易碎", new Dictionary<string, object>());
        check(!changedAfterApproval.Ready && changedAfterApproval.Question!.Contains("易碎")
            && !changedAfterApproval.State.BaseRateApproved,
            "基础参考价确认只适用于原条件，新增特殊条件需重新确认");
        var unsupportedModelCargo = QuoteDialogue.ParseModelPatch(
            "{\"fields\":{\"cargo_type\":{\"value\":\"普货\",\"evidence\":\"锂电池\"}}}", "锂电池");
        check(!unsupportedModelCargo.ContainsKey("cargo_type")
            && QuoteDialogue.ParseModelPatch("{\"fields\":{\"cargo_type\":{\"value\":\"带电\",\"evidence\":\"锂电池\"}}}", "锂电池")["cargo_type"].Equals("带电"),
            "模型货型值必须与当前消息的证据语义一致");
        var novelInquiry = "LAX 2件/80kg/0.3cbm，需防潮处理";
        var novelPatch = QuoteDialogue.ParseModelPatch(
            "{\"fields\":{},\"conditions\":[{\"label\":\"防潮\",\"status\":\"present\",\"evidence\":\"需防潮处理\"}]}", novelInquiry);
        var novelStep = QuoteDialogue.Apply(new QuoteDialogueState(), novelInquiry, novelPatch);
        check(!novelStep.Ready && novelStep.Question!.Contains("防潮")
            && novelStep.State.CargoConditions.Any(x => x.Key == "other:防潮" && x.Evidence == "需防潮处理"),
            "模型可提出词表外且有原文证据的承运条件，只用于提示边界");
        var novelRemoved = QuoteDialogue.Apply(novelStep.State, "不用防潮了",
            QuoteDialogue.ParseModelPatch("{\"fields\":{},\"conditions\":[{\"label\":\"防潮\",\"status\":\"absent\",\"evidence\":\"不用防潮\"}]}", "不用防潮了"));
        check(novelRemoved.Ready && !novelRemoved.Calls[0].ContainsKey("cargo_type")
            && novelRemoved.State.CargoConditions.Any(x => x.Key == "other:防潮" && x.Status == "absent"),
            "模型识别到同一特殊条件的明确撤销后允许继续基础询价");
        check(!QuoteDialogue.ParseModelPatch("{\"fields\":{},\"conditions\":[{\"label\":\"防潮\",\"status\":\"present\",\"evidence\":\"不存在\"}]}", novelInquiry).ContainsKey("__conditions")
            && !QuoteDialogue.ParseModelPatch("{\"fields\":{},\"conditions\":[{\"label\":\"防潮\",\"status\":\"present\",\"evidence\":\"LAX\"}]}", novelInquiry).ContainsKey("__conditions"),
            "模型特殊条件拒绝没有当前原文证据和仅用机场码作证据的输出");
        check((string)QuoteInquiryParser.Parse("4PKG/590KG/3.867CBM。JFK 电子卡内置锂电池")["destination"] == "JFK"
            && !QuoteInquiryParser.Parse("4PKG/590KG/3.867CBM 从JFK发").ContainsKey("destination")
            && !QuoteInquiryParser.Parse("4PKG/590KG/3.867CBM JFK LHR").ContainsKey("destination")
            && !QuoteInquiryParser.Parse("4PKG/590KG/3.867CBM 125PSC").ContainsKey("destination"),
            "唯一机场码识别不依赖位置，明确起运地、多机场和包装缩写不推断");
        check(QuoteDialogue.Apply(new QuoteDialogueState(), "FMO 97 CTN / 1260 KG / 10.49 CBM，28日ready",
                new Dictionary<string, object>()).Ready
            && QuoteInquiryParser.IsCompleteInquiry("FMO 97 CTN / 1260 KG / 10.49 CBM，28日ready"),
            "带备货日期的前置机场询价直接进入报价队列");
        check(!QuoteDialogue.Apply(new QuoteDialogueState(), "SZX 97 CTN / 1260 KG / 10.49 CBM",
                new Dictionary<string, object>()).Ready
            && !QuoteDialogue.Apply(new QuoteDialogueState(), "FMO LHR 97 CTN / 1260 KG / 10.49 CBM",
                new Dictionary<string, object>()).Ready,
            "常用起运机场或多个机场码不按前置目的地猜测");
        check((int)QuoteInquiryParser.Parse("3 drums 50kg 1cbm to LHR")["piece"] == 3
            && (int)QuoteInquiryParser.Parse("4 PKG 50kg 1cbm to LHR")["piece"] == 4
            && (int)QuoteInquiryParser.Parse("2袋50kg1cbm到LHR")["piece"] == 2,
            "常见中英文货运件数单位共用同一识别规则");
        var packageList = "TO IST 19 packages/489KG/3.46CBM 1:141\n"
            + "65 X 55 X 18 cm – 4 pcs\n63 x 57 x 28 cm – 2 pcs\n50 x 58 x 30 cm – 1 pc\n"
            + "57 x 48 x 51 cm – 1 pc\n39 x 36 x 10 cm – 4 pcs\n37 x 27 x 6 cm – 4 pcs\n"
            + "120 x 80 x 64 cm – 1 pc\n114 x 72 x 127 cm – 2 pcs";
        var packageStep = QuoteDialogue.Apply(new QuoteDialogueState(), packageList, new Dictionary<string, object>());
        check(packageStep.Ready && (int)packageStep.Calls[0]["piece"] == 19
            && (string)packageStep.Calls[0]["destination"] == "IST"
            && Math.Abs((double)packageStep.Calls[0]["volume"] - 3.46) < 0.000001,
            "首行 packages 总件数与后续 pc/pcs 尺寸明细一致时可报价");
        var mismatchedPackages = QuoteDialogue.Apply(new QuoteDialogueState(), packageList.Replace("127 cm – 2 pcs", "127 cm – 1 pcs"), new Dictionary<string, object>());
        check(!mismatchedPackages.Ready && mismatchedPackages.Question!.Contains("尺寸清单件数"),
            "首行总件数与 pc/pcs 明细合计不符时仍要求确认");
        var ambiguousUnits = QuoteDialogue.Apply(new QuoteDialogueState(), "125BX/1525KG/7.5CBM MAD 1:203 货12月3日好，请报价", new Dictionary<string, object>());
        check(!ambiguousUnits.Ready && ambiguousUnits.Question!.Contains("125BX 中的单位")
            && !ambiguousUnits.Question.Contains("目的地") && !ambiguousUnits.Question.Contains("总件数")
            && ambiguousUnits.State.Fields["destination"] == "MAD",
            "货物数据后的唯一机场码可识别，陌生件数缩写仍需确认");
        var confirmedMad = QuoteDialogue.Apply(ambiguousUnits.State, "是MAD，125件", new Dictionary<string, object>());
        check(confirmedMad.Ready && (string)confirmedMad.Calls[0]["destination"] == "MAD"
            && (int)confirmedMad.Calls[0]["piece"] == 125,
            "客户确认机场及件数后沿用本票重量体积并完成询价");
        var anotherUnknown = QuoteDialogue.Apply(new QuoteDialogueState(), "8TOTES/200KG/1CBM LHR 请报价", new Dictionary<string, object>());
        check(!anotherUnknown.Ready && anotherUnknown.Question!.Contains("8TOTES 中的单位")
            && !anotherUnknown.Question.Contains("目的地") && anotherUnknown.State.Fields["destination"] == "LHR",
            "陌生包装单位需追问，货物数据后的唯一机场码不重复追问");
        var shortRoute = QuoteDialogue.Apply(new QuoteDialogueState(), "5CTN/0.3CBM/78KG MAD 货好时间 2号", new Dictionary<string, object>());
        check(shortRoute.Ready && (string)shortRoute.Calls[0]["destination"] == "MAD"
            && (int)shortRoute.Calls[0]["piece"] == 5,
            "模型不可用时，货物数据后单一机场码的完整询价仍可报价");
        var quoteDay = new DateOnly(2026, 12, 3);
        var dateChecks = new Dictionary<string, bool> {
            ["6号货好"] = QuoteDeliveryDateResolver.Resolve("6号货好", quoteDay) == new DateOnly(2026, 12, 6),
            ["货12月5号好"] = QuoteDeliveryDateResolver.Resolve("货12月5号好", quoteDay) == new DateOnly(2026, 12, 5),
            ["货12月5日好"] = QuoteDeliveryDateResolver.Resolve("货12月5日好", quoteDay) == new DateOnly(2026, 12, 5),
            ["12月5号货好"] = QuoteDeliveryDateResolver.Resolve("12月5号货好", quoteDay) == new DateOnly(2026, 12, 5),
            ["货好时间12月5号"] = QuoteDeliveryDateResolver.Resolve("货好时间12月5号", quoteDay) == new DateOnly(2026, 12, 5),
            ["28日ready"] = QuoteDeliveryDateResolver.Resolve("28日ready", quoteDay) == new DateOnly(2026, 12, 28),
            ["货好日期：2026-12-05"] = QuoteDeliveryDateResolver.Resolve("货好日期：2026-12-05", quoteDay) == new DateOnly(2026, 12, 5),
            ["货好 12/5"] = QuoteDeliveryDateResolver.Resolve("货好 12/5", quoteDay) == new DateOnly(2026, 12, 5),
            ["12.5货齐"] = QuoteDeliveryDateResolver.Resolve("12.5货齐", quoteDay) == new DateOnly(2026, 12, 5),
            ["十二月五号货好"] = QuoteDeliveryDateResolver.Resolve("十二月五号货好", quoteDay) == new DateOnly(2026, 12, 5),
            ["六号可提货"] = QuoteDeliveryDateResolver.Resolve("六号可提货", quoteDay) == new DateOnly(2026, 12, 6),
            ["12月11日提货"] = QuoteDeliveryDateResolver.Resolve("12月11日提货", quoteDay) == new DateOnly(2026, 12, 11),
            ["11号珠海提货"] = QuoteDeliveryDateResolver.Resolve("11号珠海提货", quoteDay) == new DateOnly(2026, 12, 11),
            ["11号在珠海仓提货"] = QuoteDeliveryDateResolver.Resolve("11号在珠海仓提货", quoteDay) == new DateOnly(2026, 12, 11),
            ["明天备好"] = QuoteDeliveryDateResolver.Resolve("明天备好", quoteDay) == new DateOnly(2026, 12, 4),
            ["下月6号货好"] = QuoteDeliveryDateResolver.Resolve("下月6号货好", quoteDay) == new DateOnly(2027, 1, 6),
            ["货好日期改成12月6日"] = QuoteDeliveryDateResolver.Resolve("货好日期改成12月6日", quoteDay) == new DateOnly(2026, 12, 6),
            ["货在1月2号好"] = QuoteDeliveryDateResolver.Resolve("货在1月2号好", new DateOnly(2026, 12, 31)) == new DateOnly(2027, 1, 2),
            ["2号货好"] = QuoteDeliveryDateResolver.Resolve("2号货好", new DateOnly(2026, 12, 31)) == new DateOnly(2027, 1, 2),
            ["30号货好"] = QuoteDeliveryDateResolver.Resolve("30号货好", new DateOnly(2026, 2, 28)) == new DateOnly(2026, 3, 30),
            ["31号货好"] = QuoteDeliveryDateResolver.Resolve("31号货好", new DateOnly(2026, 11, 30)) == new DateOnly(2026, 12, 31),
            ["下周一货好"] = QuoteDeliveryDateResolver.Resolve("下周一货好", quoteDay) == new DateOnly(2026, 12, 7),
            ["下个星期三货好"] = QuoteDeliveryDateResolver.Resolve("下个星期三货好", quoteDay) == new DateOnly(2026, 12, 9),
            ["货好时间下周5"] = QuoteDeliveryDateResolver.Resolve("货好时间下周5", quoteDay) == new DateOnly(2026, 12, 11),
            ["下周日ready"] = QuoteDeliveryDateResolver.Resolve("下周日ready", quoteDay) == new DateOnly(2026, 12, 13),
            ["下下周一货好"] = QuoteDeliveryDateResolver.Resolve("下下周一货好", quoteDay) == new DateOnly(2026, 12, 14),
            ["周一货好(最近未来)"] = QuoteDeliveryDateResolver.Resolve("周一货好", quoteDay) == new DateOnly(2026, 12, 7),
            ["礼拜五可提货(最近未来)"] = QuoteDeliveryDateResolver.Resolve("礼拜五可提货", quoteDay) == new DateOnly(2026, 12, 4),
            ["下周一(周日基准)"] = QuoteDeliveryDateResolver.Resolve("下周一货好", new DateOnly(2026, 12, 13)) == new DateOnly(2026, 12, 14),
            ["下周一或者下周三货好(取紧邻货好)"] = QuoteDeliveryDateResolver.Resolve("下周一或者下周三货好", quoteDay) == new DateOnly(2026, 12, 9)
        };
        check(dateChecks.Values.All(x => x), "货好日期统一识别日号、语序、英文 ready 和跨月跨年：" + string.Join("、", dateChecks.Where(x => !x.Value).Select(x => x.Key)));
        check(QuoteDeliveryDateResolver.Resolve("货12月2号好", quoteDay) is null
            && QuoteDeliveryDateResolver.Resolve("货2月30号好", quoteDay) is null
            && QuoteDeliveryDateResolver.Resolve("30号货好", new DateOnly(2026, 1, 31)) is null
            && QuoteDeliveryDateResolver.Resolve("航班12月5号，货好了", quoteDay) is null
            && QuoteDeliveryDateResolver.Resolve("价格12月5号失效", quoteDay) is null
            && QuoteDeliveryDateResolver.Resolve("预计货12月5号好", quoteDay) is null
            && QuoteDeliveryDateResolver.Resolve("货预计12月5号好", quoteDay) is null
            && QuoteDeliveryDateResolver.Resolve("明天航班起飞", quoteDay) is null
            && QuoteDeliveryDateResolver.Resolve("11号如果珠海提货", quoteDay) is null
            && QuoteDeliveryDateResolver.Resolve("11号航班，珠海提货", quoteDay) is null
            && QuoteDeliveryDateResolver.Resolve("5号货好，6号货好", quoteDay) is null
            && QuoteDeliveryDateResolver.Resolve("下周一航班起飞", quoteDay) is null
            && QuoteDeliveryDateResolver.Resolve("周一的价格失效", quoteDay) is null
            && QuoteDeliveryDateResolver.Resolve("预计下周一货好", quoteDay) is null,
            "不把无关、无效、含糊或冲突的日期填入货好时间");
        var actualReadyDate = QuoteDeliveryDateResolver.Today.AddDays(2);
        var actualReadyInquiry = $"200CARTONS/3200KGS/11.2CBM TO AMS 1:286 货{actualReadyDate.Month}月{actualReadyDate.Day}号好";
        var actualReadyQuote = QuoteDialogue.Apply(new QuoteDialogueState(), actualReadyInquiry, new Dictionary<string, object>());
        check(actualReadyQuote.Ready && actualReadyQuote.Calls[0]["delivery_time"].Equals(actualReadyDate.ToString("yyyy-MM-dd"))
            && actualReadyQuote.Calls[0]["all_content"].Equals(actualReadyInquiry),
            "真实格式询价在模型不可用时仍把货好日期传入 MCP，保留完整原文");
        var pickupDay = QuoteDeliveryDateResolver.Today.AddDays(7);
        var pickupInquiry = $"询空运方案价格，要深圳、广州飞出的，{pickupDay.Day}号珠海提货   3托盘 /750KG/  110*110*155cm 去新加坡  美容仪配件无电池电机.";
        var pickupQuote = QuoteDialogue.Apply(new QuoteDialogueState(), pickupInquiry, new Dictionary<string, object>());
        check(pickupQuote.Ready && pickupQuote.Calls[0]["delivery_time"].Equals(pickupDay.ToString("yyyy-MM-dd"))
            && pickupQuote.Calls[0]["origin"].Equals("SZX,CAN")
            && pickupQuote.Calls[0]["destination"].Equals("SIN"),
            "提货日期与地点相邻时仍透传货好时间，保持原询价航线解析");
        var incorrectModelDate = QuoteDialogue.ParseModelPatch("{\"fields\":{\"delivery_time\":{\"value\":\"2026-12-06\",\"evidence\":\"货12月5号好\"}}}", "货12月5号好");
        check(!incorrectModelDate.ContainsKey("delivery_time"), "模型给出的货好日期与客户原文不一致时拒绝");
        var weekdayBase = QuoteDeliveryDateResolver.Today;
        var weekdayIso = weekdayBase.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)weekdayBase.DayOfWeek;
        var nextMonday = weekdayBase.AddDays(1 - weekdayIso).AddDays(7);
        var weekdayInquiry = "TO CDG 下周一货好\n10plt/7500kg/120*100*150cm  18CBM  1:416\n要广州方案";
        var weekdayQuote = QuoteDialogue.Apply(new QuoteDialogueState(), weekdayInquiry, new Dictionary<string, object>());
        check(weekdayQuote.Ready && weekdayQuote.Calls[0]["delivery_time"].Equals(nextMonday.ToString("yyyy-MM-dd"))
            && weekdayQuote.Calls[0]["destination"].Equals("CDG") && weekdayQuote.Calls[0]["piece"].Equals(10),
            "真实询价中的下周一按ISO周折算为货好日期并传给MCP");
        var weekdayPatch = QuoteDialogue.ParseModelPatch("{\"fields\":{\"delivery_time\":{\"value\":\"" + nextMonday.ToString("yyyy-MM-dd") + "\",\"evidence\":\"下周一货好\"}}}", weekdayInquiry);
        check(weekdayPatch.ContainsKey("delivery_time"), "模型按ISO周换算的下周一日期与解析器一致时接受");
        var readyDraft = new QuoteDialogueState { Fields = new() { ["delivery_time"] = actualReadyDate.ToString("yyyy-MM-dd") } };
        var withdrawnDate = QuoteDialogue.Apply(readyDraft, "货好时间不确定", new Dictionary<string, object>());
        check(!withdrawnDate.State.Fields.ContainsKey("delivery_time"), "同票撤销货好时间时清理旧日期，避免继续传递过期参数");
        var destinationFollowUp = QuoteDialogue.Apply(new QuoteDialogueState(),
            "5CTN/0.3CBM/78KG 麻烦帮看看CA,O3价格", new Dictionary<string, object>());
        var destinationCompleted = QuoteDialogue.Apply(destinationFollowUp.State, "FRA", new Dictionary<string, object>());
        check(!destinationFollowUp.Ready && destinationFollowUp.Question!.Contains("目的地机场")
            && destinationCompleted.Ready && destinationCompleted.Calls[0]["destination"].Equals("FRA")
            && destinationCompleted.Calls[0]["all_content"].Equals("5CTN/0.3CBM/78KG 麻烦帮看看CA,O3价格\nFRA"),
            "缺目的地的本票接受单独机场码补充并保留原文");
        var anotherDestinationFollowUp = QuoteDialogue.Apply(new QuoteDialogueState(),
            "5CTN/0.3CBM/78KG 麻烦帮看看CA,O3价格", new Dictionary<string, object>());
        check(!QuoteDialogue.Apply(anotherDestinationFollowUp.State, "DHL", new Dictionary<string, object>()).Ready
            && !QuoteDialogue.Apply(new QuoteDialogueState(), "FRA", new Dictionary<string, object>()).Ready,
            "无待补本票或非机场缩写不会单独触发报价");
        var multipleAirports = QuoteDialogue.Apply(new QuoteDialogueState(), "5CTN/0.3CBM/78KG SZX MAD 请报价", new Dictionary<string, object>());
        check(!multipleAirports.Ready && !multipleAirports.State.Fields.ContainsKey("destination")
            && !QuoteDialogue.Apply(new QuoteDialogueState(), "5CTN/0.3CBM/78KG 从MAD发", new Dictionary<string, object>()).Ready,
            "多机场码或明确起运地表述不猜测目的地");
        check(!QuoteDialogue.Apply(new QuoteDialogueState(), "5CTN/0.3CBM/78KG DHL 请报价", new Dictionary<string, object>()).Ready,
            "常见物流公司缩写不被当作目的地机场");
        var explicitMad = "5CTN/0.3CBM/78KG 到MAD 麻烦帮看看CA量飞价格";
        var explicitMadStep = QuoteDialogue.Apply(new QuoteDialogueState(), explicitMad, new Dictionary<string, object>());
        check(explicitMadStep.Ready && (string)explicitMadStep.Calls[0]["destination"] == "MAD"
            && (int)explicitMadStep.Calls[0]["piece"] == 5,
            "明确写到 MAD 的完整询价直接进入报价");
        var previousInquiry = QuoteDialogue.Apply(new QuoteDialogueState(), "目的地 BUD，10箱960kg6.11cbm", new Dictionary<string, object>());
        check(QuoteDialogue.StartsNewTicket("125BX/1525KG/7.5CBM MAD 请报价", previousInquiry.State)
            && QuoteDialogue.Apply(new QuoteDialogueState(), "125BX/1525KG/7.5CBM MAD 请报价", new Dictionary<string, object>()).Question!.Contains("125BX 中的单位"),
            "新票含陌生单位时不继承上一票的件数和体积");
        var englishInquiry = "1 Pallet(s), 150cm × 140cm × 90cm, 445 KG  1.89CBM  to LHR";
        var englishStep = QuoteDialogue.Apply(new QuoteDialogueState(), englishInquiry, new Dictionary<string, object>());
        check(englishStep.Ready && (string)englishStep.Calls[0]["destination"] == "LHR"
            && (int)englishStep.Calls[0]["piece"] == 1 && (double)englishStep.Calls[0]["gross_weight"] == 445
            && Math.Abs((double)englishStep.Calls[0]["volume"] - 1.89) < 0.000001,
            "英文 to 机场码完整询价不依赖模型即可查价");
        check((string)QuoteInquiryParser.Parse("To ALA，2件150KG，1.5CBM")["destination"] == "ALA"
            && !QuoteInquiryParser.Parse("Toronto，2件150KG，1.5CBM").ContainsKey("destination"),
            "英文 To 机场码可识别，普通英文单词不误判为目的地");
        check(QuoteInquiryParser.IsCompleteInquiry(englishInquiry)
            && QuoteInquiryParser.IsCompleteInquiry("PVG-LAX 14plts/3262kg/28.64cbm\n1.1*1.2*1.55*14")
            && QuoteInquiryParser.IsCompleteInquiry("PVG-LAX\nPVG-LAX 14plts/3262kg/28.64cbm\n1.1*1.2*1.55*14")
            && !QuoteInquiryParser.IsCompleteInquiry("PVG-LAX\nPVG-SFO 14plts/3262kg/28.64cbm")
            && !QuoteInquiryParser.IsCompleteInquiry("PVG-PEK-LAX 14plts/3262kg/28.64cbm")
            && QuoteInquiryParser.IsCompleteInquiry("5件，200KG，1.5cbm，LEJ，")
            && QuoteInquiryParser.IsCompleteInquiry("5件，200KG，1.5cbm，LEJ，请报价")
            && !QuoteInquiryParser.IsCompleteInquiry("5件，200KG，1.5cbm，SZX LEJ")
            && !QuoteInquiryParser.IsCompleteInquiry("5件，200KG，1.5cbm，从LEJ发")
            && !QuoteInquiryParser.IsCompleteInquiry("5件，200KG，1.5cbm，DHL")
            && !QuoteInquiryParser.IsCompleteInquiry("订阅 LHR 轨迹，2件150KG，1.5CBM")
            && !QuoteInquiryParser.IsCompleteInquiry("to LHR，2件150KG"),
            "完整询价可直达报价，轨迹指令与缺项询价仍走原分流");
        var hyphenRoute = QuoteDialogue.Apply(new QuoteDialogueState(), "PVG-LAX\nPVG-LAX 14plts/3262kg/28.64cbm\n1.1*1.2*1.55*14", new Dictionary<string, object>());
        check(hyphenRoute.Ready && hyphenRoute.Calls[0]["origin"].Equals("PVG")
            && hyphenRoute.Calls[0]["destination"].Equals("LAX") && hyphenRoute.Calls[0]["piece"].Equals(14),
            "重复一致的连字符机场航线识别起运地和目的地并保留货物字段");
        var shorthandStep = QuoteDialogue.Apply(new QuoteDialogueState(), shorthand, new Dictionary<string, object>());
        check(shorthandStep.Ready && shorthandStep.Calls.Count == 1
            && shorthandStep.Calls[0]["origin"].Equals("SZX,CAN")
            && Math.Abs((double)shorthandStep.Calls[0]["volume"] - 2.496) < 0.000001
            && !shorthandStep.Calls[0].ContainsKey("delivery_time") && !shorthandStep.Calls[0].ContainsKey("cargo_type"),
            "完整简写询价将两个起运地合并到一次调用，不猜测货好日期和货型");
        var airportListStep = QuoteDialogue.Apply(new QuoteDialogueState(),
            "1 Pallet(s), 150cm × 140cm × 90cm, 445 KG 1.89CBM SZX,CAN to LHR", new Dictionary<string, object>());
        check(airportListStep.Ready && airportListStep.Calls.Count == 1
            && airportListStep.Calls[0]["origin"].Equals("SZX,CAN")
            && airportListStep.Calls[0]["destination"].Equals("LHR"),
            "逗号分隔的机场列表不会被靠近目的地的单机场覆盖");
        var twoDestinations = QuoteDialogue.Apply(new QuoteDialogueState(),
            "PVG-FRA/AMS,49 CTNS/289 KGS/2.13 CBM", new Dictionary<string, object>());
        check(twoDestinations.Ready && twoDestinations.Calls.Count == 2
            && twoDestinations.Calls[0]["origin"].Equals("PVG")
            && twoDestinations.Calls[0]["destination"].Equals("FRA")
            && twoDestinations.Calls[1]["destination"].Equals("AMS")
            && twoDestinations.Calls.All(call => call["piece"].Equals(49)
                && call["gross_weight"].Equals(289d) && call["volume"].Equals(2.13d)),
            "单起运地多目的地按目的地分别请求并共享本票货量");
        var destinationOnlyList = QuoteDialogue.Apply(new QuoteDialogueState(),
            "目的地FRA/AMS，49 CTNS/289 KGS/2.13 CBM", new Dictionary<string, object>());
        check(destinationOnlyList.Ready && destinationOnlyList.Calls.Count == 2
            && destinationOnlyList.Calls.All(call => !call.ContainsKey("origin"))
            && destinationOnlyList.Calls[1]["destination"].Equals("AMS"),
            "仅列出多个目的地时不猜测起运地");
        var bareTrailingDestinations = QuoteDialogue.Apply(new QuoteDialogueState(),
            "330 CTN/3115 KG/15.67 CBM       JFK/EWR", new Dictionary<string, object>());
        check(bareTrailingDestinations.Ready && bareTrailingDestinations.Calls.Count == 2
            && bareTrailingDestinations.Calls[0]["destination"].Equals("JFK")
            && bareTrailingDestinations.Calls[1]["destination"].Equals("EWR")
            && bareTrailingDestinations.Calls.All(call => !call.ContainsKey("origin")
                && call["piece"].Equals(330) && call["gross_weight"].Equals(3115d) && call["volume"].Equals(15.67d)),
            "件重体之后的裸机场列表按多目的地拆单，不猜测起运地");
        var cargoBeforeCueDestinations = QuoteDialogue.Apply(new QuoteDialogueState(),
            "330 CTN/3115 KG/15.67 CBM              到JFK/EWR", new Dictionary<string, object>());
        check(cargoBeforeCueDestinations.Ready && cargoBeforeCueDestinations.Calls.Count == 2
            && cargoBeforeCueDestinations.Calls[0]["destination"].Equals("JFK")
            && cargoBeforeCueDestinations.Calls[1]["destination"].Equals("EWR")
            && cargoBeforeCueDestinations.Calls.All(call => !call.ContainsKey("origin")),
            "货物单位 CBM 不会被当成起运地污染带「到」的多目的地解析");
        check(QuoteDestinationRoutes.Parse("JFK/EWR 看下价格").Count == 2
            && QuoteDestinationRoutes.Parse("看下JFK/EWR").Count == 2
            && QuoteDestinationRoutes.Parse("JFK LHR 看下价格").Count == 0
            && QuoteDestinationRoutes.Parse("起运地JFK/EWR").Count == 0,
            "询价词前后裸机场列表可识别为多目的地，空格分隔单机场和起运地列表不误判");
        var unitPollutedRoute = QuoteRouteResolver.Parse("15.67 CBM 到JFK/EWR");
        check(unitPollutedRoute.Origin is null && unitPollutedRoute.Destination == "JFK"
            && !unitPollutedRoute.OriginNeedsConfirmation
            && QuoteRouteResolver.Parse("深圳到BIO").Origin == "SZX",
            "RoutePattern 分支与 AirportPair 分支一致过滤货物单位，不误认起运地");
        var originDestinationLists = QuoteDialogue.Apply(new QuoteDialogueState(),
            "SZX/CAN-FRA/AMS,49 CTNS/289 KGS/2.13 CBM", new Dictionary<string, object>());
        check(originDestinationLists.Ready && originDestinationLists.Calls.Count == 2
            && originDestinationLists.Calls.All(call => call["origin"].Equals("SZX,CAN"))
            && originDestinationLists.Calls[0]["destination"].Equals("FRA")
            && originDestinationLists.Calls[1]["destination"].Equals("AMS"),
            "多起运地多目的地按目的地请求，保留每次请求的完整起运地列表");
        var naturalDestinationLists = QuoteDialogue.Apply(new QuoteDialogueState(),
            "从SZX或CAN发往FRA和AMS，49 CTNS/289 KGS/2.13 CBM", new Dictionary<string, object>());
        check(naturalDestinationLists.Ready && naturalDestinationLists.Calls.Count == 2
            && naturalDestinationLists.Calls.All(call => call["origin"].Equals("SZX,CAN"))
            && naturalDestinationLists.Calls[1]["destination"].Equals("AMS"),
            "自然语言的多起运地和多目的地也按目的地分别请求");
        var pairedDestinations = QuoteDialogue.Apply(new QuoteDialogueState(),
            "SZX-FRA、CAN-AMS，49 CTNS/289 KGS/2.13 CBM", new Dictionary<string, object>());
        check(pairedDestinations.Ready && pairedDestinations.Calls.Count == 2
            && pairedDestinations.Calls[0]["origin"].Equals("SZX")
            && pairedDestinations.Calls[0]["destination"].Equals("FRA")
            && pairedDestinations.Calls[1]["origin"].Equals("CAN")
            && pairedDestinations.Calls[1]["destination"].Equals("AMS"),
            "明确配对的航线只请求客户指定的组合");
        var slashPairedDestinations = QuoteDialogue.Apply(new QuoteDialogueState(),
            "SZX-FRA/CAN-AMS，49 CTNS/289 KGS/2.13 CBM", new Dictionary<string, object>());
        check(slashPairedDestinations.Ready && slashPairedDestinations.Calls.Count == 2
            && slashPairedDestinations.Calls[0]["origin"].Equals("SZX")
            && slashPairedDestinations.Calls[1]["origin"].Equals("CAN"),
            "斜杠分隔的配对航线不扩展成起运地与目的地交叉组合");
        var destinationDraft = QuoteDialogue.Apply(new QuoteDialogueState(),
            "PVG-FRA/AMS，49 CTNS", new Dictionary<string, object>());
        var resumedDestinationDraft = JsonSerializer.Deserialize<QuoteDialogueState>(
            JsonSerializer.Serialize(destinationDraft.State))!;
        var destinationFollowup = QuoteDialogue.Apply(resumedDestinationDraft,
            "289 KGS/2.13 CBM", new Dictionary<string, object>());
        check(!destinationDraft.Ready && destinationFollowup.Ready && destinationFollowup.Calls.Count == 2
            && destinationFollowup.Calls[0]["destination"].Equals("FRA")
            && destinationFollowup.Calls[1]["destination"].Equals("AMS"),
            "多轮补齐货量时保留两个目的地");
        var correctedOrigin = QuoteDialogue.Apply(JsonSerializer.Deserialize<QuoteDialogueState>(
                JsonSerializer.Serialize(destinationFollowup.State))!,
            "起运地改为SZX", new Dictionary<string, object> { ["origin"] = "SZX" });
        check(correctedOrigin.Ready && correctedOrigin.Calls.Count == 2
            && correctedOrigin.Calls.All(call => call["origin"].Equals("SZX")),
            "独立多目的地更正起运地后更新每次请求");
        var correctedDestination = QuoteDialogue.Apply(destinationFollowup.State,
            "只要FRA", new Dictionary<string, object>());
        check(correctedDestination.Ready && correctedDestination.Calls.Count == 1
            && correctedDestination.Calls[0]["destination"].Equals("FRA"),
            "客户明确收窄为单一目的地时清除旧的多目的地清单");
        var unclearRoutes = QuoteDialogue.Apply(new QuoteDialogueState(),
            "PVG-FRA/AMS/CAN-LHR，49 CTNS/289 KGS/2.13 CBM", new Dictionary<string, object>());
        check(!unclearRoutes.Ready && unclearRoutes.Question!.Contains("对应关系"),
            "混杂的路线清单追问对应关系，不只询第一个目的地");
        var pairedOriginCorrection = QuoteDialogue.Apply(pairedDestinations.State,
            "起运地改为PVG", new Dictionary<string, object> { ["origin"] = "PVG" });
        check(!pairedOriginCorrection.Ready && pairedOriginCorrection.Question!.Contains("对应关系"),
            "配对航线更正单一起运地时先确认各航线对应关系");
        var transitEndpoint = QuoteDialogue.Apply(new QuoteDialogueState(),
            "SZX-FRA、CAN-AMS，49 CTNS/289 KGS/2.13 CBM，不走CAN",
            new Dictionary<string, object> { ["__transit"] = new TransitFilterUpdate([], ["CAN"], "any", true, false) });
        check(!transitEndpoint.Ready && transitEndpoint.Question!.Contains("中转点不能与本票起运地或目的地相同"),
            "中转限制检查覆盖每条配对航线的起运地");
        using var diagnosticPayload = JsonDocument.Parse("""
            {"status":"quoted","customerReply":"空运报价｜CAN → LHR","quotes":[
              {"line":"SZX-PEK-LHR"},{"line":"CAN-LHR"},{"line":"CAN-HAN-LHR"}]}
            """);
        var diagnostic = QuoteMcpDiagnostics.From(diagnosticPayload.RootElement);
        check(diagnostic.RawQuotes == 3 && diagnostic.ReturnedOrigins == "SZX:1,CAN:2"
            && diagnostic.DisplayedOrigins == "CAN",
            "报价审计可区分 API 返回 SZX 与最终未展示 SZX");
        check(englishStep.Calls.Count == 1 && !englishStep.Calls[0].ContainsKey("origin"),
            "客户未指定起运地时只调用一次且不猜测起运地");
        var firstTurn = QuoteDialogue.Apply(new QuoteDialogueState(), "目的地 LAX，2件80kg", new Dictionary<string, object>());
        check(!firstTurn.Ready && firstTurn.Question!.Contains("总体积") && firstTurn.State.CustomerMessages.Count == 1,
            "缺体积时只追问缺项并保留本票原文");
        var secondTurn = QuoteDialogue.Apply(firstTurn.State, "每件尺寸60×40×50cm", new Dictionary<string, object>());
        check(secondTurn.Ready && Math.Abs((double)secondTurn.Calls[0]["volume"] - 0.24) < 0.000001
            && (string)secondTurn.Calls[0]["all_content"] == "目的地 LAX，2件80kg\n每件尺寸60×40×50cm",
            "同票多轮补充尺寸后查价，MCP 原文只含本票客户消息");
        var correctedTurn = QuoteDialogue.Apply(secondTurn.State, "改成3件", new Dictionary<string, object>());
        check(correctedTurn.Ready && (int)correctedTurn.Calls[0]["piece"] == 3
            && Math.Abs((double)correctedTurn.Calls[0]["volume"] - 0.36) < 0.000001,
            "明确更正件数时覆盖旧值并重新计算体积");
        check(QuoteDialogue.StartsNewTicket(shorthand, firstTurn.State) && !QuoteDialogue.StartsNewTicket("改成3件", firstTurn.State),
            "完整新询价重新开票，简短更正沿用当前票");
        check(QuoteDialogue.StartsNewTicket("发洛杉矶，2件80kg，0.3方", firstTurn.State,
            new Dictionary<string, object> { ["destination"] = "LAX" }), "模型识别出的完整新询价也不混入待补充旧票");
        check(QuoteDialogue.StartsNewTicket("目的地 SFO，3件90kg", firstTurn.State),
            "新票即使暂缺体积也不会继承待补充旧票资料");
        var frankfurtRoute = QuoteRouteResolver.Parse("深圳发法兰克福，400KG，请报价");
        check(frankfurtRoute.Origin == "SZX" && frankfurtRoute.Destination == "FRA"
            && QuoteRouteResolver.Parse("深圳发SVO，2PLT，400KG").Destination == "SVO"
            && QuoteRouteResolver.Parse("从广州发往洛杉矶").Origin == "CAN"
            && QuoteRouteResolver.Parse("深圳发货了吗").Origin is null,
            "中文起运地发往中文城市或三字码的线路表达可规范化且不误认发货问句");
        var frankfurtFirst = QuoteDialogue.Apply(new QuoteDialogueState(), "深圳发法兰克福，400KG，请报价", new Dictionary<string, object>());
        var frankfurtSecond = QuoteDialogue.Apply(frankfurtFirst.State, "2件，2cbm", new Dictionary<string, object>());
        check(!frankfurtFirst.Ready && frankfurtSecond.Ready && frankfurtSecond.Calls[0]["origin"].Equals("SZX")
            && frankfurtSecond.Calls[0]["destination"].Equals("FRA"),
            "先问缺项再补充时保留标准化起运地和目的地");
        var modelCity = QuoteDialogue.Apply(new QuoteDialogueState(), "起运地深圳，目的地法兰克福，2件400kg2方",
            new Dictionary<string, object> { ["origin"] = "深圳", ["destination"] = "法兰克福" });
        check(modelCity.Ready && modelCity.Calls[0]["origin"].Equals("SZX") && modelCity.Calls[0]["destination"].Equals("FRA"),
            "模型返回中文城市时仍在应用层统一转换明确的机场代码");
        var legacyCity = new QuoteDialogueState { Fields = new Dictionary<string, string> {
            ["origin"] = "深圳,广州", ["destination"] = "新加坡", ["piece"] = "3", ["volume"] = "5.63" } };
        var normalizedLegacy = QuoteDialogue.Apply(legacyCity, "750KG", new Dictionary<string, object>());
        check(normalizedLegacy.Ready && normalizedLegacy.Calls[0]["origin"].Equals("SZX,CAN")
            && normalizedLegacy.Calls[0]["destination"].Equals("SIN")
            && normalizedLegacy.Calls[0]["all_content"].Equals("750KG"),
            "旧草稿中的中文机场在继续报价时统一转为三字码，客户原文仍保留");
        var unknownCity = new QuoteDialogueState { Fields = new Dictionary<string, string> {
            ["destination"] = "未知城市", ["piece"] = "3", ["volume"] = "5.63" } };
        var unknownCityStep = QuoteDialogue.Apply(unknownCity, "750KG", new Dictionary<string, object>());
        check(!unknownCityStep.Ready && unknownCityStep.Question!.Contains("目的地机场"),
            "旧草稿中的未知中文目的地不能原样调用报价接口");
        var unknownOrigin = QuoteDialogue.Apply(new QuoteDialogueState(), "汉堡发SVO，2件400kg2方", new Dictionary<string, object>());
        check(!unknownOrigin.Ready && unknownOrigin.Question!.Contains("起运地机场三字码")
            && QuoteRouteResolver.Parse("汉堡发SVO").OriginNeedsConfirmation,
            "明确给出但尚无唯一机场映射的起运城市需确认，不能静默省略");
        var confirmedOrigin = QuoteDialogue.Apply(unknownOrigin.State, "HAM", new Dictionary<string, object>());
        check(confirmedOrigin.Ready && confirmedOrigin.Calls[0]["origin"].Equals("HAM")
            && confirmedOrigin.Calls[0]["destination"].Equals("SVO"),
            "已追问起运地时单独回复机场码应填写起运地，不重复追问");
        const string shanghaiInquiry = "1个托盘 玻璃板 80*60*97cm，0.4656 m:363kg，\n上海到 BIO 要上海LH价格";
        check(AirlineCodeResolver.ParsePositive(shanghaiInquiry) == "LH", "紧邻中文的 LH 航司代码应识别：" + AirlineCodeResolver.ParsePositive(shanghaiInquiry));
        var shanghaiStep = QuoteDialogue.Apply(new QuoteDialogueState(), shanghaiInquiry,
            new Dictionary<string, object> { ["piece"] = 1, ["volume"] = 0.4656 });
        check(shanghaiStep.Ready && shanghaiStep.Calls[0]["origin"].Equals("PVG,SHA")
            && shanghaiStep.Calls[0]["destination"].Equals("BIO")
            && shanghaiStep.Calls[0]["company_code"].Equals("LH")
            && (int)shanghaiStep.Calls[0]["piece"] == 1,
            "上海出发按浦东和虹桥查询，不猜单一机场且保留指定航司：" + shanghaiStep.Question + " " + JsonSerializer.Serialize(shanghaiStep.State.Fields));
        check(QuoteRouteResolver.Parse("上海浦东到BIO").Origin == "PVG"
            && QuoteRouteResolver.Parse("上海虹桥到BIO").Origin == "SHA",
            "明确指定上海机场时只查询指定机场");
        var groundedPatch = QuoteDialogue.ParseModelPatch("{\"fields\":{\"destination\":{\"value\":\"LAX\",\"evidence\":\"飞LAX\"},\"piece\":{\"value\":2,\"evidence\":\"不存在\"}}}", "飞LAX");
        check(groundedPatch.ContainsKey("destination") && !groundedPatch.ContainsKey("piece"), "模型字段必须有当前消息中的原文证据");
        var unsafeVolume = QuoteDialogue.ParseModelPatch("{\"fields\":{\"volume\":{\"value\":2.5,\"evidence\":\"120x100x106cm\"},\"piece\":{\"value\":2,\"evidence\":\"两托\"}}}", "两托，120x100x106cm");
        check(!unsafeVolume.ContainsKey("volume") && (int)unsafeVolume["piece"] == 2,
            "模型不能把尺寸当作客户申报体积，中文数量证据可提取件数");
        var unfamiliarUnit = QuoteDialogue.ParseModelPatch("{\"fields\":{\"piece\":{\"value\":5,\"evidence\":\"5totes\",\"unit_kind\":\"box\"}}}", "5totes，50kg，1cbm");
        check((int)unfamiliarUnit["piece"] == 5
            && !QuoteDialogue.ParseModelPatch("{\"fields\":{\"piece\":{\"value\":50,\"evidence\":\"50kg\",\"unit_kind\":\"piece\"}}}", "50kg").ContainsKey("piece")
            && !QuoteDialogue.ParseModelPatch("{\"fields\":{\"piece\":{\"value\":5,\"evidence\":\"5PSC\",\"unit_kind\":\"piece\"}}}", "5PSC").ContainsKey("piece")
            && !QuoteDialogue.ParseModelPatch("{\"fields\":{\"piece\":{\"value\":6,\"evidence\":\"5totes\",\"unit_kind\":\"box\"}}}", "5totes").ContainsKey("piece"),
            "模型可补充陌生包装单位，但拒绝重量、歧义缩写和与证据不符的数量");
        var cleared = QuoteDialogue.Apply(new QuoteDialogueState { Fields = new() { ["cargo_type"] = "带电", ["server_type"] = "直飞" } },
            "不带电，直飞转飞均可", new Dictionary<string, object> { ["cargo_type"] = "普货", ["server_type"] = "转飞" });
        check(!cleared.State.Fields.ContainsKey("cargo_type") && !cleared.State.Fields.ContainsKey("server_type"),
            "否定旧货型和放宽航班条件时不保留旧筛选，也不接受模型推断");
        var longText = AutoReplyService.LimitUtf8(string.Concat(Enumerable.Repeat("中文😀", 1000)), 4096);
        check(Encoding.UTF8.GetByteCount(longText) <= 4096 && !longText.Contains('\uFFFD'), "AI 超长回复按 UTF-8 截断且不损坏 Unicode 字符");
        var completeQuote = string.Concat(Enumerable.Repeat("方案😀\n", 2000));
        var segments = QuoteReplySegments.Split(completeQuote, 4096);
        check(segments.Count > 1 && segments.All(x => Encoding.UTF8.GetByteCount(x) <= 4096)
            && string.Concat(segments) == completeQuote, "长报价按企微字节限制分条发送且保留全部字符");

        var handler = new ModelHandler(); using var http = new HttpClient(handler); var client = new AiCompletionClient(http, secrets);
        handler.Body = "{\"status\":\"completed\",\"output\":[{\"type\":\"reasoning\",\"summary\":[]},{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"Responses答案\"}]}]}";
        check(await client.CompleteAsync(a, "规则", "用户问题", default) == "Responses答案", "Responses 解析最终文本，不转发推理内容");
        using (var request = JsonDocument.Parse(handler.Request))
            check(request.RootElement.GetProperty("model").GetString() == "model-a" && !request.RootElement.GetProperty("store").GetBoolean() && request.RootElement.GetProperty("input").GetString() == "用户问题", "Responses 请求使用配置模型且禁用服务端存储");
        handler.Body = "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":\"Chat答案\"}}]}";
        check(await client.CompleteAsync(b, "", "问题", default) == "Chat答案", "兼容 Chat Completions 响应可生成回复");
        using (var request = JsonDocument.Parse(handler.Request)) check(request.RootElement.GetProperty("messages").GetArrayLength() == 2 && !request.RootElement.GetProperty("stream").GetBoolean(), "Chat 仅发送当前问题与系统提示，不携带历史会话");
        check(await client.CompleteConversationAsync(b, "规则", roleTurns, default) == "Chat答案", "Chat 多轮生成成功");
        using (var request = JsonDocument.Parse(handler.Request))
            check(request.RootElement.GetProperty("messages").GetArrayLength() == 6
                && request.RootElement.GetProperty("messages")[2].GetProperty("role").GetString() == "assistant",
                "Chat 多轮请求使用正式用户和助手角色");
        handler.Body = "{\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"Responses答案\"}]}]}";
        check(await client.CompleteConversationAsync(a, "规则", roleTurns, default) == "Responses答案", "Responses 多轮生成成功");
        using (var request = JsonDocument.Parse(handler.Request))
            check(request.RootElement.GetProperty("input").GetArrayLength() == 5
                && request.RootElement.GetProperty("input")[1].GetProperty("role").GetString() == "assistant",
                "Responses 多轮请求使用正式用户和助手角色");
        var webModel = new AiModelEndpoint();
        webModel.Update("联网模型", "阿里云", "https://maas.qianwenaiapi.com/compatible-mode/v1/responses",
            "qwen4-max", "responses", secrets.Protect("test-key"), true, 15, 1024);
        check(ChatWebSearchPolicy.NeedsSearch("帮我查一下今天深圳的天气")
            && ChatWebSearchPolicy.NeedsSearch("帮我查询深圳机场出口电子烟的清关要求")
            && !ChatWebSearchPolicy.NeedsSearch("解释一下体积重")
            && ChatWebSearchPolicy.Supports(webModel) && !ChatWebSearchPolicy.Supports(a),
            "仅符合实时信息需求及受支持模型时允许自由对话联网");
        check(ChatWebSearchPolicy.ShouldSearch("chat", "今天深圳天气", true)
            && !ChatWebSearchPolicy.ShouldSearch("quote", "今天询价", true)
            && !ChatWebSearchPolicy.ShouldSearch("result", "查一下刚才的报价", true)
            && !ChatWebSearchPolicy.ShouldSearch("clarify", "最新价格？", true)
            && !ChatWebSearchPolicy.ShouldSearch("chat", "今天深圳天气", false),
            "联网权限只开放给启用后的普通自由对话，业务及澄清路径禁止联网");
        check(ChatWebSearchPolicy.ShouldSearchInformation("chat", "BR 的 TPE-SIN续程是什么机型？", true, true)
            && ChatWebSearchPolicy.ShouldSearchInformation("result", "这条航线的实际执飞机型？", true, true)
            && !ChatWebSearchPolicy.ShouldSearchInformation("result", "查一下刚才的报价", true, false)
            && !ChatWebSearchPolicy.ShouldSearchInformation("quote", "今天实际运价", true, true)
            && !ChatWebSearchPolicy.ShouldSearchInformation("tracking", "最新轨迹", true, true)
            && !ChatWebSearchPolicy.ShouldSearchInformation("clarify", "当前情况", true, true)
            && !ChatWebSearchPolicy.ShouldSearchInformation("chat", "今天深圳天气", false, true),
            "外部资料只开放给信息对话，结果整理不误触发搜索");
        handler.Body = "{\"status\":\"completed\",\"output\":[{\"type\":\"web_search_call\",\"status\":\"completed\",\"action\":{\"sources\":[{\"url\":\"https://example.com/weather\"}]}},{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"深圳天气需以当地气象信息为准。\"}]}]}";
        var searched = await client.CompleteWebConversationAsync(webModel, "规则", "查今天深圳天气", default);
        using (var request = JsonDocument.Parse(handler.Request))
            check(request.RootElement.GetProperty("tools")[0].GetProperty("type").GetString() == "web_search"
                && !request.RootElement.GetProperty("store").GetBoolean()
                && request.RootElement.GetProperty("max_output_tokens").GetInt32() >= 4096
                && request.RootElement.GetProperty("input").GetString() == "查今天深圳天气"
                && searched.Contains("https://example.com/weather"),
                "联网只发送当前自由对话问题，要求可核验来源且禁用服务端存储");
        handler.Body = "{\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"猜测天气\"}]}]}";
        try { await client.CompleteWebConversationAsync(webModel, "", "今天深圳天气", default); check(false, "无来源不得回答实时事实"); }
        catch (AiCompletionException) { check(true, "联网没有取得来源时拒绝模型猜测"); }
        handler.Body = "{\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"Responses答案\"}]}]}";
        check(await client.CompleteImageAsync(a, "识别图片", "请报价", ["data:image/png;base64,AA=="], default) == "Responses答案", "Responses 视觉接口可返回识别结果");
        using (var request = JsonDocument.Parse(handler.Request))
            check(request.RootElement.GetProperty("input")[0].GetProperty("content")[0].GetProperty("type").GetString() == "input_text"
                && request.RootElement.GetProperty("input")[0].GetProperty("content")[1].GetProperty("type").GetString() == "input_image"
                && !request.RootElement.GetProperty("store").GetBoolean(),
                "Responses 图片与文字在同一用户消息中传递且禁用服务端存储");
        handler.Body = "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":\"Chat答案\"}}]}";
        check(await client.CompleteImageAsync(b, "识别图片", "请报价", ["data:image/png;base64,AA=="], default) == "Chat答案", "Chat 视觉接口可返回识别结果");
        using (var request = JsonDocument.Parse(handler.Request))
            check(request.RootElement.GetProperty("messages")[1].GetProperty("content")[1].GetProperty("image_url").GetProperty("url").GetString() == "data:image/png;base64,AA==",
                "Chat 图片使用多模态消息格式传递");
        var mediaKey = Enumerable.Range(1, 32).Select(x => (byte)x).ToArray();
        check(ImageInputService.IsAllowedImageHost("ww-aibot-img-1258476243.cos.ap-guangzhou.myqcloud.com")
            && !ImageInputService.IsAllowedImageHost("evil.cos.ap-guangzhou.myqcloud.com")
            && !ImageInputService.IsAllowedImageHost("ww-aibot-img-1258476243.cos.ap-guangzhou.myqcloud.com.evil.test"),
            "允许企微图片 COS 域名且拒绝相似伪造域名");
        var mediaBytes = Encoding.UTF8.GetBytes("测试图片内容");
        var padLength = 32 - mediaBytes.Length % 32;
        var paddedMedia = mediaBytes.Concat(Enumerable.Repeat((byte)padLength, padLength)).ToArray();
        using (var aes = System.Security.Cryptography.Aes.Create())
        {
            aes.Mode = System.Security.Cryptography.CipherMode.CBC;
            aes.Padding = System.Security.Cryptography.PaddingMode.None;
            aes.Key = mediaKey; aes.IV = mediaKey[..16];
            using var encryptor = aes.CreateEncryptor();
            var encryptedMedia = encryptor.TransformFinalBlock(paddedMedia, 0, paddedMedia.Length);
            check(WeComImageCrypto.Decrypt(encryptedMedia, Convert.ToBase64String(mediaKey).TrimEnd('='))
                .SequenceEqual(mediaBytes), "企微图片使用消息独立密钥解密并正确去除 32 字节填充");
        }
        handler.Code = HttpStatusCode.Unauthorized; handler.Body = "secret-provider-error-test-key";
        try { await client.CompleteAsync(a, "", "", default); check(false, "HTTP 错误应抛出"); }
        catch (AiCompletionException ex) { check(ex.Message.Contains("401") && !ex.Message.Contains("test-key"), "模型接口错误不记录原始响应及密钥"); }
        handler.Code = HttpStatusCode.OK; handler.Body = "{\"status\":\"incomplete\",\"output\":[]}";
        try { await client.CompleteAsync(a, "", "", default); check(false, "未完成生成应抛出"); }
        catch (AiCompletionException) { check(true, "模型未完成生成时允许切换下一模型"); }
        handler.Body = "{\"status\":\"incomplete\",\"incomplete_details\":{\"reason\":\"max_output_tokens\"},\"output\":[]}";
        try { await client.CompleteAsync(a, "", "", default); check(false, "达到输出上限应抛出"); }
        catch (AiCompletionException ex) { check(ex.Message.Contains("Token 上限"), "模型未完成时记录安全且可操作的原因"); }

        var quoteConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["QuoteMcp:Transport"] = "http", ["QuoteMcp:Url"] = "https://quote.example.invalid/mcp", ["QuoteMcp:ToolName"] = "get_air_quote" }).Build();
        var quoteHandler = new QuoteHandler();
        using var quoteHttp = new HttpClient(quoteHandler);
        var quoteClient = new QuoteMcpClient(quoteHttp, quoteConfig);
        using var quoteArgs = JsonDocument.Parse("{\"destination\":\"LAX\",\"piece\":10,\"gross_weight\":200,\"volume\":2,\"all_content\":\"10件200kg2方到LAX\"}");
        check(await quoteClient.QuoteAsync(quoteArgs.RootElement, default) == "测试报价 12 CNY/KG"
            && quoteHandler.Tool == "get_air_quote" && quoteHandler.Arguments.GetProperty("piece").GetInt32() == 10,
            "报价 MCP 使用真实工具名和结构化入参，只接受报价正文");
        var callsBeforeInvalidAirport = quoteHandler.Requests;
        using var chineseAirportArgs = JsonDocument.Parse("{\"origin\":\"深圳\",\"destination\":\"新加坡\",\"piece\":3,\"gross_weight\":750,\"volume\":5.63,\"all_content\":\"深圳到新加坡\"}");
        try { await quoteClient.QuoteAsync(chineseAirportArgs.RootElement, default); check(false, "中文机场不得进入 MCP"); }
        catch (QuoteMcpInputException ex) { check(ex.MissingFields.SequenceEqual(["destination"])
            && quoteHandler.Requests == callsBeforeInvalidAirport, "MCP 出口拒绝中文目的地且不发送请求"); }
        using var chineseOriginArgs = JsonDocument.Parse("{\"origin\":\"深圳,广州\",\"destination\":\"SIN\",\"piece\":3,\"gross_weight\":750,\"volume\":5.63,\"all_content\":\"深圳到新加坡\"}");
        try { await quoteClient.QuoteAsync(chineseOriginArgs.RootElement, default); check(false, "中文起运地不得进入 MCP"); }
        catch (QuoteMcpInputException ex) { check(ex.MissingFields.SequenceEqual(["origin"])
            && quoteHandler.Requests == callsBeforeInvalidAirport, "MCP 出口拒绝中文起运地且不发送请求"); }
        using var airlineQuoteArgs = JsonDocument.Parse("{\"destination\":\"LAX\",\"piece\":10,\"gross_weight\":200,\"volume\":2,\"company_code\":\"CA,CZ\",\"all_content\":\"国航南航到LAX\"}");
        check(await quoteClient.QuoteAsync(airlineQuoteArgs.RootElement, default) == "测试报价 12 CNY/KG"
            && quoteHandler.Arguments.GetProperty("company_code").GetString() == "CA,CZ", "MCP 出口透传多个航司二字码");
        var callsBeforeInvalidAirline = quoteHandler.Requests;
        using var invalidAirlineArgs = JsonDocument.Parse("{\"destination\":\"LAX\",\"piece\":10,\"gross_weight\":200,\"volume\":2,\"company_code\":\"国航\",\"all_content\":\"国航到LAX\"}");
        try { await quoteClient.QuoteAsync(invalidAirlineArgs.RootElement, default); check(false, "中文航司不得进入 MCP"); }
        catch (QuoteMcpInputException ex) { check(ex.MissingFields.SequenceEqual(["company_code"])
            && quoteHandler.Requests == callsBeforeInvalidAirline, "MCP 出口拒绝非二字码航司且不发送请求"); }
        quoteHandler.ToolBody = "{\"result\":{\"isError\":true,\"content\":[{\"type\":\"text\",\"text\":\"{\\\"status\\\":\\\"invalid_arguments\\\",\\\"missingFields\\\":[\\\"volume\\\"]}\"}]}}";
        try { await quoteClient.QuoteAsync(quoteArgs.RootElement, default); check(false, "MCP 缺项应抛出"); }
        catch (QuoteMcpInputException ex) { check(ex.MissingFields.SequenceEqual(["volume"]), "MCP invalid_arguments 缺项安全传递给追问流程"); }
        quoteHandler.ToolBody = "{\"result\":{\"structuredContent\":{\"status\":\"no_quotes\",\"customerReply\":\"上游已返回报价，但没有符合 TPE 中转限制的方案。\",\"localFilter\":{\"matched\":0},\"quotes\":[{}]}}}";
        check((await quoteClient.QuoteAsync(quoteArgs.RootElement, default, toolOverride: "filter_air_quote_result"))
                .Contains("没有符合 TPE", StringComparison.Ordinal)
            && quoteHandler.Tool == "filter_air_quote_result",
            "已保存报价的本地筛选无匹配时保留准确提示，不误报上游没有运价");
        quoteHandler.ToolBody = null;

        var nodeAvailable = false;
        try
        {
            using var probe = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("node", "--version")
                { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
            if (probe is not null) { await probe.WaitForExitAsync(); nodeAvailable = probe.ExitCode == 0; }
        }
        catch (System.ComponentModel.Win32Exception) { }
        if (nodeAvailable)
        {
            var script = Path.Combine(Path.GetTempPath(), "aibot-utf8-" + Guid.NewGuid().ToString("N") + ".mjs");
            try
            {
                await File.WriteAllTextAsync(script, """
                    import { createInterface } from 'node:readline';
                    for await (const line of createInterface({ input: process.stdin })) {
                      const request = JSON.parse(line);
                      const data = request.method === 'initialize'
                        ? { protocolVersion: '2025-03-26', capabilities: {} }
                        : { content: [{ type: 'text', text: JSON.stringify({ status: 'quoted', customerReply: '空运报价｜SZX → MUC\n货物：2 件 · 500 kg · 😀' }) }] };
                      process.stdout.write(JSON.stringify({ jsonrpc: '2.0', id: request.id, result: data }) + '\n');
                    }
                    """, new UTF8Encoding(false));
                var stdioConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["QuoteMcp:Transport"] = "stdio", ["QuoteMcp:ScriptPath"] = script, ["QuoteMcp:ToolName"] = "get_air_quote" }).Build();
                using var stdioHttp = new HttpClient();
                var stdioClient = new QuoteMcpClient(stdioHttp, stdioConfig);
                check(await stdioClient.QuoteAsync(quoteArgs.RootElement, default)
                    == "空运报价｜SZX → MUC\n货物：2 件 · 500 kg · 😀", "本地 MCP stdio 中文和表情按 UTF-8 完整往返");
                await File.WriteAllTextAsync(script, """
                    import { createInterface } from 'node:readline';
                    import { existsSync, writeFileSync } from 'node:fs';
                    const marker = process.argv[1] + '.attempt';
                    for await (const line of createInterface({ input: process.stdin })) {
                      const request = JSON.parse(line);
                      let data;
                      if (request.method === 'initialize') data = { protocolVersion: '2025-03-26' };
                      else if (!existsSync(marker)) {
                        writeFileSync(marker, '1');
                        data = { isError: true, content: [{ type: 'text', text: JSON.stringify({ status: 'connection_error' }) }] };
                      } else data = { content: [{ type: 'text', text: JSON.stringify({ status: 'quoted', customerReply: '重试后报价成功' }) }] };
                      process.stdout.write(JSON.stringify({ jsonrpc: '2.0', id: request.id, result: data }) + '\n');
                    }
                    """, new UTF8Encoding(false));
                check(await stdioClient.QuoteAsync(quoteArgs.RootElement, default) == "重试后报价成功"
                    && File.Exists(script + ".attempt"), "MCP 上游连接瞬时失败时有界重试一次");

                // A timeout means the upstream is slow, not flaky: it must surface immediately instead of being retried.
                var timeoutMarker = script + ".timeout-attempt";
                await File.WriteAllTextAsync(script, """
                    import { createInterface } from 'node:readline';
                    import { appendFileSync } from 'node:fs';
                    const marker = process.argv[1] + '.timeout-attempt';
                    for await (const line of createInterface({ input: process.stdin })) {
                      const request = JSON.parse(line);
                      let data;
                      if (request.method === 'initialize') data = { protocolVersion: '2025-03-26' };
                      else {
                        appendFileSync(marker, 'call\n');
                        data = { isError: true, content: [{ type: 'text', text: JSON.stringify({ status: 'timeout' }) }] };
                      }
                      process.stdout.write(JSON.stringify({ jsonrpc: '2.0', id: request.id, result: data }) + '\n');
                    }
                    """, new UTF8Encoding(false));
                string? timeoutStatus = null;
                try { await stdioClient.QuoteAsync(quoteArgs.RootElement, default); }
                catch (QuoteMcpUpstreamException ex) { timeoutStatus = ex.Status; }
                var timeoutCalls = File.Exists(timeoutMarker) ? File.ReadAllLines(timeoutMarker).Length : 0;
                check(timeoutStatus == "timeout" && timeoutCalls == 1,
                    $"MCP 上游 timeout 不重试，只调用一次脚本（calls={timeoutCalls}, status={timeoutStatus}）");
            }
            finally { File.Delete(script); File.Delete(script + ".attempt"); File.Delete(script + ".timeout-attempt"); }
        }
    }
    private sealed class ModelHandler : HttpMessageHandler
    {
        public string Body = "{}"; public string Request = ""; public HttpStatusCode Code = HttpStatusCode.OK;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        { Request = await request.Content!.ReadAsStringAsync(ct); return new(Code) { Content = new StringContent(Body, Encoding.UTF8, "application/json") }; }
    }
    private sealed class QuoteHandler : HttpMessageHandler
    {
        public int Requests;
        public string Tool = "";
        public string? ToolBody;
        public JsonElement Arguments;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var method = json.RootElement.GetProperty("method").GetString();
            if (method == "tools/call")
            {
                var parameters = json.RootElement.GetProperty("params");
                Tool = parameters.GetProperty("name").GetString()!;
                Arguments = parameters.GetProperty("arguments").Clone();
            }
            var body = method switch
            {
                "initialize" => "{\"result\":{\"protocolVersion\":\"2025-03-26\",\"capabilities\":{}}}",
                "tools/call" => ToolBody ?? "{\"result\":{\"content\":[{\"type\":\"text\",\"text\":\"{\\\"status\\\":\\\"quoted\\\",\\\"customerReply\\\":\\\"测试报价 12 CNY/KG\\\"}\"}]}}",
                _ => "{}"
            };
            return new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
