using Adminbot.Domain;
using Adminbot.Domain.Renewals;
using Microsoft.EntityFrameworkCore;

namespace Adminbot.Persistence.Renewals;

/// <summary>Serializes global renewal admission before any network work, including legacy locks with missing UUIDs.</summary>
public static class RenewalAdmission
{
    /// <summary>Reserves a single operation or returns a previously admitted operation for the same payer and account.</summary>
    /// <param name="context">Fresh SQLite users or PostgreSQL application context, without a transaction or unrelated pending changes.</param>
    /// <param name="row">New prepared operation including bot, payer, original terms and both normalized identifiers.</param>
    /// <param name="token">Cancellation before commit rolls back the reservation. No panel request is sent.</param>
    /// <returns>Detached existing operation and false, inserted row and true, or null and the blocking operation ID.
    /// Only a newly committed reservation can request the separate pre-mutation claim.</returns>
    /// <remarks>The SQLite writer transaction or PostgreSQL transaction-scoped identity locks cover the fallback read and insert. Unique account indexes alone
    /// cannot serialize a UUID key against an email-only legacy key. Historical manual rows also block admission.
    /// No balance changes occur and no provider or UI call runs with a database transaction open.</remarks>
    /// <exception cref="DbUpdateException">Persistence failed; this is not evidence of a duplicate request.</exception>
    /// <exception cref="ArgumentException">The PostgreSQL reservation lacks a complete, consistent lock identity.</exception>
    /// <example><code>var admission = await RenewalAdmission.ReserveAsync(db, row, cancellationToken);</code></example>
    public static async Task<(XuiV3RenewalOperation? Operation, bool Created, string? BlockerId)> ReserveAsync(
        DbContext context, XuiV3RenewalOperation row, CancellationToken token)
    {
        // SQLite begins an immediate transaction. PostgreSQL must read a new snapshot after any
        // lock wait, including for a historical manual hold without a physical account key.
        var postgres = context.Database.IsNpgsql();
        await using var transaction = postgres
            ? await context.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, token)
            : await context.Database.BeginTransactionAsync(token);
        if (postgres)
            await LockPostgreSqlIdentityAsync(context, row, token);
        var existing = await context.Set<XuiV3RenewalOperation>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.OperationKey == row.OperationKey, token);
        if (existing != null)
        {
            if (existing.BotId != row.BotId || existing.TelegramUserId != row.TelegramUserId ||
                existing.TenantBotId != row.TenantBotId || existing.TenantBotOrderId != row.TenantBotOrderId ||
                !RenewalIdentity.Matches(existing, row.TargetUuid, row.TargetEmail))
                return (null, false, existing.OperationId);

            return (existing, false, null);
        }

        var conflict = await FindBlockerAsync(context, row.NormalizedTargetUuid ?? string.Empty,
            row.NormalizedTargetEmail ?? string.Empty, null, token);
        if (conflict != null)
            return (null, false, conflict.OperationId);

        context.Add(row);
        await context.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return (row, true, null);
    }

    /// <summary>Fences concurrent reservations by business key, UUID and fallback email across all storefronts.</summary>
    /// <param name="context">Caller-owned PostgreSQL context with a read-committed transaction in progress.</param>
    /// <param name="row">Prepared operation with real panel email and optional canonical UUID. Never log these values.</param>
    /// <param name="token">Cancellation releases acquired locks when the caller rolls back.</param>
    /// <returns>Completes when all matching writer keys are fenced until the caller ends its transaction.</returns>
    /// <exception cref="ArgumentException">A supplied identity is missing, malformed or inconsistently normalized.</exception>
    /// <remarks>Lock even the fallback email when a UUID exists. Order by numeric lock ID to avoid cycles.
    /// A hash collision can serialize unrelated requests but cannot replace the full blocker lookup.</remarks>
    /// <example><code>await LockPostgreSqlIdentityAsync(context, row, token);</code></example>
    private static async Task LockPostgreSqlIdentityAsync(DbContext context, XuiV3RenewalOperation row, CancellationToken token)
    {
        var email = RenewalIdentity.NormalizeEmail(row.TargetEmail);
        var uuid = RenewalIdentity.NormalizeUuid(row.TargetUuid);
        if (email.Length == 0 || string.IsNullOrWhiteSpace(row.OperationKey) ||
            (!string.IsNullOrWhiteSpace(row.TargetUuid) && uuid.Length == 0) ||
            email != row.NormalizedTargetEmail || uuid != (row.NormalizedTargetUuid ?? "") ||
            row.AccountLockKey != RenewalIdentity.BuildAccountLockKey(uuid, email))
            throw new ArgumentException("Incomplete renewal identity.", nameof(row));

        string[] keys = uuid.Length == 0
            ? ["operation:" + row.OperationKey, "email:" + email]
            : ["operation:" + row.OperationKey, "email:" + email, "uuid:" + uuid];
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_advisory_xact_lock(k)
            FROM (SELECT DISTINCT hashtextextended(value, 102) AS k FROM unnest({keys}::text[]) AS value ORDER BY k) locks
            """, token);
    }

    /// <summary>
    /// Executes the account-level unresolved lookup on an existing application context.
    /// </summary>
    /// <param name="context">Independent SQLite or PostgreSQL workflow context owned by the caller.</param>
    /// <param name="normalizedUuid">Canonical UUID or empty string.</param>
    /// <param name="normalizedEmail">Canonical email or empty string.</param>
    /// <param name="excludedOperationKey">Optional operation key excluded from the result.</param>
    /// <param name="cancellationToken">Token that cancels the query.</param>
    /// <returns>The oldest detached blocking row, or null.</returns>
    /// <remarks>The UI preflight is advisory. ReserveAsync repeats this lookup under a writer lock.</remarks>
    /// <example><code>var blocking = await RenewalAdmission.FindBlockerAsync(db, uuid, email, null, token);</code></example>
    public static Task<XuiV3RenewalOperation?> FindBlockerAsync(
        DbContext context,
        string normalizedUuid,
        string normalizedEmail,
        string? excludedOperationKey,
        CancellationToken cancellationToken)
    {
        return context.Set<XuiV3RenewalOperation>()
            .AsNoTracking()
            .Where(x => excludedOperationKey == null || x.OperationKey != excludedOperationKey)
            .Where(x =>
                x.Status == XuiV3RenewalOperationStatuses.Pending ||
                x.Status == XuiV3RenewalOperationStatuses.Processing ||
                x.Status == XuiV3RenewalOperationStatuses.Ambiguous ||
                x.Status == XuiV3RenewalOperationStatuses.ManualReview ||
                (x.Status == XuiV3RenewalOperationStatuses.Applied &&
                 x.SettlementStatus != XuiV3RenewalSettlementStatuses.Settled))
            .Where(x =>
                (!string.IsNullOrEmpty(normalizedUuid) && x.NormalizedTargetUuid == normalizedUuid) ||
                (!string.IsNullOrEmpty(normalizedEmail) &&
                 (string.IsNullOrEmpty(normalizedUuid) || string.IsNullOrEmpty(x.NormalizedTargetUuid)) &&
                 x.NormalizedTargetEmail == normalizedEmail))
            .OrderBy(x => x.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
    }
}
