using Adminbot.Domain;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Adminbot.Application.Background;
using Adminbot.Domain.Background;
using Adminbot.Persistence.Background;
using Microsoft.EntityFrameworkCore;
using Xunit;

public sealed partial class ConcurrencyTests
{
    /// <summary>One deterministic audience and two synthetic Telegram identities, independent of actual credentials.</summary>
    /// <param name="clock">UTC source shared by all simulated instances.</param>
    /// <param name="count">Number of unique recipients in the synthetic store.</param>
    /// <param name="origin">Positive confirmation message id in the synthetic management chat.</param>
    /// <param name="sender">Numeric Telegram bot identity for the original filtered audience.</param>
    /// <returns>Untracked admission snapshot, never shared between writers.</returns>
    /// <remarks>The management route deliberately differs from the delivery route.</remarks>
    private static BroadcastJob Campaign(BackgroundTestClock clock, int count, int origin = 11, long sender = 123) => new()
    {
        Id = Guid.NewGuid().ToString("N"), SenderBotId = $"tenant-{sender}", StatusBotId = "management",
        SenderIdentity = sender, StatusIdentity = 321, AdminChatId = 42, RequestedByTelegramUserId = 42,
        OriginMessageId = origin, StatusMessageId = 77, Total = count, Text = "synthetic",
        CreatedAtUtc = clock.GetUtcNow().UtcDateTime, NotBeforeUtc = clock.GetUtcNow().UtcDateTime,
        UpdatedAtUtc = clock.GetUtcNow().UtcDateTime
    };

