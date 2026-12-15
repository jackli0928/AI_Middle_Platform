using AiBot.Application;
using AiBot.Domain;
using MimeKit;
using Npgsql;
using System.Text.Json;

namespace AiBot.Infrastructure;

public sealed partial class PostgresMailSorting
{
    private async Task<MailAnalysis> AnalyzeAsync(byte[] raw, MimeMessage mime, string? category, string? existing, MailRuleSnapshot? snapshot, CancellationToken ct,
        bool rulesOnly = false, string? route = null, string lockSource = "legacy_unknown")
    {
        var references = mime.References.Reverse().Prepend(mime.InReplyTo).OfType<string>()
            .Where(x => !string.IsNullOrWhiteSpace(x)).Take(20).Select(MessageKey).Distinct().Where(x => x != existing).ToArray();
        List<MailAnalysis> related = [];
        if (references.Length > 0)
        {
            await using var command = new NpgsqlCommand("""
                SELECT analysis::text, review::text
                FROM ai_bot.sorted_mail WHERE fingerprint = ANY(@refs)
                ORDER BY array_position(@refs, fingerprint) LIMIT 5
                """, Connection);
            command.Parameters.AddWithValue("refs", references);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var history = JsonSerializer.Deserialize<MailAnalysis>(reader.GetString(0), Json)!;
                var review = reader.IsDBNull(1) ? null : JsonSerializer.Deserialize<MailReview>(reader.GetString(1), Json);
                related.Add(MailEffectiveFields.ForHistory(history, review));
            }
        }
        var subject = MailMessageReader.Trim(mime.Subject, 1000);
        var result = MailSortingRules.Analyze(subject, MailMessageReader.Body(mime), MailMessageReader.Previews(mime),
            references, category, related, snapshot?.VolumeDivisor ?? Math.Clamp(options.Value.VolumeDivisor, 1, 1_000_000), snapshot);
        // Historical originals bypass confirmed-value and shipment identity checks; use guarded native history instead.
        var original = legacy is null ? null : await legacy.AnalyzeAsync(raw, result, category, ct, null, snapshot,
            allowOllama: !rulesOnly && snapshot is null);
        var parsed = original ?? result;
        DateOnly? mailDate = mime.Headers.Contains(HeaderId.Date) && mime.Date != DateTimeOffset.MinValue
            ? DateOnly.FromDateTime(mime.Date.Date) : null;
        var enriched = BookingInstructionRules.Enrich(parsed, subject, mailDate, categoryLocked: category is not null);
        var directForms = MailSortingRules.ExtractBookingForms(MailMessageReader.DirectPreviews(mime, result.Attachments));
        IReadOnlyList<MailField> bookingForms = original?.BookingFormFields ?? directForms;
        if (original is not null)
            foreach (var corrected in directForms.Where(field => field.Key == "volume" &&
                         field.Candidates.Count == 1 && field.Candidates[0].Evidence.StartsWith("PDF 货量表 Measurement/CBM 列 · ", StringComparison.Ordinal)))
            {
                var source = corrected.Candidates[0].Source;
                bookingForms = bookingForms.Where(field => field.Key != corrected.Key || field.RequiresReview ||
                    !field.Candidates.Any(candidate => candidate.Source == source)).Append(corrected).ToArray();
            }
        var resolved = BookingFormPriority.Apply(enriched, bookingForms,
            snapshot?.VolumeDivisor ?? Math.Clamp(options.Value.VolumeDivisor, 1, 1_000_000));
        var final = original is not null || rulesOnly || snapshot is not null
            ? resolved : await model.SuggestAsync(subject, resolved, category, ct);
        return MailIntentRules.Classify(final, subject, route, category, lockSource) with { RuleVersion = snapshot?.Version,
            PipelineStages = ["mime", "referenced-history", "native-rules", original is null ? "native-result" : "legacy-adapter",
                "booking-instructions", "booking-form-priority", "content-intents", "validated-candidates"] };
    }

}
