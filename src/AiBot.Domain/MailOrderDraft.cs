namespace AiBot.Domain;

public sealed record MailOrderValue(string Value, Guid SourceMailId, int SourceRevision, string Source, string Evidence);
public sealed record MailOrderDraft(Guid Id, string Scope, string Title, int Revision, string Status,
    IReadOnlyDictionary<string, MailOrderValue> Fields, DateTimeOffset UpdatedAt);
public sealed record MailOrderChange(string Key, string? Before, MailOrderValue? After);
public sealed record MailOrderEvent(Guid Id, Guid OrderId, Guid MailId, int MailRevision, string Segment,
    string Kind, string Status, int ExpectedRevision, IReadOnlyList<MailOrderChange> Changes,
    string Operator, DateTimeOffset CreatedAt, string? AppliedBy, DateTimeOffset? DecidedAt = null, int? AppliedRevision = null, Guid? RevertsEvent = null);
public sealed record MailOrderLink(Guid OrderId, Guid MailId, string Segment, string Reason, string Operator, bool Active = true, bool Confirmed = false);
public sealed record MailOrderDetails(MailOrderDraft Draft, IReadOnlyList<MailOrderEvent> Events, IReadOnlyList<MailOrderLink> Links)
{
    public IReadOnlyList<MailOrderDraft> MergeTargets { get; init; } = [];
    public IReadOnlyList<MailOrderMerge> Merges { get; init; } = [];
}
public sealed record MailOrderMerge(Guid Id, Guid SourceId, Guid TargetId, int SourceRevisionAfter, int TargetRevisionAfter,
    string Reason, string Operator, bool Reverted);
public sealed record MailOrderMatch(Guid OrderId, string Scope, string Title, IReadOnlyList<string> MatchingKeys, IReadOnlyList<string> ConflictingKeys);
public sealed record MailOrderContext(Guid OrderId, int Revision, string Scope, string Status, IReadOnlyDictionary<string, MailOrderValue> Fields);
