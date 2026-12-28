using System.Globalization;
using Adminbot.Workers;
using System.Linq.Expressions;
using Adminbot.Domain;
using Adminbot.Domain.Logging;
using Microsoft.EntityFrameworkCore;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

/// <summary>
/// Persists claims and outcomes for scheduled usage-report delivery in <c>users.db</c>.
/// </summary>
/// <remarks>
/// The database unique key is the final concurrency guard. The service never uses <c>credentials.db</c> and every
/// operation owns an independent EF context so Telegram receivers and hosted workers do not share tracking state.
/// Only global preparation has a reclaimable lease. All photo sends use a non-reclaimable SendStarted boundary.
/// </remarks>
public sealed class UsageReportDispatchStore
{
    private readonly UserDbContextFactory _contextFactory;
    /// <summary>UTC source shared by lease admission, report acknowledgements and flood-wait deadlines.</summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// Creates the dispatch store.
    /// </summary>
    /// <param name="contextFactory">Per-operation users.db context factory.</param>
    /// <param name="clock">Optional UTC deadline clock; defaults to system time, unrelated to Tehran reporting boundaries.</param>
    /// <remarks>One context per conditional write; the clock is never substituted for a bot's reporting period.</remarks>
    /// <example><code>var reports = new UsageReportDispatchStore(factory);</code></example>
    public UsageReportDispatchStore(UserDbContextFactory contextFactory, TimeProvider clock = null)
    {
        _contextFactory = contextFactory;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>
    /// Atomically creates and claims one scheduled report unless it was already sent or has a live lease.
    /// </summary>
    /// <param name="reportKey">Stable global key such as <c>weekly:20260718</c>; must not be empty.</param>
    /// <param name="periodStartUtc">Inclusive UTC reporting boundary.</param>
    /// <param name="periodEndUtc">Exclusive UTC reporting boundary.</param>
    /// <param name="cancellationToken">Token used for all users.db operations.</param>
    /// <returns>The UTC preparation lease deadline to present at the send barrier, or null when another owner or prior send wins.</returns>
    /// <remarks>
    /// Failed preparation and explicit rejections can be reclaimed after their retry time. Before a Telegram call,
    /// atomically replace the exact live preparation lease with a non-expiring send barrier. Only preparation
    /// under the new protocol can expire safely. Legacy failures/leases are held for review by the migration.
    /// Existing reports that cannot be claimed are checked read-only and never queue for SQLite writer admission.
    /// </remarks>
    /// <exception cref="ArgumentException">The key is empty or outside the global weekly namespace.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels the claim.</exception>
    /// <exception cref="Microsoft.Data.Sqlite.SqliteException">SQLite rejects the read or claim, including writer-admission timeout.</exception>
    /// <example>
    /// <code>
    /// if (await store.TryClaimAsync("weekly:20260718", startUtc, endUtc, cancellationToken) is not DateTime lease)
    ///     return;
    /// </code>
    /// </example>
    public async Task<DateTime?> TryClaimAsync(
        string reportKey,
        DateTime periodStartUtc,
        DateTime periodEndUtc,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(reportKey) || !reportKey.StartsWith("weekly:", StringComparison.Ordinal))
            throw new ArgumentException("A global weekly key is required.", nameof(reportKey));

        var now = _clock.GetUtcNow().UtcDateTime;
        await using var context = _contextFactory.CreateDbContext();
        var report = context.UsageReportDispatches.Where(x => x.ReportKey == reportKey);
        Expression<Func<UsageReportDispatch, bool>> canClaim = x =>
            x.TelegramMessageId == null && x.SentAtUtc == null &&
            (x.Status == UsageReportDispatchStatuses.Pending ||
             (x.Status == UsageReportDispatchStatuses.Failed && (x.LeaseUntilUtc == null || x.LeaseUntilUtc <= now)) ||
             (x.Status == UsageReportDispatchStatuses.Processing &&
              (x.LeaseUntilUtc == null || x.LeaseUntilUtc < now)));

        // Even a zero-row UPDATE queues for a writer turn. Keep the common completed-report poll read-only.
        var eligible = await report.Select(canClaim).Select(value => (bool?)value)
            .SingleOrDefaultAsync(cancellationToken);
        if (eligible == false)
            return null;
        if (eligible == null)
            await EnsureRowExistsAsync(reportKey, periodStartUtc, periodEndUtc, now, cancellationToken);

        var leaseUntil = now.AddMinutes(10);
        // Reapply the same eligibility predicate atomically: the read grants no ownership.
        var affected = await report.Where(canClaim)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, UsageReportDispatchStatuses.Processing)
                .SetProperty(x => x.AttemptCount, x => x.AttemptCount + 1)
                .SetProperty(x => x.LeaseUntilUtc, leaseUntil)
                .SetProperty(x => x.LastError, (string)null)
                .SetProperty(x => x.UpdatedAtUtc, now),
                cancellationToken);
        return affected == 1 ? leaseUntil : null;
    }

    /// <summary>Consumes the exact global generation lease before sending a photo to the central channel.</summary>
    /// <param name="key">Required global period key in users.db, not a tenant or customer identifier.</param>
    /// <param name="lease">UTC lease deadline returned by the successful preparation claim for this key.</param>
    /// <param name="token">Host cancellation, forwarded only to the conditional database write.</param>
    /// <returns>True for the only caller authorized to send. A stale generation, expired lease or existing barrier returns false.</returns>
    /// <remarks>The send barrier survives a crash. Only a proven rejection, never a timeout or lease expiry, permits another send.</remarks>
    /// <example><code>if (!await store.TryStartGlobalSendAsync(key, lease, token)) return;</code></example>
    public async Task<bool> TryStartGlobalSendAsync(string key, DateTime lease, CancellationToken token)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        if (!key.StartsWith("weekly:", StringComparison.Ordinal) || lease <= now) return false;
        await using var db = _contextFactory.CreateDbContext();
        // The lease, not just the report key, fences slow renderers overtaken by the next worker.
        return await db.UsageReportDispatches.Where(x => x.ReportKey == key &&
                x.Status == UsageReportDispatchStatuses.Processing && x.LeaseUntilUtc == lease)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, UsageReportDispatchStatuses.SendStarted)
                .SetProperty(x => x.LeaseUntilUtc, (DateTime?)null)
                .SetProperty(x => x.UpdatedAtUtc, now), token) == 1;
    }

    /// <summary>Loads already-consumed tenant keys before expensive weekly log parsing and chart generation.</summary>
    /// <param name="reportKeys">Bounded unique keys for the current inventory and latest completed week.</param>
    /// <param name="cancellationToken">Host cancellation token for the users.db read.</param>
    /// <returns>Non-retryable keys; an empty set means all supplied targets remain eligible.</returns>
    /// <remarks>Any state other than Pending or Failed is consumed; SendStarted has no expiry. Future retry deadlines are honored.
    /// Recent Failed rows with definite recipient-unavailable codes are temporarily excluded for six hours. Historical
    /// generic telegram_400 rejections remain consumed; this method never repairs or replays them.</remarks>
    /// <example><code>var consumed = await store.GetNonRetryableKeysAsync(keys, cancellationToken);</code></example>
    public async Task<HashSet<string>> GetNonRetryableKeysAsync(
        IReadOnlyCollection<string> reportKeys, CancellationToken cancellationToken)
    {
        if (reportKeys.Count == 0)
            return new HashSet<string>(StringComparer.Ordinal);
        var now = _clock.GetUtcNow().UtcDateTime;
        var recipientCutoff = now - TenantWeeklyDeliveryPolicy.RecipientRetryDelay;
        var recipientCodes = TenantWeeklyDeliveryPolicy.RecipientFailureCodes.ToArray();
        await using var context = _contextFactory.CreateDbContext();
        var keys = await context.UsageReportDispatches.AsNoTracking()
            .Where(x => reportKeys.Contains(x.ReportKey) &&
                        ((x.Status != UsageReportDispatchStatuses.Pending && x.Status != UsageReportDispatchStatuses.Failed) ||
                 (x.Status == UsageReportDispatchStatuses.Failed && x.LeaseUntilUtc > now) ||
                         (x.ReportKey.StartsWith("tenantweekly:") && x.Status == UsageReportDispatchStatuses.Failed &&
                          recipientCodes.Contains(x.LastError) && x.UpdatedAtUtc > recipientCutoff)))
            .Select(x => x.ReportKey).ToListAsync(cancellationToken);
        return new HashSet<string>(keys, StringComparer.Ordinal);
    }

    /// <summary>Records a definite tenant failure before the photo-send barrier without consuming send attempts.</summary>
    /// <param name="reportKey">Required tenantweekly key within the existing 64-character limit; never a financial or global report key.</param>
    /// <param name="periodStartUtc">Inclusive completed-week UTC boundary.</param>
    /// <param name="periodEndUtc">Exclusive completed-week UTC boundary.</param>
    /// <param name="errorCode">Required sanitized failure code, never raw Telegram descriptions or credentials.</param>
    /// <param name="permanent">True for definitive unexpected API rejection; false for retryable pre-send route/recipient failure.</param>
    /// <param name="cancellationToken">Token for users.db insertion and conditional update only.</param>
    /// <returns>A task after a Pending/Failed row is recorded; concurrent SendStarted, delivered, uncertain or rejected rows are never modified.</returns>
    /// <remarks>No external request runs in database work. Recipient codes receive their delay through GetNonRetryableKeysAsync;
    /// AttemptCount stays unchanged because no photo claim occurred. Existing terminal/historical records cannot be revived.</remarks>
    /// <exception cref="ArgumentException">The tenant key or sanitized code is invalid.</exception>
    /// <example><code>await store.RecordTenantPreSendFailureAsync(key, startUtc, endUtc, code, false, token);</code></example>
    public async Task RecordTenantPreSendFailureAsync(string reportKey, DateTime periodStartUtc, DateTime periodEndUtc,
        string errorCode, bool permanent, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(reportKey) || !reportKey.StartsWith("tenantweekly:", StringComparison.Ordinal) || reportKey.Length > 64 ||
            string.IsNullOrWhiteSpace(errorCode) || errorCode.Length > 100 || errorCode.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '_')))
            throw new ArgumentException("A tenant report key and sanitized failure code are required.");
        var now = _clock.GetUtcNow().UtcDateTime;
        await EnsureRowExistsAsync(reportKey, periodStartUtc, periodEndUtc, now, cancellationToken);
        await using var context = _contextFactory.CreateDbContext();
        // Never release another worker's crossed send barrier or turn an old terminal row into a retry.
        await context.UsageReportDispatches.Where(x => x.ReportKey == reportKey &&
                (x.Status == UsageReportDispatchStatuses.Pending || x.Status == UsageReportDispatchStatuses.Failed))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, permanent ? UsageReportDispatchStatuses.Rejected : UsageReportDispatchStatuses.Failed)
                .SetProperty(x => x.LastError, errorCode).SetProperty(x => x.UpdatedAtUtc, now), cancellationToken);
    }

    /// <summary>Durably crosses the tenant photo send boundary exactly once across concurrent processes.</summary>
    /// <param name="reportKey">Tenant key at most 64 characters, derived from week, internal bot id, owner and identity.</param>
    /// <param name="periodStartUtc">Inclusive completed-week UTC boundary.</param>
    /// <param name="periodEndUtc">Exclusive completed-week UTC boundary.</param>
    /// <param name="cancellationToken">Token for the database operation, before any Telegram request.</param>
    /// <returns>True only for the caller that atomically changes Pending or Failed to SendStarted.</returns>
    /// <remarks>
    /// a crash after this barrier requires reconciliation, not a blind resend. Failed rows respect Telegram's retry deadline.
    /// a crash after this barrier requires reconciliation, not a blind resend. The global lease API is unchanged.
    /// </remarks>
    /// <exception cref="ArgumentException">The key is empty or exceeds the existing database limit.</exception>
    /// <example><code>if (await store.TryStartTenantSendAsync(key, startUtc, endUtc, token)) await SendPhotoAsync();</code></example>
    public async Task<bool> TryStartTenantSendAsync(
        string reportKey, DateTime periodStartUtc, DateTime periodEndUtc, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(reportKey) || !reportKey.StartsWith("tenantweekly:", StringComparison.Ordinal) || reportKey.Length > 64)
            throw new ArgumentException("A bounded tenant usage report key is required.", nameof(reportKey));
        var now = _clock.GetUtcNow().UtcDateTime;
        await EnsureRowExistsAsync(reportKey, periodStartUtc, periodEndUtc, now, cancellationToken);
        await using var context = _contextFactory.CreateDbContext();
        // The unique insert plus this database CAS protects multiple hosted cycles and processes, without a lease.
        var affected = await context.UsageReportDispatches
            .Where(x => x.ReportKey == reportKey &&
                    (x.Status == UsageReportDispatchStatuses.Pending ||
                     (x.Status == UsageReportDispatchStatuses.Failed && (x.LeaseUntilUtc == null || x.LeaseUntilUtc <= now))))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, UsageReportDispatchStatuses.SendStarted)
                .SetProperty(x => x.AttemptCount, x => x.AttemptCount + 1)
                .SetProperty(x => x.LeaseUntilUtc, (DateTime?)null)
                .SetProperty(x => x.LastError, (string)null)
                .SetProperty(x => x.UpdatedAtUtc, now), cancellationToken);
        return affected == 1;
    }

    /// <summary>Records a global or tenant send outcome without releasing an ambiguous request for retry.</summary>
    /// <param name="reportKey">Exact key whose SendStarted transition this caller won.</param>
    /// <param name="status">Failed for definite no-send/429, Rejected for permanent rejection, or DeliveryUncertain.</param>
    /// <param name="errorCode">Sanitized diagnostic code or exception type, never raw API messages or credentials.</param>
    /// <param name="cancellationToken">Token for persistence; callers normally use an independent cleanup token.</param>
    /// <param name="retryAfterSeconds">Optional Telegram flood-wait in seconds; an additional second prevents early retries.</param>
    /// <returns>A task completing after the outcome is durable, or no change if the send was already acknowledged.</returns>
    /// <exception cref="ArgumentException">The requested state is not an allowed report failure outcome.</exception>
    /// <remarks>Only SendStarted is updated. A failed persistence leaves that non-retryable boundary in place.</remarks>
    /// <example><code>await store.MarkSendOutcomeAsync(key, UsageReportDispatchStatuses.DeliveryUncertain, "telegram_500", token);</code></example>
    public async Task MarkSendOutcomeAsync(
        string reportKey, string status, string errorCode, CancellationToken cancellationToken, int? retryAfterSeconds = null)
    {
        if (status != UsageReportDispatchStatuses.Failed &&
            status != UsageReportDispatchStatuses.Rejected &&
            status != UsageReportDispatchStatuses.DeliveryUncertain)
            throw new ArgumentException("Invalid report send outcome.", nameof(status));
        var now = _clock.GetUtcNow().UtcDateTime;
        DateTime? next = status == UsageReportDispatchStatuses.Failed && retryAfterSeconds.HasValue
            ? now.AddSeconds(Math.Max(0, retryAfterSeconds.Value) + 1L) : null;
        var safeError = string.IsNullOrWhiteSpace(errorCode) ? "report_delivery_failure" :
            errorCode.Length <= 1800 ? errorCode : errorCode[..1800];
        await using var context = _contextFactory.CreateDbContext();
        await context.UsageReportDispatches.Where(x => x.ReportKey == reportKey &&
                x.Status == UsageReportDispatchStatuses.SendStarted)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, status)
                .SetProperty(x => x.LeaseUntilUtc, next)
                .SetProperty(x => x.LastError, safeError)
                .SetProperty(x => x.UpdatedAtUtc, now), cancellationToken);
    }

    /// <summary>
    /// Marks a claimed report as delivered after Telegram returns a concrete message.
    /// </summary>
    /// <param name="reportKey">Stable report key previously claimed by the worker.</param>
    /// <param name="telegramMessageId">Positive Telegram message id returned for the logger channel or exact tenant owner.</param>
    /// <param name="cancellationToken">Token used for the users.db update.</param>
    /// <returns>A task completing after the send has been recorded or an already terminal row has been left intact.</returns>
    /// <remarks>Only an outstanding send barrier accepts an acknowledgement. A slow writer cannot replace a final outcome.</remarks>
    /// <example><code>await store.MarkSentAsync(key, messageId, token);</code></example>
    public async Task MarkSentAsync(string reportKey, int telegramMessageId, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        await using var context = _contextFactory.CreateDbContext();
        await context.UsageReportDispatches
            .Where(x => x.ReportKey == reportKey && x.Status == UsageReportDispatchStatuses.SendStarted)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, UsageReportDispatchStatuses.Sent)
                .SetProperty(x => x.TelegramMessageId, telegramMessageId)
                .SetProperty(x => x.SentAtUtc, now)
                .SetProperty(x => x.LeaseUntilUtc, (DateTime?)null)
                .SetProperty(x => x.LastError, (string)null)
                .SetProperty(x => x.UpdatedAtUtc, now),
                cancellationToken);
    }

    /// <summary>
    /// Releases a report for a later retry after a definite generation or pre-delivery failure.
    /// </summary>
    /// <param name="reportKey">Stable report key previously claimed by the worker.</param>
    /// <param name="lease">Exact UTC preparation lease from the failed generator; never a send barrier.</param>
    /// <param name="error">Sanitized failure class, not an exception message, channel name or report content.</param>
    /// <param name="cancellationToken">Cancellation token for the database update.</param>
    /// <returns>Completes after releasing the matching preparation lease, or without changing a newer or terminal claim.</returns>
    /// <remarks>Once the photo might be in transit, this path cannot authorize a resend.</remarks>
    /// <example><code>await store.MarkFailedAsync(key, lease, "chart_generation", token);</code></example>
    public async Task MarkFailedAsync(string reportKey, DateTime lease, string error, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var safeError = string.IsNullOrWhiteSpace(error) ? "report_generation_failed" :
            error.Length <= 1800 ? error : error[..1800];
        await using var context = _contextFactory.CreateDbContext();
        await context.UsageReportDispatches
            .Where(x => x.ReportKey == reportKey && x.Status == UsageReportDispatchStatuses.Processing && x.LeaseUntilUtc == lease)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, UsageReportDispatchStatuses.Failed)
                .SetProperty(x => x.LeaseUntilUtc, (DateTime?)null)
                .SetProperty(x => x.LastError, safeError)
                .SetProperty(x => x.UpdatedAtUtc, now), cancellationToken);
    }

    /// <summary>
    /// Records a terminal, non-retryable state when Telegram accepted the report but normal sent-state persistence failed.
    /// </summary>
    /// <param name="reportKey">Stable report key previously claimed by the worker.</param>
    /// <param name="telegramMessageId">Positive message id already returned by Telegram for the global or tenant-owner photo.</param>
    /// <param name="error">Sanitized persistence error retained for operator reconciliation.</param>
    /// <param name="cancellationToken">Token used for this best-effort users.db update.</param>
    /// <returns>A task that completes after the duplicate-prevention state is persisted.</returns>
    /// <remarks>
    /// Only a still outstanding send barrier is updated. A durable Sent result takes precedence over this fallback. Retrying
    /// the send after a database-only failure would duplicate the weekly report for its channel or exact owner.
    /// </remarks>
    /// <example>
    /// <code>
    /// await store.MarkDeliveryRecordedWithErrorAsync(
    ///     "weekly:20260718", telegramMessageId, persistenceError.GetType().Name, CancellationToken.None);
    /// </code>
    /// </example>
    public async Task MarkDeliveryRecordedWithErrorAsync(
        string reportKey,
        int telegramMessageId,
        string error,
        CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var safeError = string.IsNullOrWhiteSpace(error)
            ? "Weekly usage report was delivered but sent-state persistence failed."
            : error.Length <= 1800 ? error : error[..1800];
        await using var context = _contextFactory.CreateDbContext();
        await context.UsageReportDispatches
            .Where(x => x.ReportKey == reportKey && x.Status == UsageReportDispatchStatuses.SendStarted)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, UsageReportDispatchStatuses.DeliveryRecordedWithError)
                .SetProperty(x => x.TelegramMessageId, telegramMessageId)
                .SetProperty(x => x.SentAtUtc, now)
                .SetProperty(x => x.LeaseUntilUtc, (DateTime?)null)
                .SetProperty(x => x.LastError, safeError)
                .SetProperty(x => x.UpdatedAtUtc, now),
                cancellationToken);
    }

    /// <summary>
    /// Inserts the unique report row, tolerating a concurrent insert by another process.
    /// </summary>
    /// <param name="reportKey">Unique report key.</param>
    /// <param name="periodStartUtc">Inclusive UTC report boundary.</param>
    /// <param name="periodEndUtc">Exclusive UTC report boundary.</param>
    /// <param name="nowUtc">UTC creation timestamp.</param>
    /// <param name="cancellationToken">Token used for the insert.</param>
    /// <returns>A task that completes when the row exists.</returns>
    private async Task EnsureRowExistsAsync(
        string reportKey,
        DateTime periodStartUtc,
        DateTime periodEndUtc,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        await using var context = _contextFactory.CreateDbContext();
        if (await context.UsageReportDispatches.AsNoTracking().AnyAsync(x => x.ReportKey == reportKey, cancellationToken))
            return;

        context.UsageReportDispatches.Add(new UsageReportDispatch
        {
            ReportKey = reportKey,
            PeriodStartUtc = periodStartUtc,
            PeriodEndUtc = periodEndUtc,
            Status = UsageReportDispatchStatuses.Pending,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc
        });
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // A concurrent process may insert the same unique ReportKey first. Verify that exact row before treating
            // the exception as a harmless race; storage failures must remain visible to the worker.
            await using var verificationContext = _contextFactory.CreateDbContext();
            if (!await verificationContext.UsageReportDispatches
                    .AsNoTracking()
                    .AnyAsync(x => x.ReportKey == reportKey, cancellationToken))
            {
                throw;
            }
        }
    }
}

