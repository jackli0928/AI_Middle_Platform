namespace AiBot.Application;

public sealed record MailOcrRegion(int Page, string Text, IReadOnlyList<double>? Box, bool Handwritten);
public sealed record MailOcrResult(Guid Id, Guid MailId, int MailRevision, int AttachmentIndex, Guid ModelId,
    IReadOnlyList<MailOcrRegion> Regions, DateTimeOffset CreatedAt);
public interface IMailOcr
{
    Task<MailOcrResult> RecognizeAttachmentAsync(Guid mailId, int revision, int attachmentIndex, string actor, CancellationToken ct);
    Task<IReadOnlyList<MailOcrResult>> OcrResultsAsync(Guid mailId, CancellationToken ct);
    Task<bool> SuggestFromOcrAsync(Guid mailId, int revision, Guid resultId, bool originalChecked, string actor, CancellationToken ct);
}
