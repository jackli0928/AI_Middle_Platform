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
}

public interface IMailRevisions
{
    Task<IReadOnlyList<MailRevision>> ListAsync(Guid mailId, CancellationToken ct);
}
