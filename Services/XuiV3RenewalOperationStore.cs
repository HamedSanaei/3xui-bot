using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Adminbot.Domain;
using Adminbot.Application.Renewals;
using Adminbot.Domain.Renewals;
using Adminbot.Persistence.Renewals;
using static Adminbot.Domain.Renewals.RenewalEvidence;
using static Adminbot.Domain.Renewals.RenewalIdentity;
using Adminbot.Domain.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// Durable users.db store that makes XUI v3 renewal processing exactly-once.
/// </summary>
/// <remarks>
/// The store owns the atomic transitions of <see cref="XuiV3RenewalOperation"/> rows: unique-key creation,
/// lease-bound processing claims, the single pending/processing to applied transition, the settlement guard, and the
/// read-only panel read-back that resolves ambiguous timeouts. Every transition is a conditional SQL UPDATE so
/// concurrent Telegram receivers, update redelivery, repeated confirm presses, and process restarts converge on one
/// mutation and one settlement. The store never sends another renewal mutation by itself; it only reports whether the
/// panel already holds the absolute target.
/// </remarks>
public class XuiV3RenewalOperationStore
{
    /// <summary>Lease duration for a processing claim, well above any single panel request timeout.</summary>
    public static readonly TimeSpan ClaimLease = TimeSpan.FromMinutes(5);

    /// <summary>Lease duration for a settlement claim before a crashed executor is treated as stale.</summary>
    private static readonly TimeSpan SettlementClaimLease = TimeSpan.FromMinutes(2);

    /// <summary>Lease duration for one background GET-only reconciliation attempt.</summary>
    public static readonly TimeSpan RecoveryLease = TimeSpan.FromMinutes(2);

    /// <summary>Maximum automatic GET-only attempts before an inconclusive operation requires manual review.</summary>
    public const int MaximumAutomaticReconcileAttempts = RenewalRecoveryPolicy.MaximumAutomaticReconcileAttempts;

    /// <summary>Maximum age of an ambiguous operation before automatic recovery escalates it to manual review.</summary>
    public static readonly TimeSpan MaximumAutomaticReconcileAge = RenewalRecoveryPolicy.MaximumAutomaticReconcileAge;

    private readonly UserDbContextFactory _userDbContextFactory;
    private readonly ILogger<XuiV3RenewalOperationStore> _logger;

    /// <summary>
    /// Creates the renewal operation store.
    /// </summary>
    /// <param name="userDbContextFactory">
    /// Per-operation users.db context factory so each atomic transition owns an independent EF change tracker.
    /// </param>
    /// <param name="logger">Logger used only for local reconciliation diagnostics; nothing is forwarded to Telegram.</param>
    public XuiV3RenewalOperationStore(
        UserDbContextFactory userDbContextFactory,
        ILogger<XuiV3RenewalOperationStore> logger)
    {
        _userDbContextFactory = userDbContextFactory;
        _logger = logger;
    }

    /// <summary>
    /// Draft values used to create a new renewal operation row.
    /// </summary>
    public sealed class RenewalOperationDraft
    {
        /// <summary>Stable deduplication key for this confirmation session or tenant order.</summary>
        public string OperationKey { get; set; }

        /// <summary>Runtime bot id owning the flow.</summary>
        public string BotId { get; set; }

        /// <summary>Tenant storefront id, or null for owned bots.</summary>
        public string TenantBotId { get; set; }

        /// <summary>Tenant order id, or null for owned bots.</summary>
        public string TenantBotOrderId { get; set; }

        /// <summary>Telegram user id of the payer or actor.</summary>
        public long TelegramUserId { get; set; }

        /// <summary>XUI client email being renewed.</summary>
        public string TargetEmail { get; set; }

        /// <summary>Normalized panel UUID lock when present; otherwise empty.</summary>
        public string TargetUuid { get; set; }

        /// <summary>Resolved service key.</summary>
        public string ServiceKey { get; set; }

        /// <summary>Exact traffic added in binary gigabytes.</summary>
        public int AddedTrafficGb { get; set; }

        /// <summary>Exact traffic added in bytes.</summary>
        public long AddedTrafficBytes { get; set; }

        /// <summary>Exact duration added in days.</summary>
        public int AddedDurationDays { get; set; }

        /// <summary>Renewal price in Iranian toman.</summary>
        public long PriceToman { get; set; }

        /// <summary>Selected payment method.</summary>
        public string PaymentMethod { get; set; }

        /// <summary>Expected pre-renewal TotalGB in bytes.</summary>
        public long ExpectedTotalBytesBefore { get; set; }

        /// <summary>Expected pre-renewal expiry in milliseconds.</summary>
        public long ExpectedExpiryTimeBefore { get; set; }

        /// <summary>Absolute XUI TotalGB target in bytes.</summary>
        public long TargetTotalBytes { get; set; }

        /// <summary>Absolute XUI expiry target in milliseconds.</summary>
        public long TargetExpiryTime { get; set; }

        /// <summary>Full replacement payload JSON sent to the panel.</summary>
        public string MutationPayloadJson { get; set; }

        /// <summary>
        /// Snapshot of the renewal-controlled fields read before the mutation. It must be produced by
        /// <see cref="BuildPreMutationSnapshotJson"/> from the same fresh client used to calculate the target.
        /// </summary>
        public string PreMutationSnapshotJson { get; set; }

        /// <summary>Whether traffic counters must be reset after the panel update.</summary>
        public bool ShouldResetTraffic { get; set; }

        /// <summary>Whether unlimited renewal arithmetic was applied.</summary>
        public bool IsUnlimited { get; set; }

        /// <summary>
        /// Positive inbound ids observed before renewal for audit compatibility. Renewal does not modify attachment
        /// membership, so this collection is never a mandatory reconciliation success criterion.
        /// </summary>
        public IReadOnlyCollection<int> ExpectedInboundIds { get; set; } = Array.Empty<int>();
    }

    /// <summary>
    /// Raised when another unresolved mutation or settlement already owns the account-level renewal lock.
    /// </summary>
    /// <remarks>
    /// The exception carries only a non-secret operation id. Callers should show a generic temporary-lock message and
    /// must not retry <c>POST /UpdateClient</c> for the newly requested renewal.
    /// </remarks>
    public sealed class AccountRenewalLockedException : InvalidOperationException
    {
        /// <summary>Creates an account-lock exception for the existing unresolved operation.</summary>
        /// <param name="operationId">Non-secret durable operation id that currently owns or represents the lock.</param>
        public AccountRenewalLockedException(string operationId)
            : base("The XUI account has an unresolved renewal operation.")
        {
            OperationId = operationId;
        }

        /// <summary>Non-secret durable id of the operation that blocks the new renewal.</summary>
        public string OperationId { get; }
    }

    /// <summary>
    /// Serializes the exact renewal-controlled pre-mutation state without retaining passwords, SubIds, inbound
    /// attachments, links, or other credentials.
    /// </summary>
    /// <param name="client">
    /// Fresh panel client used to calculate the renewal. It is required and must already have exact UUID/email identity.
    /// </param>
    /// <returns>Compact JSON suitable for <see cref="XuiV3RenewalOperation.PreMutationSnapshotJson"/>.</returns>
    /// <remarks>
    /// The snapshot has no external side effects. Recovery may use it to release a lock only after several successful
    /// GETs over <see cref="PreMutationCommitGrace"/> all prove the controlled state is unchanged.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="client"/> is null.</exception>
    /// <example><code>draft.PreMutationSnapshotJson = BuildPreMutationSnapshotJson(client);</code></example>
    public static string BuildPreMutationSnapshotJson(XuiV3Client client)
    {
        if (client == null)
            throw new ArgumentNullException(nameof(client));

        return JsonConvert.SerializeObject(Observe(client), Formatting.None);
    }

