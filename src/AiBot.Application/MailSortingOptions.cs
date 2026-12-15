namespace AiBot.Application;

public sealed class MailSortingOptions
{
    public int PollSeconds { get; set; } = 60;
    public int VolumeDivisor { get; set; } = 6000;
    public int ModelTimeoutSeconds { get; set; } = 90;
    public int ModelMaxOutputTokens { get; set; } = 8192;
    public int OcrTimeoutSeconds { get; set; } = 120;
    public int OcrMaxOutputTokens { get; set; } = 8192;
    public string OllamaModel { get; set; } = "";
    public string PythonExecutable { get; set; } = "";
    public bool EnableLegacyParser { get; set; }
    public string PythonParserDirectory { get; set; } = "";
    public string RulesSnapshot { get; set; } = "";
    public Dictionary<string, string> Routes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<SortingMailbox> Mailboxes { get; set; } = [];
}

public sealed class SortingMailbox
{
    public bool Enabled { get; set; }
    public string Name { get; set; } = "";
    public string Protocol { get; set; } = "imap";
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string Username { get; set; } = "";
    public string Address { get; set; } = "";
    public string Folder { get; set; } = "INBOX";
    public string Category { get; set; } = "";
    public bool ImportRecent { get; set; }
}
