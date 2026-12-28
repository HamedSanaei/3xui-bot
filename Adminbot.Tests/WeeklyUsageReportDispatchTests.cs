using Adminbot.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

public sealed partial class ConcurrencyTests
{
    /// <summary>Global reports that cannot be claimed must never queue behind an active SQLite writer.</summary>
    /// <param name="status">Stored status for the global weekly key; Processing is seeded with a live lease.</param>
    /// <returns>A task proving that a real competing transaction does not block the read-only poll.</returns>
    /// <remarks>Regression for production SQLITE_BUSY on a no-op UPDATE after the report was already sent.</remarks>
    [Theory]
    [InlineData(UsageReportDispatchStatuses.Sent)]
    [InlineData(UsageReportDispatchStatuses.DeliveryRecordedWithError)]
    [InlineData(UsageReportDispatchStatuses.Processing)]
    public async Task Global_weekly_ineligible_report_skips_writer_admission(string status)
    {
        using var databases = new Databases();
        const string key = "weekly:20261107";
        var now = DateTime.UtcNow;
        await using var blocker = databases.Users.CreateDbContext();
        blocker.UsageReportDispatches.Add(new UsageReportDispatch
        {
            ReportKey = key,
            PeriodStartUtc = now.AddDays(-7),
            PeriodEndUtc = now,
            Status = status,
            AttemptCount = 1,
            LeaseUntilUtc = status == UsageReportDispatchStatuses.Processing ? now.AddMinutes(10) : null
        });
        await blocker.SaveChangesAsync();
        // Hold the same process-local writer turn used in production while leaving WAL reads available.
        await using var transaction = await blocker.Database.BeginTransactionAsync();
        await blocker.Database.ExecuteSqlRawAsync("UPDATE UsageReportDispatches SET AttemptCount = AttemptCount WHERE ReportKey = 'weekly:20261107'");
        var connection = new SqliteConnectionStringBuilder(blocker.Database.GetDbConnection().ConnectionString)
        {
            DefaultTimeout = 1,
            Pooling = false
        };
        var factory = new UserDbContextFactory(new DbContextOptionsBuilder<UserDbContext>().UseSqlite(connection.ToString()).Options);
        var store = new UsageReportDispatchStore(factory);
        Assert.Null(await store.TryClaimAsync(key, now.AddDays(-7), now, default));
        await using var verify = factory.CreateDbContext();
        var row = await verify.UsageReportDispatches.AsNoTracking().SingleAsync();
        Assert.Equal(status, row.Status);
        Assert.Equal(1, row.AttemptCount);
    }

