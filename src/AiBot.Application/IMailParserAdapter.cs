using AiBot.Domain;

namespace AiBot.Application;

public interface IMailParserAdapter
{
    Task<MailAnalysis?> AnalyzeAsync(byte[] raw, MailAnalysis native, string? category, CancellationToken ct,
        IReadOnlyList<byte[]>? related = null, MailRuleSnapshot? snapshot = null, bool allowOllama = true);
}
