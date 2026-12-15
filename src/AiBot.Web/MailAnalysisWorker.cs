using AiBot.Application;

public sealed class MailAnalysisWorker(IServiceScopeFactory scopes, DatabaseState database, ILogger<MailAnalysisWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (database.Ready)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    if (await scope.ServiceProvider.GetRequiredService<IMailAnalysisJobs>().ProcessNextAsync(stoppingToken)) continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning("邮件后台分析暂未完成（{Type}），持久任务将重试。", ex.GetType().Name); }
            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        }
    }
}
