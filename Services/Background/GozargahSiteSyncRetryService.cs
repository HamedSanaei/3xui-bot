using Adminbot.Domain;
using Adminbot.Workers;
using Microsoft.EntityFrameworkCore;

/// <summary>Revisits only queued account mirrors; it never posts a website wallet receipt or replays XUI work.</summary>
/// <remarks>The durable event is authoritative. Process-local signals only coalesce wakes for this single consumer.</remarks>
public sealed class GozargahSiteSyncRetryService : BackgroundService
{
    private static readonly SemaphoreSlim WakeSignal = new(0, 1);
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<GozargahSiteSyncRetryService> _logger;

    /// <summary>Wakes the retry scan after an outbox commit without starting a second sender.</summary>
    /// <remarks>One pending signal covers all committed rows; restart or an elapsed timeout covers lost signals.</remarks>
    /// <example><code>GozargahSiteSyncRetryService.Wake();</code></example>
    internal static void Wake()
    {
        try { WakeSignal.Release(); }
        catch (SemaphoreFullException) { }
    }

    /// <summary>Registers the host-side database and sync adapters for a serial schedule.</summary>
    /// <param name="serviceProvider">Root composition container, used only to open a scope per scan.</param>
    /// <param name="logger">Required host logger; emits only counts and error types, never sync content.</param>
    /// <remarks>No service is resolved before the first scan. Each event retains its original buyer/owner routing.</remarks>
    public GozargahSiteSyncRetryService(IServiceProvider serviceProvider, ILogger<GozargahSiteSyncRetryService> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    /// <summary>
    /// Periodically retries pending and failed Gozargah sync events.
    /// </summary>
    /// <param name="stoppingToken">Cancellation token triggered when the host is shutting down.</param>
    /// <returns>A task that completes when the background worker stops.</returns>
    /// <remarks>Each retry execution resolves its own scope. Website requests occur outside local write transactions and retain their existing operation keys.
    /// One interrupted mirror does not abort the remaining targets. Compaction retains each latest successful snapshot and tombstone.</remarks>
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        WorkerLoop.RunAsync(async ct =>
        {
            await using var scope = _serviceProvider.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            var sync = scope.ServiceProvider.GetRequiredService<GozargahSiteSyncService>();
            var events = await db.GozargahSiteSyncEvents.AsNoTracking()
                .Where(x => x.Status == GozargahSiteSyncStatuses.Pending || x.Status == GozargahSiteSyncStatuses.Failed)
                .OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.Id).Take(25).ToListAsync(ct);
            await WorkerLoop.VisitAsync(events, sync.TrySendEventAsync,
                (_, error) => _logger.LogWarning("Gozargah mirror deferred. ErrorType={ErrorType}", error.GetType().Name), ct);
            var compacted = await sync.CompactTerminalEventsAsync(ct);
            if (compacted > 0) _logger.LogInformation("Gozargah terminal outbox compacted. Deleted={Deleted}", compacted);
            return TimeSpan.FromMinutes(2);
        }, error =>
        {
            _logger.LogWarning("Gozargah site sync retry loop failed. ErrorType={ErrorType}", error.GetType().Name);
            return TimeSpan.FromMinutes(2);
        }, stoppingToken, wake: WakeSignal);
}
