using AiBot.Application;
using AiBot.Domain;

namespace AiBot.Web.Models;

public sealed record MailReviewField(MailField Field, string Group, bool Required, string? ManualValue)
{
    public bool IsCleared { get; init; }
    public MailCandidate? EffectiveCandidate { get; init; }
    public string? RecognizedValue => IsCleared ? null : EffectiveCandidate?.Value;
    public bool HasManualValue => !string.IsNullOrWhiteSpace(ManualValue);
    public bool NeedsInput => Field.Key != "service" && !HasManualValue && RecognizedValue is null;

    public static IReadOnlyList<MailReviewField> Create(SortedMail mail, string category)
    {
        var definitions = MailFieldCatalog.Fields.ToDictionary(field => field.Key);
        var effective = MailEffectiveFields.Resolve(mail.Analysis, mail.Review);
        return mail.Analysis.Fields.Select(field =>
        {
            var definition = definitions.GetValueOrDefault(field.Key);
            return new MailReviewField(field, definition?.Group ?? "其他字段",
                category == "request" && definition?.RequiredForBooking == true,
                mail.Review?.Fields.GetValueOrDefault(field.Key)) { IsCleared = mail.Review?.ClearedFields.Contains(field.Key) == true,
                    EffectiveCandidate = effective.GetValueOrDefault(field.Key) };
        }).ToArray();
    }
}
