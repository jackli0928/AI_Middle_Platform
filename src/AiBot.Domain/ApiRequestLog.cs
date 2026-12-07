using System.Text.Json;

namespace AiBot.Domain;

// Records business API parameters for the received message that caused the call.
public sealed class ApiRequestLog
{
    private static readonly HashSet<string> QuoteFields = ["origin", "destination", "piece", "gross_weight", "volume",
        "cargo_type", "company_code", "server_type", "packing", "customs", "delivery_time", "all_content"];
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid ReceivedMessageId { get; private set; }
    public string Service { get; private set; } = "";
    public string Operation { get; private set; } = "";
    public string ParametersJson { get; private set; } = "";
    public string Outcome { get; private set; } = "attempted";
    public DateTimeOffset CreatedAt { get; private set; } = DateTimeOffset.UtcNow;

    private ApiRequestLog() { }

    public ApiRequestLog(Guid receivedMessageId, string service, string operation, string parametersJson)
    {
        if (receivedMessageId == Guid.Empty || service.Length is < 1 or > 24 || operation.Length is < 1 or > 80
            || parametersJson.Length is < 2 or > 131072) throw new ArgumentException("API 请求记录无效。");
        ReceivedMessageId = receivedMessageId;
        Service = service;
        Operation = operation;
        ParametersJson = parametersJson;
    }

    public void Complete(string outcome)
    {
        if (outcome is not ("succeeded" or "failed" or "unknown" or "rejected")) throw new ArgumentException("API 请求结果无效。");
        Outcome = outcome;
    }

    public void UseQuoteApiParameters(JsonElement parameters)
    {
        if (Service != "quote" || parameters.ValueKind != JsonValueKind.Object) return;
        var fields = parameters.EnumerateObject().ToArray();
        if (fields.Length == 0 || fields.Any(x => !QuoteFields.Contains(x.Name))) return;
        var json = JsonSerializer.Serialize(parameters);
        if (json.Length > 131072) return;
        ParametersJson = json;
        Operation = "findPriceInfors";
    }
}
