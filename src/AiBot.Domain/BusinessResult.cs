namespace AiBot.Domain;

// A successful business reply, scoped to the exact conversation that received it.
public sealed class BusinessResult
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid SourceMessageId { get; private set; }
    public Guid RobotId { get; private set; }
    public string ChatType { get; private set; } = "";
    public string ChatId { get; private set; } = "";
    public string SenderUserId { get; private set; } = "";
    public string Kind { get; private set; } = "";
    public string Content { get; private set; } = "";
    public string DataJson { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; } = DateTimeOffset.UtcNow;

    private BusinessResult() { }

    public BusinessResult(ReceivedMessage source, string kind, string content, string dataJson = "")
    {
        if (string.IsNullOrWhiteSpace(kind) || kind.Length > 20
            || kind.Any(ch => !char.IsAsciiLetterLower(ch) && !char.IsAsciiDigit(ch) && ch is not ('_' or '-'))
            || string.IsNullOrWhiteSpace(content)
            || content.Length > 65536 || dataJson.Length > 131072)
            throw new ArgumentException("业务结果无效或过长。");
        SourceMessageId = source.Id;
        RobotId = source.RobotId;
        ChatType = source.ChatType;
        ChatId = source.ChatId;
        SenderUserId = source.SenderUserId;
        Kind = kind;
        Content = content;
        DataJson = dataJson;
    }
}
