using AiBot.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace AiBot.Web.Models;

public interface IApiRequestDetailsService
{
    Task<IReadOnlyList<ApiRequestDisplay>> ForMessageAsync(Guid messageId, CancellationToken ct);
    Task<IReadOnlyList<QuotePriceGroup>> QuotePricesForMessageAsync(Guid messageId, CancellationToken ct);
}

public sealed class ApiRequestDetailsService(BotDbContext db) : IApiRequestDetailsService
{
    public async Task<IReadOnlyList<ApiRequestDisplay>> ForMessageAsync(Guid messageId, CancellationToken ct)
    {
        var requests = await db.ApiRequests.AsNoTracking().Where(x => x.ReceivedMessageId == messageId)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).Take(20).ToListAsync(ct);
        if (requests.Count > 0) return requests.Select(ApiRequestDisplay.From).ToArray();
        var legacy = await db.BusinessResults.AsNoTracking()
            .Where(x => x.SourceMessageId == messageId && x.Kind == "quote")
            .Select(x => x.DataJson).SingleOrDefaultAsync(ct);
        return ApiRequestDisplay.FromLegacyQuote(legacy);
    }

    public async Task<IReadOnlyList<QuotePriceGroup>> QuotePricesForMessageAsync(Guid messageId, CancellationToken ct)
    {
        var payloads = await db.BusinessResults.AsNoTracking()
            .Where(x => x.SourceMessageId == messageId && x.Kind == "quote" && x.DataJson != "")
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id)
            .Select(x => x.DataJson).ToListAsync(ct);
        return QuotePriceDisplay.FromDataJson(payloads);
    }
}
