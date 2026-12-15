using AiBot.Application;
using AiBot.Domain;
using MimeKit;

namespace AiBot.Infrastructure;

// Offline replay never calls a model, database, robot, or external service.
public static class MailOfflineAnalyzer
{
    public static (MailAnalysis BeforeIntents, MailAnalysis Current) Analyze(byte[] raw, MailRuleSnapshot? snapshot = null)
    {
        var mail = MailMessageReader.Read(raw);
        var divisor = snapshot?.VolumeDivisor ?? 6000;
        var subject = MailMessageReader.Trim(mail.Subject, 1000);
        var native = MailSortingRules.Analyze(subject, MailMessageReader.Body(mail), MailMessageReader.Previews(mail), [], null, [], divisor, snapshot);
        native = MailIntentRules.Classify(native, subject, null, null, "none");
        DateOnly? date = mail.Headers.Contains(HeaderId.Date) && mail.Date != DateTimeOffset.MinValue ? DateOnly.FromDateTime(mail.Date.Date) : null;
        var enriched = BookingInstructionRules.Enrich(native, subject, date);
        var forms = MailSortingRules.ExtractBookingForms(MailMessageReader.DirectPreviews(mail, native.Attachments));
        var resolved = BookingFormPriority.Apply(enriched, forms, divisor);
        resolved = MailAttachmentFacts.Apply(resolved, subject);
        return (resolved, MailOrderSegmentRules.Apply(MailIntentRules.Classify(resolved, subject, null, null, "none"), divisor, snapshot));
    }
}
