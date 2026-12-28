namespace Adminbot.Domain.Renewals;

/// <summary>Canonical identity for the global renewal lock shared by all stores and bot runtimes.</summary>
public static class RenewalIdentity
{
    /// <summary>
    /// Normalizes an XUI account email for durable lock comparison.
    /// </summary>
    /// <param name="email">Panel client email; null and whitespace are allowed and normalize to an empty string.</param>
    /// <returns>Trimmed lowercase invariant email, or an empty string when no usable email was supplied.</returns>
    /// <remarks>The normalized value is database-only identity data and must not be written to callbacks or logs.</remarks>
    /// <example><code>NormalizeEmail(" Demo@Example ") == "demo@example"</code></example>
    public static string NormalizeEmail(string? email) => (email ?? string.Empty).Trim().ToLowerInvariant();

    /// <summary>
    /// Normalizes a panel UUID for primary account-lock comparison.
    /// </summary>
    /// <param name="uuid">Raw UUID from the freshly loaded panel client; null or invalid values are allowed.</param>
    /// <returns>Canonical lowercase UUID, or an empty string when the value is missing, empty or not a valid UUID.</returns>
    /// <remarks>UUID is preferred over email because account email may be edited without rebuilding the client.</remarks>
    /// <example><code>NormalizeUuid("550E8400-E29B-41D4-A716-446655440000")</code></example>
    public static string NormalizeUuid(string? uuid) =>
        Guid.TryParse((uuid ?? string.Empty).Trim(), out var parsed) && parsed != Guid.Empty
            ? parsed.ToString("D")
            : string.Empty;

    /// <summary>
    /// Builds the nullable unique lock key held by an unresolved renewal operation.
    /// </summary>
    /// <param name="uuid">Raw or normalized panel UUID; preferred when valid.</param>
    /// <param name="email">Raw or normalized client email used only when UUID is unavailable.</param>
    /// <returns>A stable UUID/email-prefixed key, or null when neither identity is usable.</returns>
    /// <remarks>The returned value is sensitive database identity data and must never be logged.</remarks>
    /// <example><code>BuildAccountLockKey(client.Uuid, client.Email)</code></example>
    public static string? BuildAccountLockKey(string? uuid, string? email)
    {
        var normalizedUuid = NormalizeUuid(uuid);
        if (!string.IsNullOrEmpty(normalizedUuid))
            return "uuid:" + normalizedUuid;

        var normalizedEmail = NormalizeEmail(email);
        return string.IsNullOrEmpty(normalizedEmail) ? null : "email:" + normalizedEmail;
    }

    /// <summary>Checks a fresh observation against a pinned operation, without accepting an email for a damaged UUID.</summary>
    /// <param name="operation">Required durable operation from the originating owned or tenant bot.</param>
    /// <param name="uuid">Optional UUID observed on the panel. Never log it.</param>
    /// <param name="email">Optional observed account name, used only for legacy operations without UUID.</param>
    /// <returns>True for the exact pinned UUID, or a nonempty normalized matching legacy email.</returns>
    /// <remarks>A renamed account can still be recovered by UUID; a recreated one cannot.</remarks>
    /// <example><code>if (!RenewalIdentity.Matches(operation, client.Uuid, client.Email)) return;</code></example>
    public static bool Matches(XuiV3RenewalOperation operation, string? uuid, string? email)
    {
        if (!string.IsNullOrWhiteSpace(operation.TargetUuid))
        {
            var pinned = NormalizeUuid(operation.TargetUuid);
            return pinned.Length != 0 && pinned == NormalizeUuid(uuid);
        }

        var fallback = NormalizeEmail(operation.TargetEmail);
        return fallback.Length != 0 && fallback == NormalizeEmail(email);
    }

    /// <summary>Checks the durable protocol boundary shared by settlement routes.</summary>
    /// <param name="row">Authoritative renewal operation; not a Telegram selection or client-supplied state.</param>
    /// <returns>True for an applied eligible operation, or an explicit audited confirmation, outside financial review.</returns>
    /// <remarks>Opening or inspecting a historical manual case is not authority. Automatic scans still require
    /// RecoveryEligible and a separate due lease, even for an administrator-confirmed case.</remarks>
    /// <example><code>if (!RenewalIdentity.CanSettle(row)) return;</code></example>
    public static bool CanSettle(XuiV3RenewalOperation row) =>
        row.Status == XuiV3RenewalOperationStatuses.Applied &&
        row.SettlementStatus is XuiV3RenewalSettlementStatuses.Pending or XuiV3RenewalSettlementStatuses.Settling
            or XuiV3RenewalSettlementStatuses.Settled &&
        !string.IsNullOrWhiteSpace(row.OperationId) &&
        (row.RecoveryEligible || (row.ManualReviewResolution == XuiV3RenewalManualReviewResolutions.ConfirmedApplied &&
            row.ManualReviewResolvedByTelegramUserId > 0 && row.ManualReviewResolvedAtUtc.HasValue));

    /// <summary>Returns the historical wallet reference without constructing a new payment identity during recovery.</summary>
    /// <param name="row">Original renewal row containing the opaque operation ID and Telegram payer.</param>
    /// <param name="site">True for website evidence; false for the local debit and matching ledger projection.</param>
    /// <returns>The stable per-operation key in the corresponding financial store. Do not display to customers.</returns>
    /// <remarks>Lookup and projection must use the same route that collected payment. A site timeout does not authorize a second key.</remarks>
    /// <example><code>var key = RenewalIdentity.ReceiptKey(operation, site: false);</code></example>
    public static string ReceiptKey(XuiV3RenewalOperation row, bool site) => site
        ? FormattableString.Invariant($"site:{row.TelegramUserId}:xui-v3-client:{row.OperationId}")
        : "renew:" + row.OperationId;
}
