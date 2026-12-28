using Adminbot.Domain;
using Adminbot.Domain.Renewals;
using Microsoft.EntityFrameworkCore;

namespace Adminbot.Persistence.Renewals;

/// <summary>Serializes global renewal admission before any network work, including legacy locks with missing UUIDs.</summary>
public static class RenewalAdmission
{
    /// <summary>Reserves a single operation or returns a previously admitted operation for the same payer and account.</summary>
    /// <param name="context">Fresh caller-owned users context, without a transaction or unrelated pending changes.</param>
    /// <param name="row">New prepared operation including bot, payer, original terms and both normalized identifiers.</param>
    /// <param name="token">Cancellation before commit rolls back the reservation. No panel request is sent.</param>
    /// <returns>Detached existing operation and false, inserted row and true, or null and the blocking operation ID.
    /// Only a newly committed reservation can request the separate pre-mutation claim.</returns>
    /// <remarks>The SQLite writer transaction covers the fallback read and insert. Unique account indexes alone
    /// cannot serialize a UUID key against an email-only legacy key. Historical manual rows also block admission.
    /// No balance changes occur and no provider or UI call runs with a database transaction open.</remarks>
    /// <exception cref="DbUpdateException">Persistence failed; this is not evidence of a duplicate request.</exception>
    /// <example><code>var admission = await RenewalAdmission.ReserveAsync(db, row, cancellationToken);</code></example>
    public static async Task<(XuiV3RenewalOperation? Operation, bool Created, string? BlockerId)> ReserveAsync(
        DbContext context, XuiV3RenewalOperation row, CancellationToken token)
    {
        // SQLite begins an immediate transaction here. A competing writer sees the committed snapshot,
        // including a manual-review duplicate whose nullable physical lock key cannot protect the email.
        await using var transaction = await context.Database.BeginTransactionAsync(token);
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

    /// <summary>
    /// Executes the account-level unresolved lookup on an existing users.db context.
    /// </summary>
    /// <param name="context">Independent users.db context owned by the caller.</param>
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
