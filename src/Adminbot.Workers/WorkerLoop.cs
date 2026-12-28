using Adminbot.Application.Background;

namespace Adminbot.Workers;

/// <summary>Sequential, cancellable scheduling shared by bot-scoped delivery, global reports and retention work.</summary>
/// <remarks>There is no timer callback that can overlap a previous iteration. Durable ownership stays in the use case.</remarks>
public static class WorkerLoop
{
    /// <summary>Awaits one scan at a time, then waits for its requested delay or a coalesced wake.</summary>
    /// <param name="cycle">Required application scan. Returns its next non-negative delay, not a retry of an external operation.</param>
    /// <param name="onFailure">Reports a failed scan and returns the delay before polling again. Never include payloads in diagnostics.</param>
    /// <param name="stoppingToken">Host lifetime; cancellation during a scan or wait is a normal stop.</param>
    /// <param name="initialDelay">Optional non-negative startup delay used by maintenance, zero for immediate scans.</param>
    /// <param name="wake">Optional process-local signal for outbox producers; a timed scan still covers missed signals.</param>
    /// <param name="clock">Optional test clock for scheduled delays. Semaphore timeouts always use elapsed system time.</param>
    /// <returns>Completes once the last in-flight scan has returned and the host has requested shutdown.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A schedule returned a negative delay or a delay outside timer limits.</exception>
    /// <remarks>Success and failure schedules may differ. Only the use case can determine which claims are eligible on the next scan.</remarks>
    /// <example><code>await WorkerLoop.RunAsync(ScanAsync, LogAndBackOff, stoppingToken);</code></example>
    public static async Task RunAsync(WorkCycle cycle, Func<Exception, TimeSpan> onFailure, CancellationToken stoppingToken,
        TimeSpan initialDelay = default, SemaphoreSlim? wake = null, TimeProvider? clock = null)
    {
        var delay = initialDelay;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
                if (delay > TimeSpan.Zero)
                {
                    if (wake is null)
                        await Task.Delay(delay, clock ?? TimeProvider.System, stoppingToken);
                    else
                        await wake.WaitAsync(delay, stoppingToken);
                }

                stoppingToken.ThrowIfCancellationRequested();
                try { delay = await cycle(stoppingToken); }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                {
                    delay = onFailure(error);
                }

                // A calendar boundary can pass while a scan is running. Yield before immediately catching up.
                if (delay == TimeSpan.Zero) await Task.Yield();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    /// <summary>Runs an already bounded snapshot in order; one broken destination cannot abort the rest.</summary>
    /// <typeparam name="T">Detached job input, scoped to its original bot and destination.</typeparam>
    /// <param name="items">Required finite read result. No additional items are fetched while processing this batch.</param>
    /// <param name="deliver">Handles one row, including any ownership check, attempt fence, external call and outcome persistence.</param>
    /// <param name="report">Receives the failing row and exception. Report identifiers and safe codes only; do not replay.</param>
    /// <param name="token">Host cancellation. Cancelling stops admission of the next item.</param>
    /// <returns>Completes when every item was visited or throws on host cancellation. It does not assert delivery.</returns>
    /// <exception cref="OperationCanceledException">Shutdown interrupted the batch.</exception>
    /// <remarks>Rows still owned after a failure remain subject to their own lease and uncertainty policy.</remarks>
    /// <example><code>await WorkerLoop.VisitAsync(rows, DeliverAsync, ReportFailure, token);</code></example>
    public static async Task VisitAsync<T>(IReadOnlyCollection<T> items, Func<T, CancellationToken, Task> deliver,
        Action<T, Exception> report, CancellationToken token)
    {
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            try { await deliver(item, token); }
            catch (Exception error) when (!token.IsCancellationRequested) { report(item, error); }
        }
    }

    /// <summary>Runs short maintenance transactions up to a per-table budget, yielding between successful batches.</summary>
    /// <param name="limit">Positive maximum number of transactions from the validated retention policy.</param>
    /// <param name="batch">Executes one independent deletion or compaction and returns affected rows; zero ends this table.</param>
    /// <param name="token">Maintenance shutdown signal forwarded to each transaction.</param>
    /// <returns>Sum of committed row counts; zero if nothing was eligible. No rollback of already committed batches.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The configured budget is not positive.</exception>
    /// <exception cref="OperationCanceledException">Shutdown was requested before or during a transaction.</exception>
    /// <remarks>Never holds a database context between invocations. Eligibility must be checked again in the actual write.</remarks>
    /// <example><code>var removed = await WorkerLoop.DrainAsync(20, PruneCompletedAsync, token);</code></example>
    public static async Task<int> DrainAsync(int limit, Func<CancellationToken, Task<int>> batch, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var total = 0;
        for (var i = 0; i < limit; i++)
        {
            token.ThrowIfCancellationRequested();
            var count = await batch(token);
            if (count == 0) break;
            total = checked(total + count);
            await Task.Yield();
        }
        return total;
    }
}