/// <summary>
/// Sends one aggregate owned-plus-tenant usage dashboard after each completed Tehran week.
/// </summary>
/// <remarks>
/// The latest due Saturday boundary is evaluated immediately at startup and every minute, so a service restart after
/// 00:01 catches up the most recently completed week. Delivery uses the default owned bot and central logger channel;
/// it does not call the payment logger and therefore does not trigger database backups.
/// </remarks>
public sealed class WeeklyUsageReportHostedService : BackgroundService
{
    private readonly IConfiguration _configuration;
    private readonly UsageAnalyticsService _analytics;
    private readonly UsageReportChartRenderer _chartRenderer;
    private readonly UsageReportDispatchStore _dispatchStore;
    private readonly BotRegistry _botRegistry;
    private readonly BotClientProvider _botClientProvider;
    private readonly ILogger<WeeklyUsageReportHostedService> _logger;

    /// <summary>
    /// Creates the weekly report worker and its delivery dependencies.
    /// </summary>
    /// <param name="configuration">Reloadable configuration containing the enable flag and logger fallback.</param>
    /// <param name="analytics">Shared log/database usage aggregator.</param>
    /// <param name="chartRenderer">Cross-platform PNG renderer.</param>
    /// <param name="dispatchStore">Durable users.db claim and delivery store.</param>
    /// <param name="botRegistry">Registry used to select the default owned logging bot.</param>
    /// <param name="botClientProvider">Provider used to obtain that bot's Telegram client.</param>
    /// <param name="logger">Structured operational logger.</param>
    public WeeklyUsageReportHostedService(
        IConfiguration configuration,
        UsageAnalyticsService analytics,
        UsageReportChartRenderer chartRenderer,
        UsageReportDispatchStore dispatchStore,
        BotRegistry botRegistry,
        BotClientProvider botClientProvider,
        ILogger<WeeklyUsageReportHostedService> logger)
    {
        _configuration = configuration;
        _analytics = analytics;
        _chartRenderer = chartRenderer;
        _dispatchStore = dispatchStore;
        _botRegistry = botRegistry;
        _botClientProvider = botClientProvider;
        _logger = logger;
    }