    /// <summary>
    /// Atomically inserts a new operation row or returns the existing row for the same key.
    /// </summary>
    /// <param name="draft">Draft values computed once before the XUI mutation.</param>
    /// <param name="cancellationToken">Token that cancels the users.db insert.</param>
    /// <returns>
    /// The persisted or existing operation and whether this call created it. When <c>Created</c> is false the caller
    /// must treat the returned row as a duplicate and branch on its status instead of mutating XUI again.
    /// </returns>
    /// <remarks>
    /// The SQLite writer transaction repeats the account-level check before inserting. It covers both
    /// normalized identities and unresolved manual-review rows, even without a physical lock key.
    /// </remarks>
    /// <exception cref="ArgumentException">The target cannot be identified or includes a malformed UUID.</exception>
    /// <exception cref="AccountRenewalLockedException">An unresolved operation or conflicting actor owns the key.</exception>
    /// <exception cref="DbUpdateException">An unrelated persistence failure prevented admission.</exception>
    /// <example><code>var (row, first) = await store.CreateOrGetAsync(frozenDraft, token);</code></example>
    public async Task<(XuiV3RenewalOperation Operation, bool Created)> CreateOrGetAsync(
        RenewalOperationDraft draft,
        CancellationToken cancellationToken = default)
    {
        var normalizedUuid = NormalizeUuid(draft.TargetUuid);
        var normalizedEmail = NormalizeEmail(draft.TargetEmail);
        var accountLockKey = BuildAccountLockKey(normalizedUuid, normalizedEmail);
        if (string.IsNullOrEmpty(accountLockKey) ||
            (!string.IsNullOrWhiteSpace(draft.TargetUuid) && string.IsNullOrEmpty(normalizedUuid)))
            throw new ArgumentException("A renewal operation requires a valid target UUID or email.", nameof(draft));

        var operationId = "renew-" + Guid.NewGuid().ToString("N");
        var now = DateTime.UtcNow;
        var row = new XuiV3RenewalOperation
        {
            OperationKey = draft.OperationKey,
            OperationId = operationId,
            BotId = draft.BotId,
            TenantBotId = draft.TenantBotId,
            TenantBotOrderId = draft.TenantBotOrderId,
            TelegramUserId = draft.TelegramUserId,
            TargetEmail = draft.TargetEmail,
            TargetUuid = draft.TargetUuid,
            NormalizedTargetEmail = normalizedEmail,
            NormalizedTargetUuid = normalizedUuid,
            AccountLockKey = accountLockKey,
            RecoveryEligible = true,
            ExpectedInboundIdsJson = JsonConvert.SerializeObject(
                (draft.ExpectedInboundIds ?? Array.Empty<int>())
                    .Where(x => x > 0)
                    .Distinct()
                    .OrderBy(x => x)
                    .ToArray()),
            ServiceKey = draft.ServiceKey,
            AddedTrafficGb = draft.AddedTrafficGb,
            AddedTrafficBytes = draft.AddedTrafficBytes,
            AddedDurationDays = draft.AddedDurationDays,
            PriceToman = draft.PriceToman,
            PaymentMethod = draft.PaymentMethod,
            ExpectedTotalBytesBefore = draft.ExpectedTotalBytesBefore,
            ExpectedExpiryTimeBefore = draft.ExpectedExpiryTimeBefore,
            TargetTotalBytes = draft.TargetTotalBytes,
            TargetExpiryTime = draft.TargetExpiryTime,
            MutationPayloadJson = draft.MutationPayloadJson,
            PreMutationSnapshotJson = draft.PreMutationSnapshotJson,
            ShouldResetTraffic = draft.ShouldResetTraffic,
            IsUnlimited = draft.IsUnlimited,
            Status = XuiV3RenewalOperationStatuses.Pending,
            SettlementStatus = XuiV3RenewalSettlementStatuses.Pending,
            LeaseUntilUtc = now.Add(ClaimLease),
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        await using var context = _userDbContextFactory.CreateDbContext();
        var admission = await RenewalAdmission.ReserveAsync(context, row, cancellationToken);
        if (admission.Operation == null)
            throw new AccountRenewalLockedException(admission.BlockerId ?? "unresolved");
        return (admission.Operation, admission.Created);
    }

    /// <summary>
    /// Finds an unresolved renewal for the exact UUID, with normalized email as a compatibility fallback.
    /// </summary>
    /// <param name="targetUuid">Fresh panel UUID. Invalid or empty values cause email-only matching.</param>
    /// <param name="targetEmail">Fresh panel email used as fallback and to cover historical rows.</param>
    /// <param name="excludedOperationKey">Optional current confirmation key that must not block itself.</param>
    /// <param name="cancellationToken">Token that cancels the users.db read.</param>
    /// <returns>
    /// The oldest detached unresolved operation for the account, or null when a new renewal may acquire the lock.
    /// </returns>
    /// <remarks>
    /// Pending, processing, ambiguous, manual-review, and applied-but-unsettled rows block. Applied-and-settled and
    /// definitively failed rows do not. The database unique lock remains the final concurrency guard after this read.
    /// </remarks>
    /// <example><code>await store.FindBlockingOperationAsync(client.Uuid, client.Email, key, token)</code></example>
    public async Task<XuiV3RenewalOperation> FindBlockingOperationAsync(
        string targetUuid,
        string targetEmail,
        string excludedOperationKey = null,
        CancellationToken cancellationToken = default)
    {
        await using var context = _userDbContextFactory.CreateDbContext();
        return await RenewalAdmission.FindBlockerAsync(
            context,
            NormalizeUuid(targetUuid),
            NormalizeEmail(targetEmail),
            excludedOperationKey,
            cancellationToken);
    }

    /// <summary>
    /// Loads one operation by its stable key.
    /// </summary>
    /// <param name="operationKey">Stable deduplication key.</param>
    /// <param name="cancellationToken">Token that cancels the users.db read.</param>
    /// <returns>The operation row, or null when no operation exists for the key.</returns>
    public async Task<XuiV3RenewalOperation> GetByKeyAsync(
        string operationKey,
        CancellationToken cancellationToken = default)
    {
        await using var context = _userDbContextFactory.CreateDbContext();
        return await context.XuiV3RenewalOperations
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.OperationKey == operationKey, cancellationToken);
    }

