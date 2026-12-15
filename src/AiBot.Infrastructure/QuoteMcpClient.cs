using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text;
using System.Diagnostics;
using System.Text.RegularExpressions;
using AiBot.Application;
using Microsoft.Extensions.Configuration;

namespace AiBot.Infrastructure;

public sealed class QuoteMcpInputException(IReadOnlyList<string> missingFields) : Exception("报价工具要求补充或确认询价条件。")
{
    public IReadOnlyList<string> MissingFields { get; } = missingFields;
}

public sealed class QuoteMcpCargoDetailsException(string question) : Exception(question)
{
    public string Question { get; } = question;
}

public sealed class QuoteMcpUpstreamException(string status, bool transient) : Exception("报价 MCP 上游接口不可用。")
{
    public string Status { get; } = status;
    public bool Transient { get; } = transient;
}

public sealed record QuoteMcpDiagnostics(string Status, int RawQuotes, string ReturnedOrigins, string DisplayedOrigins)
{
    public static QuoteMcpDiagnostics From(JsonElement data)
    {
        var status = data.TryGetProperty("status", out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()! : "unknown";
        var quotes = data.TryGetProperty("quotes", out var rows) && rows.ValueKind == JsonValueKind.Array ? rows : default;
        var origins = quotes.ValueKind == JsonValueKind.Array
            ? quotes.EnumerateArray().Select(row => row.ValueKind == JsonValueKind.Object
                && row.TryGetProperty("line", out var line) && line.ValueKind == JsonValueKind.String
                    ? Regex.Match(line.GetString()!, @"^\s*([A-Za-z]{3})(?=\s*(?:-|→))").Groups[1].Value.ToUpperInvariant() : "")
                .Where(code => code.Length > 0).GroupBy(code => code)
                .Select(group => $"{group.Key}:{group.Count()}") : [];
        var reply = data.TryGetProperty("customerReply", out var text) && text.ValueKind == JsonValueKind.String
            ? text.GetString() ?? "" : "";
        var displayed = Regex.Matches(reply, @"空运报价｜([A-Z]{3})\s*→")
            .Select(match => match.Groups[1].Value).Distinct(StringComparer.Ordinal);
        return new(status, quotes.ValueKind == JsonValueKind.Array ? quotes.GetArrayLength() : 0,
            string.Join(',', origins), string.Join(',', displayed));
    }
}

public sealed class QuoteMcpClient(HttpClient http, IConfiguration configuration)
{
    public bool Configured => !string.IsNullOrWhiteSpace(configuration["QuoteMcp:ToolName"])
        && (configuration["QuoteMcp:Transport"] == "stdio" && File.Exists(configuration["QuoteMcp:ScriptPath"])
            || configuration["QuoteMcp:Transport"] != "stdio" && Uri.TryCreate(configuration["QuoteMcp:Url"], UriKind.Absolute, out var url)
                && url.Scheme is "https" or "http");

