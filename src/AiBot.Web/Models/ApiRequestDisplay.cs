using System.Text.Encodings.Web;
using System.Text.Json;
using AiBot.Domain;

namespace AiBot.Web.Models;

public sealed record ApiRequestDisplay(string Service, string Operation, string Parameters, string Outcome, DateTimeOffset? Time)
{
    private static readonly JsonSerializerOptions DisplayJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static ApiRequestDisplay From(ApiRequestLog log) => new(log.Service, log.Operation,
        Pretty(log.ParametersJson), log.Outcome, log.CreatedAt);

    public static IReadOnlyList<ApiRequestDisplay> FromLegacyQuote(string? dataJson)
    {
        if (string.IsNullOrWhiteSpace(dataJson)) return [];
        try
        {
            using var data = JsonDocument.Parse(dataJson);
            if (data.RootElement.ValueKind != JsonValueKind.Array) return [];
            return data.RootElement.EnumerateArray()
                .Where(x => x.ValueKind == JsonValueKind.Object && x.TryGetProperty("request", out var request)
                    && request.ValueKind == JsonValueKind.Object)
                .Take(20)
                .Select(x => new ApiRequestDisplay("quote", "get_air_quote",
                    Pretty(x.GetProperty("request").GetRawText()), "historical", null)).ToArray();
        }
        catch (JsonException) { return []; }
    }

    private static string Pretty(string json)
    {
        try
        {
            using var data = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(data.RootElement, DisplayJson);
        }
        catch (JsonException) { return "参数记录格式无效。"; }
    }
}
