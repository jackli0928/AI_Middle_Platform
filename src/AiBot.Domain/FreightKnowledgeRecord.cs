namespace AiBot.Domain;

public sealed class FreightKnowledgeRecord
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public string Kind { get; private set; } = "source";
    public string Title { get; private set; } = "";
    public string Domain { get; private set; } = "general";
    public string TransportMode { get; private set; } = "multimodal";
    public string KnowledgeType { get; private set; } = "reference";
    public string Jurisdiction { get; private set; } = "";
    public string Applicability { get; private set; } = "";
    public string Body { get; private set; } = "";
    public Guid? SourceId { get; private set; }
    public string SourcePublisher { get; private set; } = "";
    public string SourceUrl { get; private set; } = "";
    public string SourceLocator { get; private set; } = "";
    public string OriginalFileName { get; private set; } = "";
    public string StoredFileName { get; private set; } = "";
    public string FileSha256 { get; private set; } = "";
    public DateOnly? EffectiveFrom { get; private set; }
    public DateOnly? EffectiveTo { get; private set; }
    public string Status { get; private set; } = "draft";
    public int Revision { get; private set; }
    public int? PublishedRevision { get; private set; }
    public string UpdatedBy { get; private set; } = "";
    public string ReviewedBy { get; private set; } = "";
    public DateTimeOffset UpdatedAt { get; private set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? PublishedAt { get; private set; }

    public void Update(string kind, string title, string domain, string transportMode, string knowledgeType,
        string jurisdiction, string applicability, string body, Guid? sourceId, string sourcePublisher,
        string sourceUrl, string sourceLocator, DateOnly? effectiveFrom, DateOnly? effectiveTo, string actor)
    {
        if (kind is not ("source" or "article") ||
            domain is not ("general" or "air" or "ocean" or "road" or "rail" or "customs" or "warehouse" or "trade" or "exception") ||
            transportMode is not ("multimodal" or "air" or "ocean" or "road" or "rail") ||
            knowledgeType is not ("reference" or "faq" or "sop" or "rule" or "glossary"))
            throw new ArgumentException("知识分类或类型无效。");
        if (string.IsNullOrWhiteSpace(title) || title.Trim().Length > 240 ||
            jurisdiction.Length > 100 || applicability.Length > 500 || body.Length > 30000 ||
            sourcePublisher.Length > 200 || sourceUrl.Length > 1024 || sourceLocator.Length > 300 ||
            string.IsNullOrWhiteSpace(actor) || actor.Length > 80)
            throw new ArgumentException("标题、正文、适用范围或来源字段无效。");
        if (effectiveFrom > effectiveTo) throw new ArgumentException("失效日期不能早于生效日期。");
        if (sourceUrl.Length > 0 && (!Uri.TryCreate(sourceUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))) throw new ArgumentException("来源链接需使用 HTTP 或 HTTPS。");
        if (kind == "source" && sourceId is not null || sourceId == Id)
            throw new ArgumentException("资料不能关联自身或其他来源资料。");
        if (Revision > 0 && kind != Kind)
            throw new ArgumentException("资料与知识条目的类型不能在创建后更改。");
        Kind = kind; Title = title.Trim(); Domain = domain; TransportMode = transportMode;
        KnowledgeType = knowledgeType; Jurisdiction = jurisdiction.Trim(); Applicability = applicability.Trim();
        Body = body.Trim(); SourceId = sourceId; SourcePublisher = sourcePublisher.Trim();
        SourceUrl = sourceUrl.Trim(); SourceLocator = sourceLocator.Trim();
        EffectiveFrom = effectiveFrom; EffectiveTo = effectiveTo;
        UpdatedBy = actor; UpdatedAt = DateTimeOffset.UtcNow;
        Status = "draft"; Revision++;
    }

    public void AttachFile(string originalFileName, string storedFileName, string sha256)
    {
        if (Kind != "source" || originalFileName.Length is < 1 or > 240 ||
            storedFileName.Length is < 1 or > 80 || sha256.Length != 64)
            throw new ArgumentException("资料文件元数据无效。");
        OriginalFileName = originalFileName; StoredFileName = storedFileName; FileSha256 = sha256;
    }

    public void Publish(string reviewer)
    {
        if (Status != "draft" || Revision < 1 || string.IsNullOrWhiteSpace(Body) ||
            Kind == "source" && SourceUrl.Length == 0 && StoredFileName.Length == 0 ||
            Kind == "article" && SourceId is null)
            throw new ArgumentException("发布前需完成正文及可追溯来源。");
        if (string.IsNullOrWhiteSpace(reviewer) || reviewer.Length > 80)
            throw new ArgumentException("审核人无效。");
        Status = "published"; ReviewedBy = reviewer; PublishedAt = DateTimeOffset.UtcNow;
        UpdatedBy = reviewer; UpdatedAt = DateTimeOffset.UtcNow; Revision++;
        PublishedRevision = Revision;
    }

    public void Retire(string actor)
    {
        if (string.IsNullOrWhiteSpace(actor)) throw new ArgumentException("操作人无效。");
        Status = "retired"; PublishedRevision = null;
        UpdatedBy = actor; UpdatedAt = DateTimeOffset.UtcNow; Revision++;
    }
}

public sealed class FreightKnowledgeRevision
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid RecordId { get; private set; }
    public int Number { get; private set; }
    public string SnapshotJson { get; private set; } = "";
    public string ChangedBy { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; } = DateTimeOffset.UtcNow;
    private FreightKnowledgeRevision() { }
    public FreightKnowledgeRevision(FreightKnowledgeRecord record, string actor)
    {
        RecordId = record.Id; Number = record.Revision; ChangedBy = actor;
        SnapshotJson = System.Text.Json.JsonSerializer.Serialize(record);
    }
}