    /// <summary>Concurrent submission, interrupted delivery and an old writer cannot broaden the audience or resend an uncertain chat.</summary>
    /// <returns>Completes after two restarts and a final acknowledgement race on the real users database schema.</returns>
    /// <remarks>One recipient can be uncertain, but no recipient can be attempted twice and the owner summary is separate.</remarks>
    [Fact]
    public async Task Broadcast_restart_skips_consumed_recipient_and_stale_completion()
    {
        using var databases = new Databases();
        var clock = new BackgroundTestClock();
        var delay = TimeSpan.FromMilliseconds(50);
        BroadcastOutbox Open() => new(databases.Users.CreateDbContext, clock);
        var jobs = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(() =>
            Open().AcceptAsync(Campaign(clock, 2), [91, 92], default))));
        var id = Assert.Single(jobs.Select(x => x.Id).Distinct());
        Assert.Equal(id, (await Open().AcceptAsync(Campaign(clock, 1), [93], default)).Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Open().AcceptAsync(Campaign(clock, 1, sender: 124), [93], default));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Open().AcceptAsync(Campaign(clock, 2), [91, 91], default));

        var turns = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => Open().ClaimAsync(default))));
        var original = Assert.Single(turns, t => t != null)!;
        Assert.Equal(91, original.ChatId);
        Assert.False(original.IsSummary);
        Assert.False(await BroadcastDispatch.TryRunAsync(Open(), (_, _) => throw new InvalidOperationException(), 1, delay, default));
        clock.Advance(TimeSpan.FromMinutes(3));

        // The server may have accepted the first request. A later host must only consume the send barrier.
        Assert.True(await BroadcastDispatch.TryRunAsync(Open(), (_, _) => throw new InvalidOperationException(), 1, delay, default));
        await Open().FinishAsync(original, new(BroadcastOutcome.Sent), 1, delay, default);
        clock.Advance(delay);
        List<long> visited = [];
        for (var i = 0; i < 2; i++)
        {
            Assert.True(await BroadcastDispatch.TryRunAsync(Open(), (turn, _) =>
            {
                visited.Add(turn.ChatId);
                return Task.FromResult(new BroadcastResult(BroadcastOutcome.Sent));
            }, 1, delay, default));
            clock.Advance(delay);
        }
        Assert.Equal([92L, 42L], visited);
        Assert.Null(await Open().ClaimAsync(default));
        var done = (await Open().FindAsync(id, default))!;
        Assert.Equal(2, done.Processed);
        Assert.Equal(1, done.Uncertain);
        Assert.Equal(1, done.Sent);
        Assert.NotNull(done.CompletedAtUtc);
        Assert.Null(done.Text);
        await using var db = databases.Users.CreateDbContext();
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM BroadcastPages").SingleAsync());
    }

    /// <summary>A per-sender flood deadline survives restart while another sender can progress immediately.</summary>
    /// <returns>Completes after checking cursor boundaries, exact retry counts and payload disposal on terminal summary.</returns>
    /// <remarks>Exhaustion must still delay the next recipient. Lost summary acknowledgement never restarts the audience.</remarks>
    [Fact]
    public async Task Broadcast_flood_backoff_survives_restart_and_other_senders_continue()
    {
        using var databases = new Databases();
        var clock = new BackgroundTestClock();
        var delay = TimeSpan.FromMilliseconds(50);
        var store = new BroadcastOutbox(databases.Users.CreateDbContext, clock);
        var job = await store.AcceptAsync(Campaign(clock, 2), [71, 72], default);
        var first = (await store.ClaimAsync(default))!;
        await store.FinishAsync(first, new(BroadcastOutcome.Deferred, 429, 30), 1, delay, default);
        clock.Advance(TimeSpan.FromSeconds(30));
        var next = new BroadcastOutbox(databases.Users.CreateDbContext, clock);
        await next.AcceptAsync(Campaign(clock, 1, 12), [73], default);
        Assert.Null(await next.ClaimAsync(default));
        await next.AcceptAsync(Campaign(clock, 0, 13, 987), [], default);
        var other = (await next.ClaimAsync(default))!;
        Assert.Equal(987, other.Job.SenderIdentity);
        Assert.True(other.IsSummary);
        await next.FinishAsync(other, default, 1, delay, default);
        Assert.True((await store.FindAsync(other.Job.Id, default))!.SummaryUncertain);
        clock.Advance(TimeSpan.FromSeconds(1));
        var retry = (await next.ClaimAsync(default))!;
        Assert.Equal(71, retry.ChatId);
        await next.FinishAsync(retry, new(BroadcastOutcome.Deferred, 429, 30), 1, delay, default);
        Assert.Null(await next.ClaimAsync(default));
        clock.Advance(TimeSpan.FromSeconds(31));
        var follow = (await next.ClaimAsync(default))!;
        Assert.Equal(72, follow.ChatId);
        await next.FinishAsync(follow, new(BroadcastOutcome.Blocked, 403), 1, delay, default);
        var status = (await store.FindAsync(job.Id, default))!;
        Assert.Equal(1, status.RetryAttempts);
        Assert.Equal(1, status.Blocked);
        Assert.Equal(1, status.Failed);
    }

    /// <summary>Large audiences use the original immutable page even when the application restarts at a boundary.</summary>
    /// <returns>Completes after the last customer and admin summary without loading the full list again.</returns>
    /// <remarks>The synthetic completed prefix is seeded in one statement to keep test time independent of page width.</remarks>
    [Fact]
    public async Task Broadcast_last_page_and_plain_text_fallback_are_counted_once()
    {
        using var databases = new Databases();
        var clock = new BackgroundTestClock();
        var store = new BroadcastOutbox(databases.Users.CreateDbContext, clock);
        var job = await store.AcceptAsync(Campaign(clock, 257), Enumerable.Range(1, 257).Select(n => (long)n).ToArray(), default);
        await using var db = databases.Users.CreateDbContext();
        await db.Set<BroadcastJob>().ExecuteUpdateAsync(s => s.SetProperty(x => x.Processed, 256).SetProperty(x => x.Sent, 256));
        var turn = (await store.ClaimAsync(default))!;
        Assert.Equal(257, turn.ChatId);
        await store.FinishAsync(turn, new(BroadcastOutcome.SentPlain), 3, TimeSpan.FromMilliseconds(50), default);
        var result = (await store.FindAsync(job.Id, default))!;
        Assert.Equal(257, result.Sent);
        Assert.Equal(1, result.MarkdownFallbackSent);
        Assert.Throws<InvalidOperationException>(() => BroadcastProgress.Finish(result, default, DateTime.UtcNow, 0, TimeSpan.Zero));
    }

    /// <summary>Bounded cleanup drops old acknowledgement-only data, never live sends, uncertainty, or financial evidence.</summary>
    /// <returns>Completes after two independent scans prove the cutoff and idempotence.</returns>
    /// <remarks>Use old and current rows in the same SQLite database, with a one-row transaction budget.</remarks>
    [Fact]
    public async Task Cleanup_background_receipts_never_remove_open_or_uncertain_jobs()
    {
        using var files = new Databases();
        var clock = new BackgroundTestClock();
        var old = DateTime.UtcNow.AddDays(-60);
        var origin = Campaign(clock, 1, 11);
        var clear = Campaign(clock, 0, 12);
        clear.CompletedAtUtc = old;
        var unclear = Campaign(clock, 1, 13);
        unclear.CompletedAtUtc = old;
        unclear.Uncertain = unclear.Processed = 1;
        var summary = Campaign(clock, 0, 14);
        summary.CompletedAtUtc = old;
        summary.SummaryUncertain = true;
        var recent = Campaign(clock, 0, 15);
        recent.CompletedAtUtc = DateTime.UtcNow;
        await using var db = files.Users.CreateDbContext();
        db.AddRange(origin, clear, unclear, summary, recent);
        await db.SaveChangesAsync();
        var journal = new DailyReminderJournal(files.Users.CreateDbContext);
        Assert.Single(await journal.ClaimAsync(DateOnly.FromDateTime(old), "shop", 42, [1], default));
        Assert.Single(await journal.ClaimAsync(DateOnly.FromDateTime(DateTime.UtcNow), "shop", 42, [1], default));
        var options = new DatabaseCleanupOptions { Enabled = true, BatchSize = 1, MaxBatchesPerTable = 2, MaintenanceEnabled = false };
        using var cleanup = new DatabaseCleanupService(files.Users, files.Inbox, new AppConfig { DatabaseCleanup = options },
            NullLogger<DatabaseCleanupService>.Instance);
        var counts = await cleanup.RunOnceAsync(default);
        Assert.Equal(1, counts["daily"]);
        Assert.Equal(1, counts["broadcasts"]);
        Assert.Single(await db.Set<DailyReminderReceipt>().AsNoTracking().ToListAsync());
        Assert.Equal([11, 13, 14, 15], await db.Set<BroadcastJob>().AsNoTracking().OrderBy(b => b.OriginMessageId)
            .Select(b => b.OriginMessageId).ToListAsync());
        Assert.All((await cleanup.RunOnceAsync(default)).Values, count => Assert.Equal(0, count));
    }

    /// <summary>Overlapping daily groups claim each original client at most once without consuming another bot's keys.</summary>
    /// <returns>Completes after two independent journals race, followed by a duplicate read and a new calendar day.</returns>
    /// <remarks>No duration or email in the key: renames and rescheduling on the same day cannot cause duplicates.</remarks>
    [Fact]
    public async Task Reminder_daily_claim_is_atomic_per_bot_and_owner()
    {
        using var files = new Databases();
        var date = new DateOnly(2026, 11, 7);
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(n => Task.Run(() =>
            new DailyReminderJournal(files.Users.CreateDbContext).ClaimAsync(date, "A", 42, [1, 2 + n, 1], default))));
        Assert.Equal([1, 2, 3], results.SelectMany(x => x).Order().ToArray());
        var journal = new DailyReminderJournal(files.Users.CreateDbContext);
        Assert.Empty(await journal.ClaimAsync(date, "A", 42, [1, 2, 3], default));
        Assert.Empty(await journal.ClaimAsync(date, "A", 0, [1], default));
        Assert.Single(await journal.ClaimAsync(date, "B", 42, [1], default));
        Assert.Single(await journal.ClaimAsync(date, "A", 43, [1], default));
        Assert.Single(await journal.ClaimAsync(date.AddDays(1), "A", 42, [1], default));
    }

    /// <summary>Pre-fence global failures and abandoned leases cannot prove that Telegram did not accept the image.</summary>
    /// <param name="previous">Global status written by the older scheduler before the send boundary was durable.</param>
    /// <returns>Completes after verifying migration, two cold scans, preserved evidence and an independent safe new claim.</returns>
    /// <remarks>Only global retry candidates are ambiguous on upgrade. An unclaimed period, an acknowledged message
    /// and tenant preparation failures must retain their original state; no historical message is sent.</remarks>
    [Theory]
    [InlineData(UsageReportDispatchStatuses.Processing)]
    [InlineData(UsageReportDispatchStatuses.Failed)]
    public async Task Global_weekly_upgrade_never_replays_legacy_dispatch(string previous)
    {
        using var files = new Databases(initialize: false);
        await using var db = files.Users.CreateDbContext();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261227235005_AddOwnedPurchaseOrders");
        var now = DateTime.UtcNow;
        const string key = "weekly:20261107";
        db.UsageReportDispatches.AddRange(
            new UsageReportDispatch { ReportKey = key, Status = previous, LeaseUntilUtc = now.AddMinutes(-2),
                AttemptCount = 1, LastError = "legacy_evidence", PeriodStartUtc = now.AddDays(-7), PeriodEndUtc = now },
            new UsageReportDispatch { ReportKey = "weekly:20261114", Status = UsageReportDispatchStatuses.Pending },
            new UsageReportDispatch { ReportKey = "tenantweekly:20261107:shop", Status = UsageReportDispatchStatuses.Failed },
            new UsageReportDispatch { ReportKey = "weekly:20261031", Status = UsageReportDispatchStatuses.Sent, TelegramMessageId = 761 });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await migrator.MigrateAsync();
        for (var scan = 0; scan < 2; scan++)
        {
            var cold = new UsageReportDispatchStore(files.Users);
            Assert.Null(await cold.TryClaimAsync(key, now.AddDays(-7), now, default));
        }
        var rows = await db.UsageReportDispatches.AsNoTracking().ToDictionaryAsync(row => row.ReportKey);
        Assert.Equal(UsageReportDispatchStatuses.DeliveryUncertain, rows[key].Status);
        Assert.Equal(1, rows[key].AttemptCount);
        Assert.Equal("legacy_evidence", rows[key].LastError);
        Assert.Equal(UsageReportDispatchStatuses.Failed, rows["tenantweekly:20261107:shop"].Status);
        Assert.Equal(761, rows["weekly:20261031"].TelegramMessageId);
        Assert.Equal(UsageReportDispatchStatuses.Sent, rows["weekly:20261031"].Status);
        Assert.Equal(UsageReportDispatchStatuses.Pending, rows["weekly:20261114"].Status);
        Assert.NotNull(await new UsageReportDispatchStore(files.Users)
            .TryClaimAsync("weekly:20261114", now, now.AddDays(7), default));
    }

    /// <summary>Upgrade creates no historical campaigns and keeps already-started weekly sends non-retryable.</summary>
    /// <returns>Completes after migrating an actual earlier SQLite schema twice and reading the original evidence.</returns>
    /// <remarks>The store starts empty. The test exercises only synthetic records and invokes no payment or Telegram provider.</remarks>
    [Fact]
    public async Task Broadcast_upgrade_preserves_existing_dispatch_and_starts_empty()
    {
        using var files = new Databases(initialize: false);
        await using var db = files.Users.CreateDbContext();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261227235005_AddOwnedPurchaseOrders");
        var end = DateTime.UtcNow;
        var store = new UsageReportDispatchStore(files.Users);
        const string period = "tenantweekly:20261107:shop";
        Assert.True(await store.TryStartTenantSendAsync(period, end.AddDays(-7), end, default));
        await migrator.MigrateAsync();
        await migrator.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Empty(await db.Set<DailyReminderReceipt>().ToListAsync());
        Assert.Empty(await db.Set<BroadcastJob>().ToListAsync());
        Assert.False(await store.TryStartTenantSendAsync(period, end.AddDays(-7), end, default));
        Assert.False(await db.WalletLedgerEntries.AnyAsync());
    }
}