    /// <summary>
    /// Claims a freshly created pending operation for the creating executor.
    /// </summary>
    /// <param name="operation">Operation just created by this executor.</param>
    /// <param name="cancellationToken">Token that cancels the conditional update.</param>
    /// <returns>
    /// <c>true</c> when this executor now holds an unexpired processing lease. A separate committed
    /// mutation marker is still mandatory before contacting XUI. On loss the supplied row is left unchanged.
    /// </returns>
    /// <remarks>
    /// A pending row without a mutation marker can be claimed once. An expired lease is never revived.
    /// </remarks>
    /// <example><code>if (!await store.TryClaimFreshAsync(row, token)) return;</code></example>
    public async Task<bool> TryClaimFreshAsync(
        XuiV3RenewalOperation operation,
        CancellationToken cancellationToken = default)
    {
        var claimToken = Guid.NewGuid().ToString("N");
        var now = DateTime.UtcNow;
        var leaseUntil = now.Add(ClaimLease);
        await using var context = _userDbContextFactory.CreateDbContext();
        var updated = await context.XuiV3RenewalOperations
            .Where(x => x.OperationKey == operation.OperationKey &&
                        x.RecoveryEligible && x.LeaseUntilUtc > now && x.MutationStartedAtUtc == null &&
                        x.Status == XuiV3RenewalOperationStatuses.Pending)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.Status, XuiV3RenewalOperationStatuses.Processing)
                    .SetProperty(x => x.InboxSequence, TelegramUpdateExecutionScope.CurrentSequence)
                    .SetProperty(x => x.LeaseUntilUtc, leaseUntil)
                    .SetProperty(x => x.ClaimToken, claimToken)
                    .SetProperty(x => x.UpdatedAtUtc, now),
                cancellationToken);

        if (updated != 1)
            return false;
        operation.Status = XuiV3RenewalOperationStatuses.Processing;
        operation.LeaseUntilUtc = leaseUntil;
        operation.ClaimToken = claimToken;
        operation.UpdatedAtUtc = now;
        return true;
    }

    /// <summary>
    /// Persists the irreversible boundary immediately before the one allowed renewal mutation is sent.
    /// </summary>
    /// <param name="operation">Processing operation whose claim token is held by the current executor.</param>
    /// <param name="cancellationToken">Token that cancels the conditional users.db update.</param>
    /// <returns>
    /// <c>true</c> only for the executor that records the first mutation start and may call
    /// <c>POST /UpdateClient</c>; <c>false</c> means no mutation may be sent.
    /// </returns>
    /// <remarks>
    /// Only an eligible, unexpired lease can write the marker before I/O. A later crash is ambiguous even if the request
    /// may not have left the process; safety prefers a locked manual review over a possible duplicate mutation.
    /// </remarks>
    /// <example><code>if (await store.MarkMutationStartedAsync(operation, token)) await SendOnceAsync();</code></example>
    public async Task<bool> MarkMutationStartedAsync(
        XuiV3RenewalOperation operation,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        await using var context = _userDbContextFactory.CreateDbContext();
        var updated = await context.XuiV3RenewalOperations
            .Where(x => x.OperationKey == operation.OperationKey &&
                        x.RecoveryEligible && x.LeaseUntilUtc > now && x.ClaimToken != null &&
                        x.Status == XuiV3RenewalOperationStatuses.Processing &&
                        x.ClaimToken == operation.ClaimToken &&
                        x.MutationStartedAtUtc == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.MutationStartedAtUtc, now)
                    .SetProperty(x => x.NextReconcileAtUtc, now.AddSeconds(15))
                    .SetProperty(x => x.UpdatedAtUtc, now),
                cancellationToken);

        if (updated == 1)
        {
            operation.MutationStartedAtUtc = now;
            operation.NextReconcileAtUtc = now.AddSeconds(15);
        }

        return updated == 1;
    }

    /// <summary>
    /// Atomically transitions a claimed operation to applied.
    /// </summary>
    /// <param name="operation">Operation whose claim token this executor holds.</param>
    /// <param name="cancellationToken">Token that cancels the conditional update.</param>
    /// <returns>
    /// True if the original executor recorded acceptance of its single dispatch. Settlement has a separate claim;
    /// losing this transition never permits another POST.
    /// </returns>
    /// <remarks>
    /// Requires a committed start marker and no competing recovery executor. Reserve a fresh foreground window
    /// for verified counter repair before a restarted worker can take over financial settlement.
    /// </remarks>
    /// <example><code>if (!await store.MarkAppliedAsync(operation, token)) return;</code></example>
    public async Task<bool> MarkAppliedAsync(
        XuiV3RenewalOperation operation,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        await using var context = _userDbContextFactory.CreateDbContext();
        var updated = await context.XuiV3RenewalOperations
            .Where(x => x.OperationKey == operation.OperationKey &&
                        x.ClaimToken != null && x.ClaimToken == operation.ClaimToken &&
                        x.RecoveryEligible && x.RecoveryClaimToken == null && x.MutationStartedAtUtc != null &&
                        x.Status == XuiV3RenewalOperationStatuses.Processing)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.Status, XuiV3RenewalOperationStatuses.Applied)
                .SetProperty(x => x.NextReconcileAtUtc, now.Add(SettlementClaimLease))
                    .SetProperty(x => x.UpdatedAtUtc, now),
                cancellationToken);

        if (updated == 1)
        {
            operation.Status = XuiV3RenewalOperationStatuses.Applied;
            operation.NextReconcileAtUtc = now.Add(SettlementClaimLease);
            operation.UpdatedAtUtc = now;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Atomically transitions an ambiguous or stale-processing operation to applied after GET confirmed the target.
    /// </summary>
    /// <param name="operation">Ambiguous or stale-processing operation whose panel read-back matched the target.</param>
    /// <param name="comparison">Applied comparison whose sanitized field summary is persisted with the transition.</param>
    /// <param name="cancellationToken">Token that cancels the conditional update.</param>
    /// <returns>
    /// True for the winning eligible comparison; false on claim loss or a concurrent state change.
    /// Settlement still needs independent authorization.
    /// </returns>
    /// <remarks>
    /// The conditional update accepts ambiguous rows and stale processing rows claimed by background recovery. Callers
    /// must have just performed a read-only read-back proving the absolute target; this method never sends a mutation.
    /// </remarks>
    /// <exception cref="ArgumentException">The observation did not prove the absolute target.</exception>
    /// <example><code>await store.ResolveAmbiguousToAppliedAsync(claimed, proof, token);</code></example>
    public async Task<bool> ResolveAmbiguousToAppliedAsync(
        XuiV3RenewalOperation operation,
        RenewalComparisonResult comparison,
        CancellationToken cancellationToken = default)
    {
        if (comparison?.Outcome != RecoveryOutcome.Applied)
            throw new ArgumentException("An Applied comparison is required.", nameof(comparison));

        var now = DateTime.UtcNow;
        await using var context = _userDbContextFactory.CreateDbContext();
        var updated = await context.XuiV3RenewalOperations
            .Where(x => x.OperationKey == operation.OperationKey &&
                        x.RecoveryEligible && x.MutationStartedAtUtc != null &&
                        x.RecoveryClaimToken == operation.RecoveryClaimToken &&
                        (x.RecoveryLeaseUntilUtc == null || x.RecoveryLeaseUntilUtc > now) &&
                        (x.Status == XuiV3RenewalOperationStatuses.Ambiguous ||
                         x.Status == XuiV3RenewalOperationStatuses.Processing))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.Status, XuiV3RenewalOperationStatuses.Applied)
                    .SetProperty(x => x.LastComparisonOutcome, comparison.Outcome.ToString())
                    .SetProperty(x => x.LastMismatchSummary, comparison.Summary)
                    .SetProperty(x => x.LastReconcileAtUtc, now)
                    .SetProperty(x => x.UpdatedAtUtc, now),
                cancellationToken);

        if (updated == 1)
        {
            operation.Status = XuiV3RenewalOperationStatuses.Applied;
            operation.UpdatedAtUtc = now;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Marks an operation failed after definitive non-acceptance, including global closure before mutation starts.
    /// </summary>
    /// <param name="operation">Claim-token-bound operation whose mutation was definitively rejected or never started.</param>
    /// <param name="error">Sanitized error text without panel secrets.</param>
    /// <param name="cancellationToken">Token that cancels the update.</param>
    /// <returns>A task that completes after the failed status is persisted.</returns>
    /// <remarks>
    /// Failed operations are terminal: no settlement occurred and the mutation is never replayed. The user must
    /// start a fresh renewal flow for a new attempt.
    /// A caller may also release its fresh claim when global renewal admission closes before MutationStartedAtUtc.
    /// The conditional write cannot release an applied, ambiguous or recovered mutation, even with an old claim token.
    /// </remarks>
    /// <exception cref="OperationCanceledException">The database update is cancelled.</exception>
    /// <example><code>await store.MarkFailedAsync(operation, "Closed before mutation.", token);</code></example>
    public async Task MarkFailedAsync(
        XuiV3RenewalOperation operation,
        string error,
        CancellationToken cancellationToken = default)
    {
        await using var context = _userDbContextFactory.CreateDbContext();
        await context.XuiV3RenewalOperations
            .Where(x => x.OperationKey == operation.OperationKey &&
                        x.RecoveryEligible && x.ClaimToken != null && x.RecoveryClaimToken == null &&
                        x.Status == XuiV3RenewalOperationStatuses.Processing && x.ClaimToken == operation.ClaimToken)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.Status, XuiV3RenewalOperationStatuses.Failed)
                    .SetProperty(x => x.AccountLockKey, (string)null)
                    .SetProperty(x => x.RecoveryLeaseUntilUtc, (DateTime?)null)
                    .SetProperty(x => x.RecoveryClaimToken, (string)null)
                    .SetProperty(x => x.LastError, Truncate(error))
                    .SetProperty(x => x.UpdatedAtUtc, DateTime.UtcNow),
                cancellationToken);
    }

    /// <summary>
    /// Marks an operation ambiguous because the panel outcome could not be determined.
    /// </summary>
    /// <param name="operation">Operation whose mutation outcome is unknown.</param>
    /// <param name="error">Sanitized error text without panel secrets.</param>
    /// <param name="cancellationToken">Cancellation of users.db persistence; the start marker remains recoverable.</param>
    /// <param name="comparison">Optional sanitized result of the first GET; partial or drifted proof requires review.</param>
    /// <returns>Completion of the conditional transition; lost or historical claims cannot overwrite new evidence.</returns>
    /// <remarks>Never replay. A partial effect must not subsequently age into a false unchanged release.</remarks>
    /// <example><code>await store.MarkAmbiguousAsync(operation, "response missing", token, comparison);</code></example>
    public async Task MarkAmbiguousAsync(
        XuiV3RenewalOperation operation,
        string error,
        CancellationToken cancellationToken = default,
        RenewalComparisonResult comparison = null)
    {
        var now = DateTime.UtcNow;
        var review = comparison?.Outcome is RecoveryOutcome.PartiallyApplied or RecoveryOutcome.Drifted;
        await using var context = _userDbContextFactory.CreateDbContext();
        var updated = await context.XuiV3RenewalOperations
            .Where(x => x.OperationKey == operation.OperationKey &&
                        x.RecoveryEligible && x.ClaimToken != null && x.RecoveryClaimToken == null &&
                        x.MutationStartedAtUtc != null && x.Status == XuiV3RenewalOperationStatuses.Processing &&
                        x.ClaimToken == operation.ClaimToken)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.Status, review ? XuiV3RenewalOperationStatuses.ManualReview : XuiV3RenewalOperationStatuses.Ambiguous)
                    .SetProperty(x => x.ManualReviewAtUtc, review ? now : (DateTime?)null)
                    .SetProperty(x => x.NextReconcileAtUtc, review ? (DateTime?)null : now.AddSeconds(15))
                    .SetProperty(x => x.RecoveryLeaseUntilUtc, (DateTime?)null)
                    .SetProperty(x => x.RecoveryClaimToken, (string)null)
                    .SetProperty(x => x.LastComparisonOutcome, comparison == null ? null : comparison.Outcome.ToString())
                    .SetProperty(x => x.LastMismatchSummary, comparison == null ? null : comparison.Summary)
                    .SetProperty(x => x.LastError, Truncate(error))
                    .SetProperty(x => x.UpdatedAtUtc, now),
                cancellationToken);
        if (updated == 1)
            operation.Status = review ? XuiV3RenewalOperationStatuses.ManualReview : XuiV3RenewalOperationStatuses.Ambiguous;
    }

    /// <summary>
    /// Reads an ambiguous renewal target using GET only and returns a detailed, identity-safe comparison.
    /// </summary>
    /// <param name="operation">Recovery-eligible operation holding pre-mutation and absolute target evidence.</param>
    /// <param name="serverInfo">Configured XUI v3 panel descriptor used only for authenticated read requests.</param>
    /// <param name="configuration">Runtime timeout and read-only retry configuration.</param>
    /// <param name="cancellationToken">Token that cancels panel reads.</param>
    /// <returns>
    /// A sanitized comparison and the exact fresh client when available. The client is null for unavailable or
    /// ambiguous identity results. Callers must persist the comparison before deciding settlement or backoff.
    /// </returns>
    /// <remarks>
    /// The direct email endpoint is accepted only when its returned identity matches the operation. A mismatched or
    /// absent direct result falls back to the complete client list and requires exactly one UUID match (email fallback
    /// only for operations without UUID). A single same-email/different-UUID row is classified Drifted as a rebuilt
    /// account. This protects against panels that return an unrelated client with HTTP 200. No path sends, reconstructs,
    /// or replays a mutation.
    /// </remarks>
    /// <example><code>var (comparison, client) = await store.RecoverByReadBackAsync(op, panel, config, token);</code></example>
    public async Task<(RenewalComparisonResult Comparison, XuiV3Client Client)> RecoverByReadBackAsync(
        XuiV3RenewalOperation operation,
        ServerInfo serverInfo,
        IConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await ApiServicev3.GetClientAsync(serverInfo, configuration, operation.TargetEmail,
                cancellationToken, suppressIdentifierBearingRetryLogs: true);
            var directReturnedClient = response.Success && response.Obj != null;
            var directIdentityMatched = directReturnedClient && ResponseIdentityMatches(response.Obj, operation);
            var client = directIdentityMatched
                ? response.Obj
                : null;
            var readSource = directIdentityMatched
                ? "direct"
                : directReturnedClient
                    ? "list-after-direct-identity-mismatch"
                    : "list-after-direct-miss";
            if (client == null)
            {
                // A successful direct GET can still contain an unrelated client on affected panel builds. Never feed
                // that object into target comparison; resolve the stored UUID from the complete read-only list.
                var listResponse = await ApiServicev3.GetClientsAsync(serverInfo, configuration, cancellationToken);
                if (!listResponse.Success)
                    return (Unavailable("identity=unavailable;read=list-failed"), null);

                var normalizedUuid = NormalizeUuid(operation.TargetUuid);
                var normalizedEmail = NormalizeEmail(operation.TargetEmail);
                var candidates = listResponse.Obj ?? new List<XuiV3Client>();
                var matches = candidates
                    .Where(x => !string.IsNullOrEmpty(normalizedUuid)
                        ? string.Equals(NormalizeUuid(x.Uuid), normalizedUuid, StringComparison.Ordinal)
                        : string.Equals(NormalizeEmail(x.Email), normalizedEmail, StringComparison.Ordinal))
                    .Take(2)
                    .ToList();
                if (matches.Count == 0 && !string.IsNullOrEmpty(normalizedUuid))
                {
                    var recreatedEmailMatches = candidates
                        .Where(x => string.Equals(NormalizeEmail(x.Email), normalizedEmail, StringComparison.Ordinal))
                        .Take(2)
                        .ToList();
                    if (recreatedEmailMatches.Count == 1)
                    {
                        var drifted = CompareRenewalState(recreatedEmailMatches[0], operation);
                        return (Result(drifted.Outcome, "read=list-recreated-email-match;" + drifted.Summary), recreatedEmailMatches[0]);
                    }
                }

                if (matches.Count != 1)
                    return (Unavailable(matches.Count == 0
                        ? "identity=unavailable;read=list-no-match"
                        : "identity=ambiguous;read=list-multiple-matches"), null);

                client = matches[0];
            }

            var compared = CompareRenewalState(client, operation);
            var comparison = Result(compared.Outcome, "read=" + readSource + ";" + compared.Summary);
            _logger.LogInformation(
                "XUI v3 renewal read-back compared controlled fields. renewalOperationId={RenewalOperationId}, outcome={Outcome}, mismatchSummary={MismatchSummary}",
                operation.OperationId,
                comparison.Outcome,
                comparison.Summary);
            return (comparison, client);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "Renewal read-back unavailable. operationId={OperationId}, errorType={ErrorType}",
                operation.OperationId, ex.GetType().Name);
            return (Unavailable("identity=unavailable;read=transport-failure"), null);
        }
    }

    /// <summary>
    /// Compares a fresh exact-identity client with the durable renewal pre-state and target field by field.
    /// </summary>
    /// <param name="client">Fresh exact-identity client read from the panel; null produces Unavailable.</param>
    /// <param name="operation">Recovery-eligible operation containing the immutable target and optional pre-snapshot.</param>
    /// <returns>
    /// Detailed state plus a sanitized per-field summary. No returned text contains email, UUID, metadata, quota,
    /// expiry timestamp, URL, token, or response body.
    /// </returns>
    /// <remarks>
    /// UUID (email only for UUID-less legacy rows), quota, expiry, enabled state, and renewal metadata are authoritative.
    /// Telegram owner is mandatory only when the target intentionally changes it. LimitIp, password, SubId, protocol
    /// extras, traffic-row enable, and inbound membership are preserved rather than changed by renewal and therefore
    /// cannot reject an otherwise complete target. JSON metadata is compared semantically so object property order and
    /// whitespace do not create false mismatches. Reject ambiguous keys, coerced scalars or a conflicting baseline.
    /// </remarks>
    /// <example><code>var result = CompareRenewalState(freshClient, operation);</code></example>
    public static RenewalComparisonResult CompareRenewalState(
        XuiV3Client client,
        XuiV3RenewalOperation operation)
    {
        if (client == null || operation == null || !operation.RecoveryEligible)
            return Unavailable("identity=unavailable;evidence=missing");

        if (!ResponseIdentityMatches(client, operation))
            return Result(RecoveryOutcome.Drifted, "identity=drifted;quota=unchecked;expiry=unchecked;enable=unchecked;metadata=unchecked;owner=unchecked");

        try
        {
            if (string.IsNullOrWhiteSpace(operation.MutationPayloadJson))
                return Unavailable("identity=target;evidence=target-missing");

            // Missing JSON members cannot be allowed to deserialize to plausible zero, true or null values.
            var settings = new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error };
            var target = JObject.Parse(operation.MutationPayloadJson, settings);
            if (!HasFields(target, "totalGB", "expiryTime", "enable", "tgId", "comment"))
                return Unavailable("identity=target;evidence=target-incomplete");
            var payload = target.ToObject<XuiV3ClientPayload>();
            if (payload == null || payload.TotalGB != operation.TargetTotalBytes ||
                payload.ExpiryTime != operation.TargetExpiryTime ||
                !Matches(operation, payload.Uuid, payload.Email) ||
                NormalizeEmail(payload.Email) != NormalizeEmail(operation.TargetEmail))
                return Unavailable("identity=target;evidence=target-inconsistent");

            RenewalClientSnapshot before = null;
            if (!string.IsNullOrWhiteSpace(operation.PreMutationSnapshotJson))
            {
                var pre = JObject.Parse(operation.PreMutationSnapshotJson, settings);
                if (!HasFields(pre, "TotalBytes", "ExpiryTime", "Enable", "TgId", "Comment"))
                    return Unavailable("identity=target;evidence=pre-incomplete");
                before = pre.ToObject<RenewalClientSnapshot>();
                if (before == null || before.TotalBytes != operation.ExpectedTotalBytesBefore ||
                    before.ExpiryTime != operation.ExpectedExpiryTimeBefore)
                    return Unavailable("identity=target;evidence=pre-inconsistent");
            }

            return Compare(Observe(client), new RenewalClientSnapshot
            {
                TotalBytes = payload.TotalGB, ExpiryTime = payload.ExpiryTime,
                Enable = payload.Enable, TgId = payload.TgId, Comment = payload.Comment
            }, before);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or OverflowException or InvalidCastException)
        {
            return Unavailable("identity=target;evidence=malformed");
        }
    }

    /// <summary>Refuses incomplete, ambiguous or coercible evidence before binding a financial decision.</summary>
    /// <param name="value">Durable target or prior observation JSON object, never logged.</param>
    /// <param name="fields">Required panel or snapshot names. Only an explicitly null comment is optional.</param>
    /// <returns>True only for unambiguous integers, booleans and optional comment text in the two stored schemas.</returns>
    /// <remarks>Historical evidence without fields cannot authorize a financial action or automatic release.</remarks>
    /// <example><code>if (!HasFields(prior, "TotalBytes", "ExpiryTime", "Enable")) return Unavailable("incomplete");</code></example>
    private static bool HasFields(JObject value, params string[] fields)
    {
        // Binding is case-insensitive. A second spelling cannot be allowed to override a checked value.
        if (value.Properties().Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != value.Count)
            return false;

        foreach (var name in fields)
        {
            if (!value.TryGetValue(name, StringComparison.OrdinalIgnoreCase, out var field))
                return false;
            var valid = name switch
            {
                "comment" or "Comment" => field.Type is JTokenType.Null or JTokenType.String,
                "enable" or "Enable" => field.Type == JTokenType.Boolean,
                _ => field.Type == JTokenType.Integer
            };
            if (!valid)
                return false;
        }
        return true;
    }

    /// <summary>Converts the panel DTO into the comparison shape used at admission and read-back.</summary>
    /// <param name="client">Identity-checked observation with quota in bytes and signed expiry milliseconds.</param>
    /// <returns>An in-memory snapshot containing private panel metadata. Do not log it.</returns>
    /// <remarks>Uses the same traffic and extension fallbacks as the initial absolute target calculation.</remarks>
    private static RenewalClientSnapshot Observe(XuiV3Client client) => new()
    {
        TotalBytes = XuiV3RenewalPolicy.GetTotalBytes(client),
        ExpiryTime = XuiV3RenewalPolicy.GetExpiryTime(client),
        Enable = client.Enable,
        TgId = client.TgId,
        Comment = client.Comment
    };

    /// <summary>Checks exact response identity before a direct GET result is trusted.</summary>
    /// <param name="client">Direct endpoint response, which may be null or unrelated on affected panels.</param>
    /// <param name="operation">Operation supplying UUID-first identity and email fallback.</param>
    /// <returns><c>true</c> only when the response identifies the operation target.</returns>
    /// <remarks>Malformed stored identity is not a reason to downgrade UUID proof to email.</remarks>
    private static bool ResponseIdentityMatches(XuiV3Client client, XuiV3RenewalOperation operation) =>
        client != null && operation != null && Matches(operation, client.Uuid, client.Email);

    /// <summary>
    /// Claims due mutation reconciliation and applied-but-unsettled rows for the durable background worker.
    /// </summary>
    /// <param name="maximumCount">Maximum rows to claim in one scan; must be between 1 and 100.</param>
    /// <param name="cancellationToken">Application shutdown token that cancels users.db work.</param>
    /// <returns>A detached list of rows whose independent recovery leases were acquired by this call.</returns>
    /// <remarks>
    /// Ambiguous and stale processing rows are eligible only after their backoff time. Applied-but-unsettled rows are
    /// also returned so settlement can finish after a restart. Claiming never sends a panel mutation.
    /// Idle scans read eligibility first and never issue a zero-row expiry UPDATE. The write repeats the same
    /// no-mutation predicate for pending and processing leases. A stale executor can no longer record a start.
    /// </remarks>
    /// <example><code>var due = await store.ClaimDueReconciliationAsync(10, stoppingToken);</code></example>
    public async Task<IReadOnlyList<XuiV3RenewalOperation>> ClaimDueReconciliationAsync(
        int maximumCount,
        CancellationToken cancellationToken = default)
    {
        maximumCount = Math.Clamp(maximumCount, 1, 100);
        var now = DateTime.UtcNow;
        await using var context = _userDbContextFactory.CreateDbContext();

        // The one-shot start marker, not the UI processing label, is the irreversible boundary. Both the
        // expiry and start writes recheck the same row so no late sender can race this safe release.
        var expiredPending = context.XuiV3RenewalOperations
            .Where(x => x.RecoveryEligible &&
                        (x.Status == XuiV3RenewalOperationStatuses.Pending || x.Status == XuiV3RenewalOperationStatuses.Processing) &&
                        x.MutationStartedAtUtc == null &&
                        x.LeaseUntilUtc < now);
        if (await expiredPending.AnyAsync(cancellationToken))
            await expiredPending.ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.Status, XuiV3RenewalOperationStatuses.Failed)
                    .SetProperty(x => x.AccountLockKey, (string)null)
                    .SetProperty(x => x.ClaimToken, (string)null)
                    .SetProperty(x => x.LastError, "Renewal lease expired before the panel mutation started.")
                    .SetProperty(x => x.UpdatedAtUtc, now),
                cancellationToken);

        var candidateIds = await context.XuiV3RenewalOperations
            .AsNoTracking()
            .Where(x => x.RecoveryLeaseUntilUtc == null || x.RecoveryLeaseUntilUtc < now)
            .Where(x =>
                x.RecoveryEligible &&
                x.SettlementStatus != XuiV3RenewalSettlementStatuses.Settled &&
                x.SettlementStatus != XuiV3RenewalSettlementStatuses.ManualReview &&
                (x.NextReconcileAtUtc == null || x.NextReconcileAtUtc <= now) &&
                (x.Status == XuiV3RenewalOperationStatuses.Ambiguous ||
                 (x.Status == XuiV3RenewalOperationStatuses.Processing && x.MutationStartedAtUtc != null && x.LeaseUntilUtc < now) ||
                 x.Status == XuiV3RenewalOperationStatuses.Applied))
            .OrderBy(x => x.NextReconcileAtUtc ?? x.CreatedAtUtc)
            .Select(x => x.Id)
            .Take(maximumCount * 2)
            .ToListAsync(cancellationToken);

        var claimed = new List<XuiV3RenewalOperation>(maximumCount);
        foreach (var id in candidateIds)
        {
            if (claimed.Count >= maximumCount)
                break;

            var claimToken = Guid.NewGuid().ToString("N");
            var updated = await context.XuiV3RenewalOperations
            .Where(x => x.Id == id &&
                            x.RecoveryEligible &&
                            x.SettlementStatus != XuiV3RenewalSettlementStatuses.Settled &&
                            x.SettlementStatus != XuiV3RenewalSettlementStatuses.ManualReview &&
                            (x.NextReconcileAtUtc == null || x.NextReconcileAtUtc <= now) &&
                            (x.RecoveryLeaseUntilUtc == null || x.RecoveryLeaseUntilUtc < now) &&
                            (x.Status == XuiV3RenewalOperationStatuses.Ambiguous ||
                             (x.Status == XuiV3RenewalOperationStatuses.Processing && x.MutationStartedAtUtc != null && x.LeaseUntilUtc < now) ||
                             x.Status == XuiV3RenewalOperationStatuses.Applied))
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.RecoveryClaimToken, claimToken)
                        .SetProperty(x => x.RecoveryLeaseUntilUtc, now.Add(RecoveryLease))
                        .SetProperty(x => x.UpdatedAtUtc, now),
                    cancellationToken);
            if (updated != 1)
                continue;

            var row = await context.XuiV3RenewalOperations
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == id && x.RecoveryClaimToken == claimToken, cancellationToken);
            if (row != null)
                claimed.Add(row);
        }

        return claimed;
    }

    /// <summary>
    /// Persists one detailed GET-only comparison and chooses safe retry, failure, or manual-review handling.
    /// </summary>
    /// <param name="operation">Claimed ambiguous/processing operation.</param>
    /// <param name="comparison">Detailed comparison containing only a sanitized per-field summary.</param>
    /// <param name="cancellationToken">Token that cancels the conditional users.db update.</param>
    /// <returns>
    /// The durable disposition. DefinitivelyFailed means repeated GETs over the grace window proved the mutation was
    /// never applied and the account lock was released without touching settlement.
    /// </returns>
    /// <remarks>
    /// PartiallyApplied and Drifted results immediately require manual review and retain the lock. Unavailable results
    /// use bounded backoff. DefinitelyPreMutation releases the lock only after at least
    /// <see cref="MinimumPreMutationObservations"/> successful observations span <see cref="PreMutationCommitGrace"/>.
    /// The method never invokes or authorizes another panel mutation and never changes settlement status.
    /// </remarks>
    /// <example><code>await store.PersistReconciliationResultAsync(operation, comparison, token);</code></example>
    public async Task<ReconciliationDisposition> PersistReconciliationResultAsync(
        XuiV3RenewalOperation operation,
        RenewalComparisonResult comparison,
        CancellationToken cancellationToken = default)
    {
        if (comparison == null || comparison.Outcome == RecoveryOutcome.Applied)
            throw new ArgumentException("A non-applied comparison is required.", nameof(comparison));

        var now = DateTime.UtcNow;
        if (!operation.RecoveryEligible || string.IsNullOrEmpty(operation.RecoveryClaimToken))
            return ReconciliationDisposition.NoChange;
        var (attempt, preCount, firstPreObservedAt, action, nextAttempt) =
            RenewalRecoveryPolicy.Decide(operation, comparison.Outcome, now);
        var graceElapsed = action == ReconciliationDisposition.DefinitivelyFailed;
        var manualReview = action == ReconciliationDisposition.ManualReview;
        await using var context = _userDbContextFactory.CreateDbContext();
        var updated = await context.XuiV3RenewalOperations
            .Where(x => x.OperationKey == operation.OperationKey &&
                        x.RecoveryEligible && x.RecoveryLeaseUntilUtc > now &&
                        (x.Status == XuiV3RenewalOperationStatuses.Ambiguous ||
                         x.Status == XuiV3RenewalOperationStatuses.Processing) &&
                        x.RecoveryClaimToken == operation.RecoveryClaimToken)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.Status, graceElapsed
                        ? XuiV3RenewalOperationStatuses.Failed
                        : manualReview
                            ? XuiV3RenewalOperationStatuses.ManualReview
                            : XuiV3RenewalOperationStatuses.Ambiguous)
                    .SetProperty(x => x.AccountLockKey, graceElapsed ? null : operation.AccountLockKey)
                    .SetProperty(x => x.ReconcileAttemptCount, attempt)
                    .SetProperty(x => x.LastReconcileAtUtc, now)
                    .SetProperty(x => x.NextReconcileAtUtc, nextAttempt)
                    .SetProperty(x => x.ManualReviewAtUtc, manualReview ? now : (DateTime?)null)
                    .SetProperty(x => x.PreMutationObservationCount, preCount)
                    .SetProperty(x => x.FirstPreMutationObservedAtUtc, firstPreObservedAt)
                    .SetProperty(x => x.LastComparisonOutcome, comparison.Outcome.ToString())
                    .SetProperty(x => x.LastMismatchSummary, comparison.Summary)
                    .SetProperty(x => x.RecoveryLeaseUntilUtc, (DateTime?)null)
                    .SetProperty(x => x.RecoveryClaimToken, (string)null)
                    .SetProperty(x => x.LastError, graceElapsed
                        ? "Repeated GET-only observations proved the renewal mutation was not applied."
                        : manualReview
                            ? "Renewal reconciliation requires manual review; see sanitized mismatch summary."
                            : "Renewal reconciliation remains pending; see sanitized mismatch summary.")
                    .SetProperty(x => x.UpdatedAtUtc, now),
                cancellationToken);
        if (updated != 1)
            return ReconciliationDisposition.NoChange;
        return action;
    }

    /// <summary>
    /// Releases a background recovery lease after settlement completed or another executor made the row terminal.
    /// </summary>
    /// <param name="operation">Operation carrying the current recovery claim token.</param>
    /// <param name="cancellationToken">Token that cancels the conditional users.db update.</param>
    /// <returns>A task that completes after the lease is cleared when still owned by this executor.</returns>
    /// <remarks>The account lock and mutation/settlement statuses are deliberately unchanged.</remarks>
    /// <example><code>await store.ReleaseRecoveryClaimAsync(operation, stoppingToken)</code></example>
    public async Task ReleaseRecoveryClaimAsync(
        XuiV3RenewalOperation operation,
        CancellationToken cancellationToken = default)
    {
        await using var context = _userDbContextFactory.CreateDbContext();
        await context.XuiV3RenewalOperations
            .Where(x => x.OperationKey == operation.OperationKey &&
                        x.RecoveryClaimToken != null && x.RecoveryClaimToken == operation.RecoveryClaimToken)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.RecoveryLeaseUntilUtc, (DateTime?)null)
                    .SetProperty(x => x.RecoveryClaimToken, (string)null)
                    .SetProperty(x => x.UpdatedAtUtc, DateTime.UtcNow),
                cancellationToken);
    }

    /// <summary>
    /// Releases an applied operation's recovery lease and delays another settlement attempt.
    /// </summary>
    /// <param name="operation">Applied operation carrying the current recovery claim token.</param>
    /// <param name="reason">Sanitized reason why settlement could not complete.</param>
    /// <param name="cancellationToken">Token that cancels the conditional users.db update.</param>
    /// <returns>A task that completes after a one-minute retry is scheduled.</returns>
    /// <remarks>
    /// This method does not change mutation status, release the account lock, or perform any financial operation.
    /// The separate settlement guard decides whether a stale financial claim requires manual review.
    /// </remarks>
    /// <example><code>await store.ScheduleAppliedSettlementRetryAsync(operation, "payer unavailable", token)</code></example>
    public async Task ScheduleAppliedSettlementRetryAsync(
        XuiV3RenewalOperation operation,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        await using var context = _userDbContextFactory.CreateDbContext();
        await context.XuiV3RenewalOperations
            .Where(x => x.OperationKey == operation.OperationKey &&
                        x.RecoveryEligible && x.RecoveryClaimToken != null &&
                        x.SettlementStatus != XuiV3RenewalSettlementStatuses.Settled &&
                        x.SettlementStatus != XuiV3RenewalSettlementStatuses.ManualReview &&
                        x.Status == XuiV3RenewalOperationStatuses.Applied &&
                        x.RecoveryClaimToken == operation.RecoveryClaimToken)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.NextReconcileAtUtc, now.AddMinutes(1))
                    .SetProperty(x => x.RecoveryLeaseUntilUtc, (DateTime?)null)
                    .SetProperty(x => x.RecoveryClaimToken, (string)null)
                    .SetProperty(x => x.LastError, Truncate(reason))
                    .SetProperty(x => x.UpdatedAtUtc, now),
                cancellationToken);
    }

    // ------------------------------------------------------------------
    // Settlement guards
    // ------------------------------------------------------------------

    /// <summary>
    /// Atomically claims the settlement for an operation.
    /// </summary>
    /// <param name="operation">Operation whose settlement status is still pending.</param>
    /// <param name="cancellationToken">Token that cancels the conditional update.</param>
    /// <returns>
    /// <c>true</c> when this executor holds the settlement claim and may debit the wallet; <c>false</c> when another
    /// executor is settling or settlement already finished.
    /// </returns>
    /// <remarks>
    /// Only eligible operations or explicitly audited decisions can be claimed. The committed marker, immutable
    /// receipt key and original payer protect the debit even across restarts. This claim itself never debits.
    /// </remarks>
    /// <example><code>if (!await store.TryClaimSettlementAsync(operation, token)) return;</code></example>
    public async Task<bool> TryClaimSettlementAsync(
        XuiV3RenewalOperation operation,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        await using var context = _userDbContextFactory.CreateDbContext();
        var updated = await context.XuiV3RenewalOperations
            .Where(x => x.OperationKey == operation.OperationKey &&
                        x.Status == XuiV3RenewalOperationStatuses.Applied &&
                        (x.RecoveryEligible ||
                         (x.ManualReviewResolution == XuiV3RenewalManualReviewResolutions.ConfirmedApplied &&
                          x.ManualReviewResolvedByTelegramUserId > 0 && x.ManualReviewResolvedAtUtc != null)) &&
                        x.SettlementStatus == XuiV3RenewalSettlementStatuses.Pending)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.SettlementStatus, XuiV3RenewalSettlementStatuses.Settling)
                    .SetProperty(x => x.SettlementStartedAtUtc, now)
                    .SetProperty(x => x.UpdatedAtUtc, now),
                cancellationToken);
        return updated == 1;
    }

    /// <summary>
    /// Resolves the settlement state when the settlement claim could not be acquired.
    /// </summary>
    /// <param name="operation">Operation whose settlement is being reconciled.</param>
    /// <param name="cancellationToken">Token that cancels the users.db read.</param>
    /// <returns>
    /// The current persisted settlement status. A status of <see cref="XuiV3RenewalSettlementStatuses.Settling"/>
    /// whose claim started more than <see cref="SettlementClaimLease"/> ago is treated as a crashed executor and is
    /// parked in <see cref="XuiV3RenewalSettlementStatuses.ManualReview"/> so it is never automatically resumed.
    /// </returns>
    /// <remarks>
    /// Call only after a read-only receipt lookup found no proof. Missing evidence never permits a second debit;
    /// a stale executor is parked. A proven receipt uses the separate idempotent projection path instead.
    /// </remarks>
    /// <example><code>var state = await store.ResolveSettlementStateAsync(operation, token);</code></example>
    public async Task<string> ResolveSettlementStateAsync(
        XuiV3RenewalOperation operation,
        CancellationToken cancellationToken = default)
    {
        await using var context = _userDbContextFactory.CreateDbContext();
        var persisted = await context.XuiV3RenewalOperations
            .AsNoTracking()
            .FirstAsync(x => x.OperationKey == operation.OperationKey, cancellationToken);

        if (persisted.SettlementStatus == XuiV3RenewalSettlementStatuses.Settling &&
            persisted.SettlementStartedAtUtc.HasValue &&
            persisted.SettlementStartedAtUtc.Value < DateTime.UtcNow.Subtract(SettlementClaimLease))
        {
            await context.XuiV3RenewalOperations
                .Where(x => x.OperationKey == operation.OperationKey &&
                            x.Status == XuiV3RenewalOperationStatuses.Applied &&
                            x.SettlementStartedAtUtc == persisted.SettlementStartedAtUtc &&
                            x.SettlementStatus == XuiV3RenewalSettlementStatuses.Settling)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.SettlementStatus, XuiV3RenewalSettlementStatuses.ManualReview)
                        .SetProperty(x => x.LastError, "Settlement executor crashed mid-settlement; manual review required.")
                        .SetProperty(x => x.UpdatedAtUtc, DateTime.UtcNow),
                    cancellationToken);
            return XuiV3RenewalSettlementStatuses.ManualReview;
        }

        return persisted.SettlementStatus;
    }

    /// <summary>
    /// Marks the settlement of an operation as completed.
    /// </summary>
    /// <param name="operation">Operation whose wallet debit and ledger write finished.</param>
    /// <param name="cancellationToken">Token that cancels the update.</param>
    /// <returns>Completion after committing the first terminal marker or observing the identical previous result.</returns>
    /// <remarks>Only a proven eligible application or audited administrator decision releases the global lock.
    /// This writes no ledger or wallet. A repeated callback cannot move the original settlement timestamp.</remarks>
    /// <exception cref="InvalidOperationException">A historical, unresolved or held operation lacks authority.</exception>
    /// <example><code>await store.MarkSettledAsync(appliedOperation, token);</code></example>
    public virtual async Task MarkSettledAsync(
        XuiV3RenewalOperation operation,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        await using var context = _userDbContextFactory.CreateDbContext();
        var updated = await context.XuiV3RenewalOperations
            .Where(x => x.OperationKey == operation.OperationKey &&
                        x.Status == XuiV3RenewalOperationStatuses.Applied &&
                        (x.RecoveryEligible ||
                         (x.ManualReviewResolution == XuiV3RenewalManualReviewResolutions.ConfirmedApplied &&
                          x.ManualReviewResolvedByTelegramUserId > 0 && x.ManualReviewResolvedAtUtc != null)) &&
                        (x.SettlementStatus == XuiV3RenewalSettlementStatuses.Pending ||
                         x.SettlementStatus == XuiV3RenewalSettlementStatuses.Settling))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.SettlementStatus, XuiV3RenewalSettlementStatuses.Settled)
                    .SetProperty(x => x.SettledAtUtc, now)
                    .SetProperty(x => x.AccountLockKey, (string)null)
                    .SetProperty(x => x.RecoveryLeaseUntilUtc, (DateTime?)null)
                    .SetProperty(x => x.RecoveryClaimToken, (string)null)
                    .SetProperty(x => x.UpdatedAtUtc, now),
                cancellationToken);

        if (updated == 0)
        {
            var prior = await context.XuiV3RenewalOperations.AsNoTracking()
                .SingleAsync(x => x.OperationKey == operation.OperationKey, cancellationToken);
            if (prior.Status != XuiV3RenewalOperationStatuses.Applied ||
                prior.SettlementStatus != XuiV3RenewalSettlementStatuses.Settled)
                throw new InvalidOperationException("Renewal settlement is not authorized.");
            operation.SettledAtUtc = prior.SettledAtUtc;
        }
        else
            operation.SettledAtUtc = now;
        operation.SettlementStatus = XuiV3RenewalSettlementStatuses.Settled;
        operation.AccountLockKey = null;
    }

    /// <summary>
    /// Claims the single owned success notification and audit after a durable settlement.
    /// </summary>
    /// <param name="operation">Operation whose renewal succeeded or was recovered.</param>
    /// <param name="cancellationToken">Token that cancels the update.</param>
    /// <returns>
    /// True only for the first notifier after settlement. False never authorizes another automatic delivery.
    /// </returns>
    /// <remarks>
    /// At most one sender, not guaranteed Telegram delivery. A crash after claim may lose the notice;
    /// neither a delivery error nor an absent message reopens the settled operation or wallet.
    /// </remarks>
    /// <example><code>if (await store.MarkSuccessLogSentAsync(row, token)) await NotifyAsync();</code></example>
    public async Task<bool> MarkSuccessLogSentAsync(
        XuiV3RenewalOperation operation,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        await using var context = _userDbContextFactory.CreateDbContext();
        var updated = await context.XuiV3RenewalOperations
            .Where(x => x.OperationKey == operation.OperationKey && x.SuccessLogSentAtUtc == null &&
                        x.SettlementStatus == XuiV3RenewalSettlementStatuses.Settled)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.SuccessLogSentAtUtc, now)
                    .SetProperty(x => x.UpdatedAtUtc, now),
                cancellationToken);
        return updated == 1;
    }

    /// <summary>
    /// Builds the stable wallet-ledger idempotency key for one renewal operation.
    /// </summary>
    /// <param name="operation">Operation whose ledger key is requested.</param>
    /// <returns>A stable key shorter than the wallet-ledger column limit.</returns>
    /// <remarks>Shares the historical receipt namespace with debit and proof recovery.</remarks>
    /// <example><code>var reference = BuildSettlementLedgerKey(row);</code></example>
    public static string BuildSettlementLedgerKey(XuiV3RenewalOperation operation) => ReceiptKey(operation, false);

    // ------------------------------------------------------------------
    // Manual-review lifecycle
    // ------------------------------------------------------------------

    /// <summary>
    /// Loads one operation by its internal users.db primary key for administrator review.
    /// </summary>
    /// <param name="operationId">
    /// Internal <see cref="XuiV3RenewalOperation.Id" /> value. This is a local database identifier, never a Telegram
    /// update id, order id, panel id, or account identity.
    /// </param>
    /// <param name="cancellationToken">Token that cancels the users.db read.</param>
    /// <returns>The detached operation row, or null when no operation has that key.</returns>
    /// <remarks>
    /// The returned row is untracked, so every later transition must go through a conditional store method and must
    /// never be written back as a tracked entity.
    /// </remarks>
    /// <example><code>var operation = await store.GetByIdAsync(42, stoppingToken);</code></example>
    public async Task<XuiV3RenewalOperation> GetByIdAsync(
        int operationId,
        CancellationToken cancellationToken = default)
    {
        await using var context = _userDbContextFactory.CreateDbContext();
        return await context.XuiV3RenewalOperations
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == operationId, cancellationToken);
    }

    /// <summary>
    /// Lists the operations that are still parked in manual review with an active account lock.
    /// </summary>
    /// <param name="maximumCount">Maximum rows to return; clamped to the range 1 through 50.</param>
    /// <param name="cancellationToken">Token that cancels the users.db read.</param>
    /// <returns>
    /// Detached rows ordered by escalation time then internal key. Recovery-ineligible historical rows are included as
    /// well, because they hold a real account lock even though no automatic reconciliation can resolve them.
    /// </returns>
    /// <remarks>
    /// The query reads only the metadata an operator needs and never loads the mutation payload, the pre-mutation
    /// snapshot, or the account identity columns.
    /// </remarks>
    /// <example><code>var pending = await store.ListPendingManualReviewsAsync(10, stoppingToken);</code></example>
    public async Task<IReadOnlyList<XuiV3RenewalOperation>> ListPendingManualReviewsAsync(
        int maximumCount,
        CancellationToken cancellationToken = default)
    {
        maximumCount = Math.Clamp(maximumCount, 1, 50);
        await using var context = _userDbContextFactory.CreateDbContext();
        return await context.XuiV3RenewalOperations
            .AsNoTracking()
            .Where(x => x.Status == XuiV3RenewalOperationStatuses.ManualReview &&
                        x.AccountLockKey != null)
            .OrderBy(x => x.ManualReviewAtUtc ?? x.CreatedAtUtc)
            .ThenBy(x => x.Id)
            .Take(maximumCount)
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Durably claims the single operator notification for one manual-review operation.
    /// </summary>
    /// <param name="operation">Detached manual-review operation that should produce one alert.</param>
    /// <param name="cancellationToken">Token that cancels the conditional users.db update.</param>
    /// <returns>
    /// <c>true</c> only for the executor that moved <see cref="XuiV3RenewalOperation.ManualReviewNotifiedAtUtc" /> from
    /// null to a timestamp and may therefore send the alert; <c>false</c> when it was already notified, is no longer in
    /// manual review, or another executor won the race.
    /// </returns>
    /// <remarks>
    /// The marker is the durable half of the notification: repeated reconciliation scans and repeated sweeps observe
    /// the same row and can never produce a second alert. Nothing financial is touched here.
    /// </remarks>
    /// <example><code>if (await store.TryClaimManualReviewNotificationAsync(op, token)) AlertOperator(op);</code></example>
    public async Task<bool> TryClaimManualReviewNotificationAsync(
        XuiV3RenewalOperation operation,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        await using var context = _userDbContextFactory.CreateDbContext();
        var updated = await context.XuiV3RenewalOperations
            .Where(x => x.Id == operation.Id &&
                        x.Status == XuiV3RenewalOperationStatuses.ManualReview &&
                        x.ManualReviewNotifiedAtUtc == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.ManualReviewNotifiedAtUtc, now)
                    .SetProperty(x => x.UpdatedAtUtc, now),
                cancellationToken);

        if (updated != 1)
            return false;

        operation.ManualReviewNotifiedAtUtc = now;
        operation.UpdatedAtUtc = now;
        return true;
    }

    /// <summary>
    /// Claims the notification marker for every manual-review operation that has not been announced yet.
    /// </summary>
    /// <param name="maximumCount">Maximum rows to claim in one sweep; clamped to the range 1 through 50.</param>
    /// <param name="cancellationToken">Token that cancels the users.db reads and conditional updates.</param>
    /// <returns>
    /// Detached rows whose notification marker this call set. An empty list means every pending manual review was
    /// already announced.
    /// </returns>
    /// <remarks>
    /// This sweep is the safety net for two cases the escalation-time notification cannot cover: a process that crashed
    /// between the escalation and its alert, and historical rows that were already in manual review before deployment.
    /// It deliberately does not filter on <see cref="XuiV3RenewalOperation.RecoveryEligible" />, because a
    /// recovery-ineligible row still holds a real account lock that only a human can release.
    /// </remarks>
    /// <example><code>foreach (var row in await store.ClaimUnnotifiedManualReviewsAsync(10, token)) AlertOperator(row);</code></example>
    public async Task<IReadOnlyList<XuiV3RenewalOperation>> ClaimUnnotifiedManualReviewsAsync(
        int maximumCount,
        CancellationToken cancellationToken = default)
    {
        maximumCount = Math.Clamp(maximumCount, 1, 50);
        var now = DateTime.UtcNow;
        await using var context = _userDbContextFactory.CreateDbContext();
        var candidateIds = await context.XuiV3RenewalOperations
            .AsNoTracking()
            .Where(x => x.Status == XuiV3RenewalOperationStatuses.ManualReview &&
                        x.ManualReviewNotifiedAtUtc == null)
            .OrderBy(x => x.ManualReviewAtUtc ?? x.CreatedAtUtc)
            .ThenBy(x => x.Id)
            .Select(x => x.Id)
            .Take(maximumCount)
            .ToListAsync(cancellationToken);

        var claimed = new List<XuiV3RenewalOperation>(candidateIds.Count);
        foreach (var id in candidateIds)
        {
            // Each row is claimed on its own so one row resolved by an administrator mid-sweep cannot fail the batch.
            var updated = await context.XuiV3RenewalOperations
                .Where(x => x.Id == id &&
                            x.Status == XuiV3RenewalOperationStatuses.ManualReview &&
                            x.ManualReviewNotifiedAtUtc == null)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.ManualReviewNotifiedAtUtc, now)
                        .SetProperty(x => x.UpdatedAtUtc, now),
                    cancellationToken);
            if (updated != 1)
                continue;

            claimed.Add(await context.XuiV3RenewalOperations
                .AsNoTracking()
                .FirstAsync(x => x.Id == id, cancellationToken));
        }

        return claimed;
    }

    /// <summary>
    /// Persists the sanitized evidence of one administrator-triggered read-only re-check.
    /// </summary>
    /// <param name="operation">Detached manual-review operation that was re-checked.</param>
    /// <param name="comparison">GET-only comparison produced by <see cref="RecoverByReadBackAsync" />.</param>
    /// <param name="cancellationToken">Token that cancels the conditional users.db update.</param>
    /// <returns><c>true</c> when the evidence was written; <c>false</c> when the row is no longer in manual review.</returns>
    /// <remarks>
    /// This records evidence only. It never changes the status, the settlement status, or the account lock, so a
    /// re-check can never resolve an operation on its own and can never move money.
    /// </remarks>
    /// <example><code>await store.RecordManualReviewReprobeAsync(op, comparison, token);</code></example>
    public async Task<bool> RecordManualReviewReprobeAsync(
        XuiV3RenewalOperation operation,
        RenewalComparisonResult comparison,
        CancellationToken cancellationToken = default)
    {
        if (comparison == null)
            throw new ArgumentNullException(nameof(comparison));

        var now = DateTime.UtcNow;
        await using var context = _userDbContextFactory.CreateDbContext();
        var updated = await context.XuiV3RenewalOperations
            .Where(x => x.Id == operation.Id &&
                        x.Status == XuiV3RenewalOperationStatuses.ManualReview &&
                        x.RecoveryClaimToken == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.LastComparisonOutcome, comparison.Outcome.ToString())
                    .SetProperty(x => x.LastMismatchSummary, comparison.Summary)
                    .SetProperty(x => x.LastReconcileAtUtc, now)
                    .SetProperty(x => x.UpdatedAtUtc, now),
                cancellationToken);
        return updated == 1;
    }

    /// <summary>
    /// Resolves a manual-review operation as applied after an administrator-verified panel comparison.
    /// </summary>
    /// <param name="operation">Detached manual-review operation being confirmed.</param>
    /// <param name="comparison">
    /// Fresh GET-only comparison that must already be <see cref="RecoveryOutcome.Applied" />. Its sanitized summary is
    /// stored as the audit evidence for the decision.
    /// </param>
    /// <param name="adminTelegramUserId">
    /// Numeric Telegram id of the configured super-admin who made the decision. Recorded for audit only; it never
    /// replaces the payer or the account owner.
    /// </param>
    /// <param name="cancellationToken">Token that cancels the conditional users.db update.</param>
    /// <returns>
    /// <c>true</c> when this call performed the manual_review to applied transition and is therefore the only caller
    /// allowed to continue into settlement; <c>false</c> when another administrator or the row state already decided it.
    /// </returns>
    /// <remarks>
    /// The conditional UPDATE accepts only a row that is still in manual review, so two concurrent confirmations can
    /// never both continue into settlement. The settlement status is deliberately left untouched: the existing
    /// exactly-once settlement claim in the caller decides whether the debit still has to happen, and a settlement that
    /// was already parked for financial review stays parked.
    /// </remarks>
    /// <exception cref="ArgumentException">Thrown when the comparison is not an applied comparison.</exception>
    public async Task<bool> ResolveManualReviewAsAppliedAsync(
        XuiV3RenewalOperation operation,
        RenewalComparisonResult comparison,
        long adminTelegramUserId,
        CancellationToken cancellationToken = default)
    {
        if (comparison?.Outcome != RecoveryOutcome.Applied)
            throw new ArgumentException("An Applied comparison is required.", nameof(comparison));

        var now = DateTime.UtcNow;
        await using var context = _userDbContextFactory.CreateDbContext();
        var updated = await context.XuiV3RenewalOperations
            .Where(x => x.Id == operation.Id &&
                        x.Status == XuiV3RenewalOperationStatuses.ManualReview &&
                        x.SettlementStatus != XuiV3RenewalSettlementStatuses.Settled)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.Status, XuiV3RenewalOperationStatuses.Applied)
                    .SetProperty(x => x.LastComparisonOutcome, comparison.Outcome.ToString())
                    .SetProperty(x => x.LastMismatchSummary, comparison.Summary)
                    .SetProperty(x => x.LastReconcileAtUtc, now)
                    .SetProperty(x => x.NextReconcileAtUtc, (DateTime?)null)
                    .SetProperty(x => x.ManualReviewResolvedAtUtc, now)
                    .SetProperty(x => x.ManualReviewResolvedByTelegramUserId, adminTelegramUserId)
                    .SetProperty(x => x.ManualReviewResolution, XuiV3RenewalManualReviewResolutions.ConfirmedApplied)
                    .SetProperty(x => x.UpdatedAtUtc, now),
                cancellationToken);

        if (updated != 1)
            return false;

        operation.Status = XuiV3RenewalOperationStatuses.Applied;
        operation.LastComparisonOutcome = comparison.Outcome.ToString();
        operation.ManualReviewResolvedAtUtc = now;
        operation.ManualReviewResolvedByTelegramUserId = adminTelegramUserId;
        operation.ManualReviewResolution = XuiV3RenewalManualReviewResolutions.ConfirmedApplied;
        operation.UpdatedAtUtc = now;
        return true;
    }

    /// <summary>
    /// Resolves a manual-review operation as definitively not applied and releases its account lock.
    /// </summary>
    /// <param name="operation">Detached manual-review operation being abandoned.</param>
    /// <param name="adminTelegramUserId">Numeric Telegram id of the super-admin who authorized the abandonment.</param>
    /// <param name="resolution">
    /// Resolution category from <see cref="XuiV3RenewalManualReviewResolutions" />. It must be the abandoned-not-applied
    /// value or its legacy-override variant.
    /// </param>
    /// <param name="reason">Sanitized English audit sentence; it is bounded and must never contain account identity.</param>
    /// <param name="cancellationToken">Token that cancels the conditional users.db update.</param>
    /// <returns>
    /// <c>true</c> when this call moved the row to failed and cleared the lock; <c>false</c> when the row is no longer an
    /// abandonable manual review (another administrator already resolved it, or settlement is not pending).
    /// </returns>
    /// <remarks>
    /// <para>
    /// The conditional UPDATE requires <c>manual_review</c> plus <c>pending</c> settlement. A non-pending settlement
    /// means a wallet debit may already exist for this operation, so the row is never unlocked by this path. The row is
    /// updated, never deleted, so the audit trail and the settlement ledger key remain inspectable forever.
    /// </para>
    /// <para>
    /// Clearing the lock is what lets the customer start a fresh renewal, and it is also why this method must only ever
    /// be called after the caller has proven that no financial effect exists for the operation.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">Thrown when the resolution is not an abandonment category.</exception>
    public async Task<bool> AbandonManualReviewAsNotAppliedAsync(
        XuiV3RenewalOperation operation,
        long adminTelegramUserId,
        string resolution,
        string reason,
        CancellationToken cancellationToken = default)
    {
        if (resolution != XuiV3RenewalManualReviewResolutions.AbandonedNotApplied &&
            resolution != XuiV3RenewalManualReviewResolutions.AbandonedNotAppliedLegacyOverride)
        {
            throw new ArgumentException("An abandonment resolution category is required.", nameof(resolution));
        }

        var now = DateTime.UtcNow;
        await using var context = _userDbContextFactory.CreateDbContext();
        var updated = await context.XuiV3RenewalOperations
            .Where(x => x.Id == operation.Id &&
                        x.Status == XuiV3RenewalOperationStatuses.ManualReview &&
                        x.SettlementStatus == XuiV3RenewalSettlementStatuses.Pending)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.Status, XuiV3RenewalOperationStatuses.Failed)
                    .SetProperty(x => x.AccountLockKey, (string)null)
                    .SetProperty(x => x.RecoveryLeaseUntilUtc, (DateTime?)null)
                    .SetProperty(x => x.RecoveryClaimToken, (string)null)
                    .SetProperty(x => x.NextReconcileAtUtc, (DateTime?)null)
                    .SetProperty(x => x.ManualReviewResolvedAtUtc, now)
                    .SetProperty(x => x.ManualReviewResolvedByTelegramUserId, adminTelegramUserId)
                    .SetProperty(x => x.ManualReviewResolution, resolution)
                    .SetProperty(x => x.LastError, Truncate(reason))
                    .SetProperty(x => x.UpdatedAtUtc, now),
                cancellationToken);

        if (updated != 1)
            return false;

        operation.Status = XuiV3RenewalOperationStatuses.Failed;
        operation.AccountLockKey = null;
        operation.RecoveryLeaseUntilUtc = null;
        operation.RecoveryClaimToken = null;
        operation.NextReconcileAtUtc = null;
        operation.ManualReviewResolvedAtUtc = now;
        operation.ManualReviewResolvedByTelegramUserId = adminTelegramUserId;
        operation.ManualReviewResolution = resolution;
        operation.UpdatedAtUtc = now;
        return true;
    }

    /// <summary>
    /// Reports whether any durable financial artifact already exists for one renewal operation.
    /// </summary>
    /// <param name="operation">Operation whose settlement idempotency key is checked.</param>
    /// <param name="cancellationToken">Token that cancels the users.db read.</param>
    /// <returns>
    /// <c>true</c> when a wallet ledger row or a website wallet debit receipt already carries this operation's
    /// settlement key, which forbids abandoning the operation.
    /// </returns>
    /// <remarks>
    /// The website receipt is inspected in every state, including <c>sending</c>: a committed remote intent is itself a
    /// financial artifact even when its final outcome is unknown, and unlocking the account would let the same customer
    /// be charged twice.
    /// </remarks>
    /// <example><code>if (await store.HasSettlementArtifactAsync(op, token)) Refuse();</code></example>
    public async Task<bool> HasSettlementArtifactAsync(
        XuiV3RenewalOperation operation,
        CancellationToken cancellationToken = default)
    {
        var ledgerKey = BuildSettlementLedgerKey(operation);
        var siteReceiptId = ReceiptKey(operation, true);
        await using var context = _userDbContextFactory.CreateDbContext();
        var hasLedgerRow = await context.WalletLedgerEntries
            .AsNoTracking()
            .AnyAsync(x => x.IdempotencyKey == ledgerKey, cancellationToken);
        if (hasLedgerRow)
            return true;

        return await context.Set<SiteWalletDebitOperation>()
            .AsNoTracking()
            .AnyAsync(x => x.Id == siteReceiptId, cancellationToken);
    }

    private static string Truncate(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return value.Length <= 2000 ? value : value[..2000];
    }
}