    public async Task<string> QuoteAsync(JsonElement arguments, CancellationToken ct, Action<QuoteMcpDiagnostics>? diagnostics = null,
        Action<string>? resultCapture = null, string? toolOverride = null)
    {
        if (!Configured) throw new InvalidOperationException("报价 MCP 尚未配置。");
        ValidateAirportCodes(arguments);
        var url = configuration["QuoteMcp:Url"]!;
        if (toolOverride is not null and not "filter_air_quote_result")
            throw new ArgumentException("报价工具名称无效。", nameof(toolOverride));
        var tool = toolOverride ?? configuration["QuoteMcp:ToolName"]!;
        var token = configuration["QuoteMcp:Token"];
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        string? session = null;
        async Task<JsonDocument> CallAsync(string method, object? parameters)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.Accept.ParseAdd("text/event-stream");
            if (!string.IsNullOrWhiteSpace(token)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (session is not null) request.Headers.TryAddWithoutValidation("Mcp-Session-Id", session);
            request.Content = JsonContent.Create(new { jsonrpc = "2.0", id = Guid.NewGuid().ToString("N"), method, @params = parameters });
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            response.EnsureSuccessStatusCode();
            if (response.Headers.TryGetValues("Mcp-Session-Id", out var values)) session = values.FirstOrDefault();
            var body = await response.Content.ReadAsStringAsync(deadline.Token);
            if (body.Length > 1024 * 1024) throw new InvalidOperationException("报价 MCP 响应过大。");
            if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
            {
                var data = body.Split('\n').Select(x => x.TrimEnd('\r')).Where(x => x.StartsWith("data:", StringComparison.Ordinal))
                    .Select(x => x[5..].Trim()).LastOrDefault(x => x.StartsWith('{'));
                body = data ?? throw new InvalidOperationException("报价 MCP 未返回结果。");
            }
            var json = JsonDocument.Parse(body);
            if (json.RootElement.TryGetProperty("error", out _)) { json.Dispose(); throw new InvalidOperationException("报价 MCP 调用失败。"); }
            return json;
        }

        if (configuration["QuoteMcp:Transport"] == "stdio")
        {
            for (var attempt = 0; ; attempt++)
            {
                try { return await QuoteStdioAsync(tool, arguments, deadline.Token, diagnostics, resultCapture); }
                // A timeout means the upstream is slow, not flaky; retrying it almost always times out again
                // and just doubles the wait. Only genuinely transient connection errors get one retry.
                catch (QuoteMcpUpstreamException ex) when (ex.Transient && ex.Status != "timeout" && attempt == 0 && !deadline.IsCancellationRequested)
                { await Task.Delay(TimeSpan.FromMilliseconds(500), deadline.Token); }
            }
        }
        using (await CallAsync("initialize", new { protocolVersion = "2025-03-26", capabilities = new { }, clientInfo = new { name = "Li.AiBot", version = "1.0" } })) { }
        using (var notification = new HttpRequestMessage(HttpMethod.Post, url))
        {
            notification.Headers.Accept.ParseAdd("application/json");
            notification.Headers.Accept.ParseAdd("text/event-stream");
            if (!string.IsNullOrWhiteSpace(token)) notification.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (session is not null) notification.Headers.TryAddWithoutValidation("Mcp-Session-Id", session);
            notification.Content = JsonContent.Create(new { jsonrpc = "2.0", method = "notifications/initialized" });
            using var response = await http.SendAsync(notification, deadline.Token);
            response.EnsureSuccessStatusCode();
        }
        using var result = await CallAsync("tools/call", new { name = tool, arguments });
        var payload = result.RootElement.GetProperty("result");
        ThrowIfToolError(payload);
        if (payload.TryGetProperty("structuredContent", out var cargoDetails) && cargoDetails.ValueKind == JsonValueKind.Object
            && cargoDetails.TryGetProperty("status", out var cargoStatus) && cargoStatus.GetString() == "needs_cargo_details")
        { diagnostics?.Invoke(QuoteMcpDiagnostics.From(cargoDetails)); Capture(cargoDetails, resultCapture);
            throw new QuoteMcpCargoDetailsException(ValidateReply(cargoDetails.GetProperty("customerReply").GetString())); }
        if (payload.TryGetProperty("structuredContent", out var noQuote) && noQuote.ValueKind == JsonValueKind.Object
            && noQuote.TryGetProperty("status", out var emptyStatus) && emptyStatus.GetString() == "no_quotes")
        { diagnostics?.Invoke(QuoteMcpDiagnostics.From(noQuote)); Capture(noQuote, resultCapture);
            return NoQuoteReply(noQuote);
        }
        if (payload.TryGetProperty("structuredContent", out var structured) && structured.ValueKind == JsonValueKind.Object
            && structured.TryGetProperty("status", out var quoteStatus) && quoteStatus.GetString() == "quoted"
            && structured.TryGetProperty("customerReply", out var reply) && reply.ValueKind == JsonValueKind.String)
        { diagnostics?.Invoke(QuoteMcpDiagnostics.From(structured)); Capture(structured, resultCapture);
            return ValidateReply(reply.GetString());
        }
        if (payload.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            var raw = content.EnumerateArray().Where(x => x.TryGetProperty("type", out var type) && type.GetString() == "text")
                .Select(x => x.GetProperty("text").GetString()).FirstOrDefault();
            if (raw is not null)
            {
                using var parsed = JsonDocument.Parse(raw);
                if (parsed.RootElement.TryGetProperty("status", out var textCargoStatus)
                    && textCargoStatus.GetString() == "needs_cargo_details")
                { diagnostics?.Invoke(QuoteMcpDiagnostics.From(parsed.RootElement)); Capture(parsed.RootElement, resultCapture);
                    throw new QuoteMcpCargoDetailsException(ValidateReply(parsed.RootElement.GetProperty("customerReply").GetString())); }
                if (parsed.RootElement.TryGetProperty("status", out var quotedStatus) && quotedStatus.GetString() == "quoted"
                    && parsed.RootElement.TryGetProperty("customerReply", out var text) && text.ValueKind == JsonValueKind.String)
                { diagnostics?.Invoke(QuoteMcpDiagnostics.From(parsed.RootElement)); Capture(parsed.RootElement, resultCapture);
                    return ValidateReply(text.GetString());
                }
                if (parsed.RootElement.TryGetProperty("status", out var status) && status.GetString() == "no_quotes")
                { diagnostics?.Invoke(QuoteMcpDiagnostics.From(parsed.RootElement)); Capture(parsed.RootElement, resultCapture);
                    return NoQuoteReply(parsed.RootElement);
                }
            }
        }
        throw new InvalidOperationException("报价工具未返回 customerReply。");
    }