    /// <summary>A new or expired global report still grants just one claim across concurrent workers.</summary>
    /// <param name="expired">True to recover a previously attempted expired processing lease; false for a missing row.</param>
    /// <returns>A task proving one row, one new claim and a live lease after contention.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Global_weekly_new_or_expired_report_still_has_one_atomic_claim(bool expired)
    {
        using var databases = new Databases();
        const string key = "weekly:20261107";
        var now = DateTime.UtcNow;
        if (expired)
        {
            await using var seed = databases.Users.CreateDbContext();
            seed.UsageReportDispatches.Add(new UsageReportDispatch
            {
                ReportKey = key,
                PeriodStartUtc = now.AddDays(-7),
                PeriodEndUtc = now,
                Status = UsageReportDispatchStatuses.Processing,
                AttemptCount = 1,
                LeaseUntilUtc = now.AddMinutes(-1)
            });
            await seed.SaveChangesAsync();
        }

        var store = new UsageReportDispatchStore(databases.Users);
        var claims = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(
            () => store.TryClaimAsync(key, now.AddDays(-7), now, default))));
        Assert.Single(claims, claimed => claimed.HasValue);
        await using var verify = databases.Users.CreateDbContext();
        var row = await verify.UsageReportDispatches.AsNoTracking().SingleAsync();
        Assert.Equal(UsageReportDispatchStatuses.Processing, row.Status);
        Assert.Equal(expired ? 2 : 1, row.AttemptCount);
        Assert.True(row.LeaseUntilUtc > now);
    }

    /// <summary>A renderer overtaken by another worker cannot send or turn a consumed barrier back into Failed.</summary>
    /// <returns>Completes after crash simulation, lease theft, and repeated fresh store opens on the same synthetic SQLite file.</returns>
    /// <remarks>Only preparation is reclaimable. A lost Telegram acknowledgement must not produce a second channel photo.</remarks>
    [Fact]
    public async Task Global_weekly_send_barrier_survives_crash_and_stale_renderer()
    {
        using var databases = new Databases();
        const string key = "weekly:20261107";
        var clock = new BackgroundTestClock();
        var now = clock.GetUtcNow().UtcDateTime;
        var store = new UsageReportDispatchStore(databases.Users, clock);
        var old = Assert.IsType<DateTime>(await store.TryClaimAsync(key, now.AddDays(-7), now, default));
        clock.Advance(TimeSpan.FromMinutes(11));
        // Mimic a slow chart producer resuming after a different process reclaimed preparation.
        var current = Assert.IsType<DateTime>(await store.TryClaimAsync(key, now.AddDays(-7), now, default));
        Assert.False(await store.TryStartGlobalSendAsync(key, old, default));
        await store.MarkFailedAsync(key, old, "old_renderer", default);
        Assert.True(await store.TryStartGlobalSendAsync(key, current, default));
        Assert.False(await store.TryStartGlobalSendAsync(key, current, default));
        await store.MarkFailedAsync(key, current, "late_failure", default);

        store = new UsageReportDispatchStore(databases.Users, clock);
        Assert.Null(await store.TryClaimAsync(key, now.AddDays(-7), now, default));
        await store.MarkSendOutcomeAsync(key, UsageReportDispatchStatuses.DeliveryUncertain, "timeout", default);
        Assert.Null(await store.TryClaimAsync(key, now.AddDays(-7), now, default));
        await using var verify = databases.Users.CreateDbContext();
        var result = await verify.UsageReportDispatches.AsNoTracking().SingleAsync();
        Assert.Equal(UsageReportDispatchStatuses.DeliveryUncertain, result.Status);
        Assert.Equal(2, result.AttemptCount);
    }

    /// <summary>Global and tenant reports obey the flood-wait deadline across a restart without delaying other keys.</summary>
    /// <param name="tenant">True selects a synthetic seller; false selects the central owned logger.</param>
    /// <returns>Completes after proving only one fresh send can start when the stored delay expires.</returns>
    /// <remarks>Only a definite rejection reopens the boundary. An acknowledgement cannot be downgraded by fallback persistence.</remarks>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Weekly_retry_after_is_durable_and_key_scoped(bool tenant)
    {
        using var databases = new Databases();
        var key = tenant ? "tenantweekly:20261107:owner" : "weekly:20261107";
        var clock = new BackgroundTestClock();
        var now = clock.GetUtcNow().UtcDateTime;
        var store = new UsageReportDispatchStore(databases.Users, clock);
        async Task<bool> Begin()
        {
            if (tenant) return await store.TryStartTenantSendAsync(key, now.AddDays(-7), now, default);
            return await store.TryClaimAsync(key, now.AddDays(-7), now, default) is DateTime deadline &&
                await store.TryStartGlobalSendAsync(key, deadline, default);
        }

        Assert.True(await Begin());
        await store.MarkSendOutcomeAsync(key, UsageReportDispatchStatuses.Failed, "telegram_429", default, 600);
        store = new UsageReportDispatchStore(databases.Users, clock);
        Assert.False(await Begin());
        Assert.Contains(key, await store.GetNonRetryableKeysAsync([key], default));
        await using var db = databases.Users.CreateDbContext();
        Assert.True((await db.UsageReportDispatches.AsNoTracking().SingleAsync()).LeaseUntilUtc >= now.AddSeconds(601));
        clock.Advance(TimeSpan.FromSeconds(601));
        Assert.True(await Begin());
        await store.MarkSentAsync(key, 45, default);
        await store.MarkDeliveryRecordedWithErrorAsync(key, 45, "late_write", default);
        Assert.False(await Begin());
        var row = await db.UsageReportDispatches.AsNoTracking().SingleAsync();
        Assert.Equal(UsageReportDispatchStatuses.Sent, row.Status);
        Assert.Equal(45, row.TelegramMessageId);
    }
}
