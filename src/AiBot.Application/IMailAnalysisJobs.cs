namespace AiBot.Application;

public sealed record MailAnalysisJob(Guid Id, Guid MailId, int ExpectedRevision, string Status, int Attempts,
    string? LastError, DateTimeOffset CreatedAt, DateTimeOffset? FinishedAt);

public interface IMailAnalysisJobs
{
    Task<bool> ProcessNextAsync(CancellationToken ct);
    Task<IReadOnlyList<MailAnalysisJob>> JobsAsync(Guid mailId, CancellationToken ct);
    Task<bool> RetryJobAsync(Guid mailId, Guid jobId, int revision, CancellationToken ct);
}