    /// <summary>
    /// Polls the latest due Tehran-week report and exits only when the host is stopping.
    /// </summary>
    /// <param name="stoppingToken">Host shutdown token.</param>
    /// <returns>A task representing the worker lifetime.</returns>
    /// <remarks>A serial one-minute schedule retries scans only. A report past its send barrier is not automatically resent.</remarks>
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        WorkerLoop.RunAsync(async ct =>
        {
            var config = _configuration.Get<AppConfig>() ?? new AppConfig();
            if (config.WeeklyUsageReportEnabled)
                await TrySendLatestDueReportAsync(config, ct);
            return TimeSpan.FromMinutes(1);
        }, error =>
        {
            _logger.LogError("Weekly usage report worker iteration failed. ErrorType={ErrorType}", error.GetType().Name);
            return TimeSpan.FromMinutes(1);
        }, stoppingToken);

    /// <summary>
    /// Claims, builds, and sends the latest Saturday-to-Saturday report whose 00:01 due time has passed.
    /// </summary>
    /// <param name="config">Current application configuration snapshot.</param>
    /// <param name="cancellationToken">Host shutdown token.</param>
    /// <returns>Completes after an idle poll, a safe preparation failure, or one fenced send attempt.</returns>
    /// <remarks>Busy admission defers without rendering. A preparation lease is consumed before Telegram. Explicit flood
    /// waits retain their deadline; an unknown outcome, including host interruption, cannot revive a report.</remarks>
    /// <exception cref="OperationCanceledException">The host requested shutdown.</exception>
    /// <example><code>await TrySendLatestDueReportAsync(current, stoppingToken);</code></example>
    private async Task TrySendLatestDueReportAsync(AppConfig config, CancellationToken cancellationToken)
    {
        var nowIran = _analytics.GetIranNow();
        var periodEndIran = GetLatestDueSaturday(nowIran);
        var periodStartIran = periodEndIran.AddDays(-7);
        var reportKey = "weekly:" + periodEndIran.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var periodStartUtc = _analytics.ConvertIranTimeToUtc(periodStartIran);
        var periodEndUtc = _analytics.ConvertIranTimeToUtc(periodEndIran);

        DateTime lease;
        try
        {
            if (await _dispatchStore.TryClaimAsync(reportKey, periodStartUtc, periodEndUtc, cancellationToken) is not DateTime deadline)
                return;
            lease = deadline;
        }
        catch (Exception ex) when (SqliteOperation.IsBusy(ex) && !cancellationToken.IsCancellationRequested)
        {
            // No report send has started; let the next scheduled poll retry instead of competing again now.
            _logger.LogDebug("Weekly usage report claim deferred by SQLite contention. reportKey={ReportKey}", reportKey);
            return;
        }

        var started = false;
        int? deliveredMessageId = null;
        try
        {
            var currentWeek = await _analytics.GetReportAsync(
                periodStartIran,
                7,
                botIdFilter: null,
                includeSales: true,
                cancellationToken);
            var previousWeek = await _analytics.GetReportAsync(
                periodStartIran.AddDays(-7),
                7,
                botIdFilter: null,
                includeSales: true,
                cancellationToken);
            var png = _chartRenderer.RenderWeeklyComparison(currentWeek, previousWeek);
            var caption = WeeklyUsageReportContent.BuildCaption(currentWeek, previousWeek);
            var defaultBot = _botRegistry.DefaultBot
                             ?? throw new InvalidOperationException("Default owned bot is not available for weekly report delivery.");
            // Resolved through the shared destination contract so a malformed legacy value fails with the same clear
            // error as a missing one, instead of reaching ChatId and throwing a local argument error whose text would
            // include the configured value. The per-bot channel keeps precedence over the global legacy key.
            var loggerChannel = TelegramDestination.SelectValid(defaultBot.LoggerChannel, config.LoggerChannel);
            if (loggerChannel.Length == 0)
                throw new InvalidOperationException("Central logger channel is not configured or is not a valid Telegram destination for weekly usage reports.");

            var botClient = _botClientProvider.GetClient(defaultBot.Id);
            await using var imageStream = new MemoryStream(png, writable: false);
            if (!await _dispatchStore.TryStartGlobalSendAsync(reportKey, lease, cancellationToken))
                return;
            started = true;
            var sentMessage = await botClient.SendPhoto(
                chatId: new ChatId(loggerChannel),
                photo: InputFile.FromStream(imageStream, $"weekly-usage-{periodEndIran:yyyyMMdd}.png"),
                caption: caption,
                parseMode: ParseMode.Html,
                cancellationToken: cancellationToken);

            if (sentMessage == null || sentMessage.MessageId <= 0)
                throw new InvalidOperationException("Telegram returned no valid message for the weekly usage report.");

            deliveredMessageId = sentMessage.MessageId;
            await _dispatchStore.MarkSentAsync(reportKey, sentMessage.MessageId, cancellationToken);
            _logger.LogInformation(
                "Weekly usage report sent. reportKey={ReportKey}, messageId={MessageId}, periodStartIran={PeriodStartIran}, periodEndIran={PeriodEndIran}",
                reportKey,
                sentMessage.MessageId,
                UsageAnalyticsService.FormatPersianDate(periodStartIran),
                UsageAnalyticsService.FormatPersianDate(periodEndIran));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (deliveredMessageId.HasValue)
            {
                await TryMarkDeliveredReportForManualReconciliationAsync(
                    reportKey,
                    deliveredMessageId.Value,
                    "Host cancellation interrupted sent-state persistence after Telegram delivery.");
            }
            throw;
        }
        catch (Exception ex)
        {
            if (deliveredMessageId.HasValue)
            {
                await TryMarkDeliveredReportForManualReconciliationAsync(
                    reportKey,
                    deliveredMessageId.Value,
                    ex.GetType().Name);
                _logger.LogError(
                    "Weekly usage report requires acknowledgement recovery. ErrorType={ErrorType}, reportKey={ReportKey}, messageId={MessageId}",
                    ex.GetType().Name,
                    reportKey,
                    deliveredMessageId.Value);
            }
            else
            {
                var code = ex.GetType().Name;
                if (!started)
                    await _dispatchStore.MarkFailedAsync(reportKey, lease, code, CancellationToken.None);
                else if (ex is Telegram.Bot.Exceptions.ApiRequestException { ErrorCode: 429 } limited)
                    await _dispatchStore.MarkSendOutcomeAsync(reportKey, UsageReportDispatchStatuses.Failed,
                        "telegram_429", CancellationToken.None, limited.Parameters?.RetryAfter);
                else
                    await _dispatchStore.MarkSendOutcomeAsync(reportKey, UsageReportDispatchStatuses.DeliveryUncertain,
                        code, CancellationToken.None);
                _logger.LogError("Weekly usage report failed. reportKey={ReportKey}, started={Started}, ErrorType={ErrorType}",
                    reportKey, started, code);
            }
        }
    }

