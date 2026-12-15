namespace AiBot.Application;

public sealed record MailTrainingEvidence(string Value, string RawValue, string SourceId, string Quote, int Start, int Length);
public sealed record MailTrainingReviewCase(string Id, string ThreadId, string Split, string Subject, string Body,
    string ExpectedCategory, IReadOnlyDictionary<string, string> ExpectedFields, bool FullyAnnotated,
    IReadOnlyDictionary<string, MailTrainingEvidence> EligibleExtractionFields, IReadOnlyList<string> NeedsQa,
    IReadOnlyList<AiBot.Domain.MailAttachment> Attachments, int SourceRevision);
public interface IMailTrainingExport
{
    Task<IReadOnlyList<MailTrainingReviewCase>> TrainingReviewCasesAsync(CancellationToken ct);
}
