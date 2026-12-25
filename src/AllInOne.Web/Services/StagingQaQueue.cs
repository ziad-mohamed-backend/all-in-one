using System.Threading.Channels;
using AllInOne.Domain;
using AllInOne.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace AllInOne.Web.Services;

public sealed record StagingQaRunView(
    Guid Id,
    int PullRequestRecordId,
    string Status,
    string TriggeredBy,
    string StagingUrl,
    string? GeneratedSpecCode,
    int TotalTests,
    int PassedTests,
    int FailedTests,
    int RetryCount,
    string? AiSummaryMarkdown,
    IReadOnlyList<string> ScreenshotPaths,
    string? ErrorMessage,
    DateTime? StartedAtUtc,
    DateTime? CompletedAtUtc,
    DateTime CreatedAtUtc);

public sealed record PlaywrightEnvironmentStatus(bool Ready, string Label, string Detail);

public sealed record StagingQaReport(
    int Total,
    int Passed,
    int Failed,
    IReadOnlyList<string> FailedTitles,
    IReadOnlyList<string> ErrorLines,
    IReadOnlyList<string> ScreenshotFiles,
    string CombinedErrors);

/// <summary>
/// Serialized background queue so manual clicks and webhook deliveries don't wait for Playwright.
/// </summary>
public sealed class StagingQaQueue(
    IServiceScopeFactory scopeFactory,
    ILogger<StagingQaQueue> logger) : BackgroundService
{
    private readonly Channel<StagingQaJob> _channel = Channel.CreateUnbounded<StagingQaJob>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false
    });

    public void Enqueue(Guid runId) => _channel.Writer.TryWrite(new StagingQaJob(runId, null, null));

    public void EnqueueAuto(int prId, string triggeredBy) => _channel.Writer.TryWrite(new StagingQaJob(null, prId, triggeredBy));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RequeuePendingAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not requeue pending Staging QA runs.");
        }

        try
        {
            await foreach (var job in _channel.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var service = scope.ServiceProvider.GetRequiredService<StagingQaService>();
                    if (job.RunId is Guid runId)
                    {
                        await service.ExecuteRunAsync(runId, stoppingToken);
                    }
                    else if (job.PrId is int prId && job.TriggeredBy is not null)
                    {
                        await service.TryAutoQueueAsync(prId, job.TriggeredBy, stoppingToken);
                        // TryAutoQueueAsync enqueues the run id; if it was written after this job,
                        // the loop picks it up next. Execute immediately when a queued run exists.
                        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                        var queued = await db.StagingQaRuns
                            .Where(r => r.PullRequestRecordId == prId && r.Status == StagingQaStatuses.Queued)
                            .OrderByDescending(r => r.CreatedAtUtc)
                            .Select(r => (Guid?)r.Id)
                            .FirstOrDefaultAsync(stoppingToken);
                        if (queued is Guid queuedId)
                        {
                            await service.ExecuteRunAsync(queuedId, stoppingToken);
                        }
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Staging QA background job failed.");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task RequeuePendingAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var pending = await db.StagingQaRuns
            .Where(r => r.Status == StagingQaStatuses.Queued || r.Status == StagingQaStatuses.Running)
            .Select(r => r.Id)
            .ToListAsync(cancellationToken);
        foreach (var id in pending)
        {
            Enqueue(id);
        }
    }

    private sealed record StagingQaJob(Guid? RunId, int? PrId, string? TriggeredBy);
}