    /// <summary>
    /// Best-effort persists a terminal duplicate-prevention state after Telegram has already accepted the report image.
    /// </summary>
    /// <param name="reportKey">Stable completed-week report key.</param>
    /// <param name="telegramMessageId">Positive Telegram message id proving that delivery occurred.</param>
    /// <param name="error">Persistence or shutdown error that prevented the normal sent transition.</param>
    /// <returns>A task that completes after the reconciliation state is saved or its failure is logged.</returns>
    /// <remarks>
    /// This helper never attempts another Telegram send. If users.db itself is unavailable, the existing processing
    /// lease remains the last guard and operators must reconcile the channel message before the lease expires.
    /// </remarks>
    private async Task TryMarkDeliveredReportForManualReconciliationAsync(
        string reportKey,
        int telegramMessageId,
        string error)
    {
        try
        {
            await _dispatchStore.MarkDeliveryRecordedWithErrorAsync(
                reportKey,
                telegramMessageId,
                error,
                CancellationToken.None);
        }
        catch (Exception persistenceException)
        {
            _logger.LogCritical(
                persistenceException,
                "Weekly usage report was delivered but duplicate-prevention state could not be persisted. reportKey={ReportKey}, messageId={MessageId}",
                reportKey,
                telegramMessageId);
        }
    }

    /// <summary>
    /// Finds the latest Saturday midnight whose 00:01 Tehran due time has passed.
    /// </summary>
    /// <param name="nowIran">Current Tehran-local time.</param>
    /// <returns>Tehran-local Saturday midnight that ends the latest due completed week.</returns>
    private static DateTime GetLatestDueSaturday(DateTime nowIran)
    {
        var daysSinceSaturday = ((int)nowIran.DayOfWeek - (int)DayOfWeek.Saturday + 7) % 7;
        var saturday = nowIran.Date.AddDays(-daysSinceSaturday);
        if (nowIran < saturday.AddMinutes(1))
            saturday = saturday.AddDays(-7);
        return saturday;
    }


}
