namespace AiBot.Domain;

public sealed record MailCandidate(string Value, string Source, string Evidence)
{
    public string? RawValue { get; init; }
    public string? SourceId { get; init; }
    public int? Start { get; init; }
    public int? Length { get; init; }
    public Guid? SourceMailId { get; init; }
    public int? SourceRevision { get; init; }
    public string Operation { get; init; } = "observe";
}
public sealed record MailField(string Key, string Label, IReadOnlyList<MailCandidate> Candidates,
    bool RequiresReview = false, string? ReviewEvidence = null)
{
    public bool HasConflict => RequiresReview || Candidates.Select(c => c.Value)
        .Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any();
}
public sealed record MailAttachment(string Name, string Preview, string? Note)
{
    public bool IsDirect { get; init; } = true;
}
public sealed record MailAnalysis(string Category, string Body, IReadOnlyList<MailField> Fields,
    IReadOnlyList<MailAttachment> Attachments, string Engine, IReadOnlyList<string> References)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<MailField> BookingFormFields { get; init; } = [];
    public IReadOnlyList<MailField> AiSuggestions { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public int? RuleVersion { get; init; }
    public Guid? RecognitionModelId { get; init; }
    public string? PromptVersion { get; init; }
    public string? RecognitionModelName { get; init; }
    public DateTimeOffset? ModelConfigUpdatedAt { get; init; }
    public MailClassification? Classification { get; init; }
    public IReadOnlyList<string> PipelineStages { get; init; } = [];
    public IReadOnlyList<MailOrderContext> OrderContext { get; init; } = [];
    public IReadOnlyList<MailOrderSegment> AiSegments { get; init; } = [];
}
public sealed record MailReview(string Category, Dictionary<string, string> Fields, bool Confirmed)
{
    public IReadOnlyList<string> ClearedFields { get; init; } = [];
    public int? RestoredFromRevision { get; init; }
}
public sealed record SortedMail(Guid Id, string Fingerprint, string Subject, string Sender, string Source,
    DateTimeOffset ReceivedAt, int Revision, MailAnalysis Analysis, MailReview? Review);
public sealed record MailListItem(Guid Id, string Subject, string Sender, string Source, string Category,
    bool Confirmed, DateTimeOffset ReceivedAt)
{
    public IReadOnlyDictionary<string, string> Summary { get; init; } = new Dictionary<string, string>();
}
public sealed record MailAudit(string Action, string Operator, DateTimeOffset At);
public sealed record MailClassification(string? RoutingCategory, string ContentCategory,
    IReadOnlyList<string> Intents, string? LockedCategory, string LockSource);
public sealed record MailRevision(int Revision, MailAnalysis Analysis, MailReview? Review,
    string Action, string Operator, DateTimeOffset At);
public sealed record MailOrderSegment(string Label, Guid? OrderId, IReadOnlyList<MailField> Fields);
