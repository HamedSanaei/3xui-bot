using Adminbot.Workers;
using Xunit;

/// <summary>Thread-safe synthetic UTC clock for storage deadlines, independent of report cutoffs and host time.</summary>
/// <remarks>Scheduling tests use cancellation or explicit queue signals instead of advancing real timers.</remarks>
internal sealed class BackgroundTestClock : TimeProvider
{
    /// <summary>Instant in UTC ticks, shared by fresh store instances in one test only.</summary>
    private long _ticks = new DateTimeOffset(2026, 11, 7, 12, 0, 0, TimeSpan.Zero).Ticks;

    /// <summary>Returns the current simulated instant without reading the machine clock.</summary>
    /// <returns>A UTC timestamp used by lease predicates and receipts, never real operational time.</returns>
    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

    /// <summary>Moves past a lease or rate limit without delaying the test process.</summary>
    /// <param name="elapsed">Required elapsed duration in the scenario, normally non-negative.</param>
    /// <remarks>Advances storage time only; it does not trigger timer callbacks.</remarks>
    /// <example><code>clock.Advance(TimeSpan.FromMinutes(11));</code></example>
    internal void Advance(TimeSpan elapsed) => Interlocked.Add(ref _ticks, elapsed.Ticks);
}

/// <summary>Checks scheduler ordering and bounded work without a network, production timer or financial service.</summary>
public sealed class BackgroundScheduleTests
{
    /// <summary>Failures are isolated; a burst of wakes must not overlap scans and shutdown cancels a pending delay.</summary>
    /// <returns>Completes after one failed cycle and one successful catch-up, without a third scan.</returns>
    /// <remarks>The day-long delay can end only through an explicit coalesced wake or cancellation.</remarks>
    [Fact]
    public async Task Scans_do_not_overlap_or_block_shutdown()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var signal = new SemaphoreSlim(0, 1);
        var scans = 0;
        var faults = 0;
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = WorkerLoop.RunAsync(async ct =>
        {
            if (++scans == 1)
            {
                await first.Task.WaitAsync(ct);
                throw new TimeoutException();
            }
            second.SetResult();
            return TimeSpan.FromDays(1);
        }, ex =>
        {
            Assert.IsType<TimeoutException>(ex);
            faults++;
            return TimeSpan.FromDays(1);
        }, stop.Token, wake: signal);

        signal.Release();
        Assert.Equal(1, scans);
        first.SetResult();
        await second.Task.WaitAsync(stop.Token);
        stop.Cancel();
        await running;
        Assert.Equal(1, faults);
        Assert.Equal(2, scans);
    }

    /// <summary>A broken bot cannot cancel a healthy delivery; host shutdown stops admission immediately.</summary>
    /// <returns>Completes after exercising both exception isolation and explicit cancellation.</returns>
    /// <remarks>The failed item is reported once, never implicitly requeued by the scheduler.</remarks>
    [Fact]
    public async Task A_bad_bot_is_isolated_and_shutdown_stops_the_next_item()
    {
        using var stop = new CancellationTokenSource();
        List<int> seen = [], faults = [];
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            WorkerLoop.VisitAsync<int>([1, 2, 3], (id, _) =>
            {
                seen.Add(id);
                if (id == 1) throw new IOException();
                stop.Cancel();
                return Task.CompletedTask;
            }, (id, _) => faults.Add(id), stop.Token));
        Assert.Equal([1, 2], seen);
        Assert.Equal([1], faults);
    }

    /// <summary>A cleanup budget never exceeds the configured cap and a short empty batch stops future writes.</summary>
    /// <returns>Completes after checking immediate catch-up, interrupted initial delay and bounded maintenance.</returns>
    /// <remarks>Only simulated row counts are returned; no customer tables are opened.</remarks>
    [Fact]
    public async Task Maintenance_budget_and_delay_are_bounded()
    {
        Assert.Equal(6, await WorkerLoop.DrainAsync(2, _ => Task.FromResult(3), default));
        var calls = 0;
        Assert.Equal(1, await WorkerLoop.DrainAsync(10, _ => Task.FromResult(++calls == 1 ? 1 : 0), default));
        Assert.Equal(2, calls);
        using var stop = new CancellationTokenSource();
        var task = WorkerLoop.RunAsync(_ => throw new InvalidOperationException(), ex => throw ex, stop.Token, TimeSpan.FromDays(1));
        stop.Cancel();
        await task;
        using var done = new CancellationTokenSource();
        await WorkerLoop.RunAsync(_ =>
        {
            done.Cancel();
            return Task.FromResult(TimeSpan.Zero);
        }, ex => throw ex, done.Token);
    }
}
