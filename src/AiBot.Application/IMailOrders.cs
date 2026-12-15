using AiBot.Domain;

namespace AiBot.Application;

public interface IMailOrders
{
    Task<IReadOnlyList<MailOrderDraft>> ListAsync(string? scope, CancellationToken ct);
    Task<MailOrderDetails?> FindAsync(Guid id, CancellationToken ct);
    Task<Guid> CreateAsync(string scope, string title, string actor, CancellationToken ct, Guid? creationKey = null);
    Task<Guid> ProposeAsync(Guid orderId, int expectedRevision, Guid mailId, int mailRevision, string segment,
        string reason, string kind, IReadOnlyDictionary<string, string> selected, string actor, CancellationToken ct);
    Task<bool> DecideAsync(Guid orderId, Guid eventId, int expectedRevision, bool apply, string actor, CancellationToken ct);
    Task<IReadOnlyList<MailOrderMatch>> SuggestAsync(Guid mailId, string scope, CancellationToken ct);
    Task<bool> SetLinkAsync(Guid orderId, int revision, Guid mailId, int mailRevision, string segment, bool active, string reason, string actor, CancellationToken ct);
    Task<Guid> RevertAsync(Guid orderId, Guid eventId, int revision, string reason, string actor, CancellationToken ct);
    Task<Guid> MergeAsync(Guid sourceId, int sourceRevision, Guid targetId, int targetRevision, string reason, string actor, CancellationToken ct);
    Task<bool> UndoMergeAsync(Guid mergeId, int sourceRevision, int targetRevision, string reason, string actor, CancellationToken ct);
}

public interface IMailRevisions
{
    Task<IReadOnlyList<MailRevision>> ListAsync(Guid mailId, CancellationToken ct);
}
