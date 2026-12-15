using AiBot.Application;
using AiBot.Domain;

namespace AiBot.Tests;

internal static class MailCustomerTests
{
    public static void Run(Action<bool, string> check)
    {
        const string subject = "客服订舱：深圳合成/深圳中转 Booking 23CTNS/146KGS/0.54CBM SZX-WAW";
        const string attachment = "Shipper/发货人：公司名(company)，地址(add)，联系\n深圳合成全球货运代理有限公司\n人(contact)，电话(tel)\nSYNTHETIC LOGISTICS LIMITED\nConsignee/收货人：公司名(company)\nTO ORDER\t业务热线：\nNotify Party/通知人：\n尺寸：37*29*23cm\nETD\n11/23/2026\nDate/日期: (Month / Day / Year)\n11/20/2026\n预计今天进仓";
        var raw = MailSortingRules.Analyze(subject, "所定航班日期：11.23\n卖价：+100 散 1:250 40/K", [new("booking.pdf", attachment, null)], [], null, [], 6000);
        var enriched = BookingInstructionRules.Enrich(raw with { Category = "request" }, subject, new(2026, 11, 20));
        var result = MailAttachmentFacts.Apply(enriched, subject);
        var values = MailEffectiveFields.Resolve(result, null);
        check(values.GetValueOrDefault("customer")?.Value == "深圳合成全球货运代理有限公司" && values.GetValueOrDefault("customer_en")?.Value == "SYNTHETIC LOGISTICS LIMITED",
            "客户简称与直接附件公司全称匹配，保留同一公司的双语名称");
        check(values.GetValueOrDefault("document_shipper")?.Value == "深圳合成全球货运代理有限公司" && values.GetValueOrDefault("document_consignee")?.Value == "TO ORDER",
            "附件发货人与收货人按角色分开提取，模板提示不当作公司名称");
        check(values.GetValueOrDefault("etd")?.Value == "2026-11-23" && result.Fields.Single(f => f.Key == "etd").ReviewEvidence?.Contains("11/23/2026") == true,
            "正文月日与附件完整日期核对后规范化，保留年份证据");
        check(values.GetValueOrDefault("dimensions")?.Value == "37*29*23cm" && values.GetValueOrDefault("cargo_handover")?.Value == "预计今天进仓",
            "附件尺寸及相对进仓安排可提取，不猜绝对交仓日期或截止时间");
        check(values.GetValueOrDefault("sell_rate")?.Value == "40" && values.GetValueOrDefault("quoted_freight")?.Value.Contains("1:250") == true && !values.ContainsKey("cost_rate"),
            "卖价保留密度档原文并提取每公斤单价，不将重量档或比例当价格");
        var noAlias = MailAttachmentFacts.Apply(enriched with { Fields = enriched.Fields.Select(f => f.Key == "customer" ? f with { Candidates = [] } : f).ToArray() }, "Booking request");
        check(!MailEffectiveFields.Resolve(noAlias, null).ContainsKey("customer"), "没有客户身份依据时，附件发货人不会自动成为委托客户");
        var ambiguous = MailCustomerIdentity.Apply(enriched with { Attachments = [new("a.pdf", "深圳合成全球货运代理有限公司", null), new("b.pdf", "深圳合成国际物流有限公司", null)] }, subject);
        check(ambiguous.Fields.Single(f => f.Key == "customer").HasConflict, "同一客户简称对应两个公司全称时保留冲突，不任意选公司");
        var historical = MailCustomerIdentity.Apply(enriched with { Attachments = [new("old.pdf", attachment, null) { IsDirect = false }] }, subject);
        check(!MailEffectiveFields.Resolve(historical, null).ContainsKey("customer"), "转发历史附件不参与当前委托客户全称确认");
        var manual = MailEffectiveFields.Resolve(result, new("request", new() { ["customer"] = "人工已确认客户" }, true));
        check(manual["customer"].Value == "人工已确认客户", "公司名称增强不覆盖人工已确认客户");
        var placeholders = MailSortingRules.Analyze("Booking", "", [new("template.txt", "Shipper/发货人：公司名(company)，地址(add)\nConsignee/收货人：公司名(company)", null)], [], null, [], 6000);
        check(placeholders.Fields.Where(f => f.Key is "document_shipper" or "document_consignee").All(f => f.Candidates.Count == 0), "双语表单的空白填写说明不生成当事方假值");
        var inline = MailSortingRules.Analyze("Booking", "", [new("table.pdf", "Consignee/收货人：公司名(company) BOOKING NO: SYN26110500", null)], [], null, [], 6000);
        check(inline.Fields.Single(f => f.Key == "booking").Candidates.Single().Value == "SYN26110500", "PDF同一行内其他表格字段不遮蔽订舱编号");
        var template = MailSortingRules.Analyze("Booking", "尺寸：Nature and Quantity of Goods\n托运人：发货人公司名、地址、联系人", [], [], null, [], 6000);
        check(template.Fields.Where(f => f.Key is "dimensions" or "document_shipper").All(f => f.Candidates.Count == 0), "尺寸与当事方表头说明不能成为业务值");
    }
}