    private static void ValidateAirportCodes(JsonElement arguments)
    {
        static bool IsCode(string code) => code.Length == 3 && code.All(c => c is >= 'A' and <= 'Z');
        if (arguments.ValueKind != JsonValueKind.Object
            || !arguments.TryGetProperty("destination", out var destination)
            || destination.ValueKind != JsonValueKind.String
            || !IsCode(destination.GetString()!))
            throw new QuoteMcpInputException(["destination"]);
        if (arguments.TryGetProperty("origin", out var origin) && origin.ValueKind != JsonValueKind.Null
            && (origin.ValueKind != JsonValueKind.String
                || !origin.GetString()!.Split(',').All(IsCode)))
            throw new QuoteMcpInputException(["origin"]);
        if (arguments.TryGetProperty("company_code", out var companyCode) && companyCode.ValueKind != JsonValueKind.Null
            && (companyCode.ValueKind != JsonValueKind.String
                || AirlineCodeResolver.NormalizeCodes(companyCode.GetString()) != companyCode.GetString()))
            throw new QuoteMcpInputException(["company_code"]);
    }

    private async Task<string> QuoteStdioAsync(string tool, JsonElement arguments, CancellationToken ct,
        Action<QuoteMcpDiagnostics>? diagnostics, Action<string>? resultCapture)
    {
        var start = new ProcessStartInfo("node") { RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false),
            UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(configuration["QuoteMcp:ScriptPath"]!);
        start.Environment["AIR_QUOTE_PL_KEY"] = configuration["QuoteMcp:Token"] ?? "";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动报价 MCP。");
        try
        {
            async Task<JsonDocument> ExchangeAsync(string method, object parameters)
            {
                await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = Guid.NewGuid().ToString("N"), method, @params = parameters }));
                var line = await process.StandardOutput.ReadLineAsync(ct) ?? throw new InvalidOperationException("报价 MCP 已退出。");
                var json = JsonDocument.Parse(line);
                if (json.RootElement.TryGetProperty("error", out _)) { json.Dispose(); throw new InvalidOperationException("报价 MCP 调用失败。"); }
                return json;
            }
            using (await ExchangeAsync("initialize", new { protocolVersion = "2025-03-26", capabilities = new { }, clientInfo = new { name = "Li.AiBot", version = "1.0" } })) { }
            using var result = await ExchangeAsync("tools/call", new { name = tool, arguments });
            var payload = result.RootElement.GetProperty("result");
            ThrowIfToolError(payload);
            var raw = payload.GetProperty("content")[0].GetProperty("text").GetString()!;
            using var quote = JsonDocument.Parse(raw);
            var data = quote.RootElement;
            diagnostics?.Invoke(QuoteMcpDiagnostics.From(data));
            Capture(data, resultCapture);
            if (data.GetProperty("status").GetString() == "needs_cargo_details")
                throw new QuoteMcpCargoDetailsException(ValidateReply(data.GetProperty("customerReply").GetString()));
            if (data.GetProperty("status").GetString() == "no_quotes") return NoQuoteReply(data);
            if (data.GetProperty("status").GetString() != "quoted") throw new InvalidOperationException("报价 MCP 未返回有效报价。");
            return ValidateReply(data.GetProperty("customerReply").GetString());
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }

    private static void Capture(JsonElement data, Action<string>? resultCapture)
    {
        if (resultCapture is null) return;
        var raw = data.GetRawText();
        if (raw.Length <= 131072) resultCapture(raw);
    }

    private static string ValidateReply(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply) || reply.Length > 16384) throw new InvalidOperationException("报价回复为空或过长。");
        return reply;
    }

    private static string NoQuoteReply(JsonElement data) =>
        data.TryGetProperty("customerReply", out var reply) && reply.ValueKind == JsonValueKind.String
            ? ValidateReply(reply.GetString()) : "运价系统未匹配到运价，请咨询航线获取价格，谢谢！";

    private static void ThrowIfToolError(JsonElement payload)
    {
        if (!payload.TryGetProperty("isError", out var error) || error.ValueKind != JsonValueKind.True) return;
        JsonElement data = default;
        JsonDocument? document = null;
        try
        {
            if (payload.TryGetProperty("structuredContent", out var structured) && structured.ValueKind == JsonValueKind.Object)
                data = structured;
            else if (payload.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            {
                var raw = content.EnumerateArray().FirstOrDefault(x => x.TryGetProperty("type", out var type)
                    && type.GetString() == "text" && x.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String);
                if (raw.ValueKind == JsonValueKind.Object) document = JsonDocument.Parse(raw.GetProperty("text").GetString()!);
                if (document is not null) data = document.RootElement;
            }
            if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("status", out var status)
                && status.GetString() == "invalid_arguments")
            {
                var missing = data.TryGetProperty("missingFields", out var fields) && fields.ValueKind == JsonValueKind.Array
                    ? fields.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)
                        .Where(x => x is "destination" or "piece" or "gross_weight" or "volume" or "all_content").Distinct().ToArray()
                    : [];
                throw new QuoteMcpInputException(missing);
            }
            if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("status", out var upstreamStatus)
                && upstreamStatus.ValueKind == JsonValueKind.String)
            {
                var code = upstreamStatus.GetString()!;
                var transient = code is "connection_error" or "timeout";
                if (code == "http_error" && data.TryGetProperty("httpStatus", out var httpStatus)
                    && httpStatus.ValueKind == JsonValueKind.Number && httpStatus.TryGetInt32(out var statusCode))
                    transient = statusCode == 429 || statusCode >= 500;
                throw new QuoteMcpUpstreamException(code, transient);
            }
        }
        catch (JsonException) { /* Malformed tool errors are reported without copying provider content. */ }
        finally { document?.Dispose(); }
        throw new InvalidOperationException("报价 MCP 返回错误。");
    }
}
