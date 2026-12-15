using System.Text.RegularExpressions;

namespace AiBot.Application;

public static class MailModelEvidencePolicy
{
    public static bool Allows(string key, string quote) => key switch
    {
        // A rate break such as '300kg: 36/KG' is not the shipment's chargeable weight.
        "customer_weight" => Has(quote, @"委托计费|客户计费|计费重|chargeable\s*weight|charge\s*weight|C/W"),
        "cost_weight" => Has(quote, @"成本计费|成本重|cost\s*(?:chargeable\s*)?weight"),
        "volume_weight" => Has(quote, @"体积重|材积重|volumetric\s*weight|dimensional\s*weight|volume\s*weight"),
        // Planned warehouse delivery does not establish an airline cargo/document cutoff.
        "cutoff" => Has(quote, @"截货|截仓|交货截止|最迟.{0,8}(?:交货|进仓)|cargo\s*cut.?off|closing\s*time"),
        "document_cutoff" => Has(quote, @"截单|单证截止|文件截止|document\s*cut.?off"),
        _ => true
    };

    private static bool Has(string text, string pattern) => Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
