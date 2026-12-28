using System.Text.Json;

namespace Adminbot.Domain.Renewals;

/// <summary>
/// Detailed result of comparing one fresh panel client with the durable pre-mutation snapshot and absolute target.
/// </summary>
public sealed class RenewalComparisonResult
{
    /// <summary>High-level state proven by the available read-only evidence.</summary>
    public required RecoveryOutcome Outcome { get; init; }

    /// <summary>
    /// Sanitized semicolon-separated field relations suitable for users.db and operational logs.
    /// </summary>
    public required string Summary { get; init; }
}

/// <summary>
/// Outcome of a detailed read-only comparison between a panel client, its pre-mutation snapshot, and target.
/// </summary>
public enum RecoveryOutcome
{
    /// <summary>The panel provably holds the absolute target values; the operation may be marked applied.</summary>
    Applied,

    /// <summary>
    /// Every controlled field still exactly matches the stored pre-mutation snapshot. Several observations across
    /// the commit-grace window are required before the operation can be failed and unlocked.
    /// </summary>
    DefinitelyPreMutation,

    /// <summary>
    /// At least one controlled field shows the target mutation while another required field does not. Settlement
    /// is forbidden and the account must stay locked for manual review.
    /// </summary>
    PartiallyApplied,

    /// <summary>
    /// Identity or controlled state differs from both the stored pre-mutation snapshot and complete target without
    /// proving this mutation. The account remains locked for manual review.
    /// </summary>
    Drifted,

    /// <summary>The panel or required comparison evidence was unavailable; the operation stays locked.</summary>
    Unavailable
}

/// <summary>Durable action taken after persisting one background comparison result.</summary>
public enum ReconciliationDisposition
{
    /// <summary>Another GET-only attempt was scheduled and the account remains locked.</summary>
    RetryScheduled,

    /// <summary>The operation moved to manual review and remains locked.</summary>
    ManualReview,

    /// <summary>Repeated unchanged observations proved NotApplied; settlement stayed untouched and lock cleared.</summary>
    DefinitivelyFailed,

    /// <summary>The recovery lease was lost or the row was no longer eligible; no transition occurred.</summary>
    NoChange
}

/// <summary>
/// Minimal renewal-controlled panel state retained for comparison so a delayed timeout can be classified safely.
/// </summary>
public sealed class RenewalClientSnapshot
{
    /// <summary>Quota in bytes in the observation.</summary>
    public long TotalBytes { get; init; }

    /// <summary>Expiry representation in panel milliseconds in the observation.</summary>
    public long ExpiryTime { get; init; }

    /// <summary>Client enabled state in the observation.</summary>
    public bool Enable { get; init; }

    /// <summary>Panel Telegram owner in the observation; compared only when renewal intentionally changes it.</summary>
    public long TgId { get; init; }

    /// <summary>Raw metadata in the observation; comparisons parse JSON semantically when possible.</summary>
    public string? Comment { get; init; }
}

/// <summary>Compares panel-controlled renewal effects without knowing any API or store implementation.</summary>
/// <remarks>Use the original frozen payload only. Inbound membership and transport credentials are not part of
/// the mutation. The sanitized result is the only observation allowed in logs or operator notifications.</remarks>
public static class RenewalEvidence
{
    /// <summary>Compares an exact-identity GET with the absolute target and optional complete prior snapshot.</summary>
    /// <param name="observed">Fresh quota in bytes, signed expiry milliseconds, enabled state, owner and private metadata.</param>
    /// <param name="targetPayload">Fields from the durable request, not a plan recalculated at recovery time.</param>
    /// <param name="preSnapshot">Original complete state; null prohibits any pre-state release.</param>
    /// <returns>The proof class and field relations without values, identifiers or raw metadata.</returns>
    /// <remarks>Identity and payload integrity must be verified before calling. A bounded timestamp must not
    /// satisfy a lifetime target; negative first-connection durations also require exact equality.</remarks>
    /// <example><code>var evidence = RenewalEvidence.Compare(actual, frozenTarget, previous);</code></example>
    public static RenewalComparisonResult Compare(RenewalClientSnapshot observed,
        RenewalClientSnapshot targetPayload, RenewalClientSnapshot? preSnapshot)
    {
        var totalBytes = observed.TotalBytes;
        var expiry = observed.ExpiryTime;
        var quotaAtTarget = targetPayload.TotalBytes == 0 ? totalBytes == 0 : totalBytes >= targetPayload.TotalBytes;
        var expiryAtTarget = targetPayload.ExpiryTime <= 0 ? expiry == targetPayload.ExpiryTime : expiry >= targetPayload.ExpiryTime;
        var enableAtTarget = observed.Enable == targetPayload.Enable;
        var metadataAtTarget = SemanticJsonEquals(observed.Comment, targetPayload.Comment);
        var ownerChanged = preSnapshot != null && preSnapshot.TgId != targetPayload.TgId;
        var ownerAtTarget = !ownerChanged || observed.TgId == targetPayload.TgId;

        var quotaAtPre = preSnapshot != null && totalBytes == preSnapshot.TotalBytes;
        var expiryAtPre = preSnapshot != null && expiry == preSnapshot.ExpiryTime;
        var enableAtPre = preSnapshot != null && observed.Enable == preSnapshot.Enable;
        var metadataAtPre = preSnapshot != null && SemanticJsonEquals(observed.Comment, preSnapshot.Comment);
        var ownerAtPre = preSnapshot != null && observed.TgId == preSnapshot.TgId;

        var summary = string.Join(";", new[]
        {
            "identity=target",
            "quota=" + Relation(quotaAtTarget, quotaAtPre),
            "expiry=" + Relation(expiryAtTarget, expiryAtPre),
            "enable=" + Relation(enableAtTarget, enableAtPre),
            "metadata=" + Relation(metadataAtTarget, metadataAtPre),
            "owner=" + (ownerChanged ? Relation(ownerAtTarget, ownerAtPre) : "not-controlled")
        });

        if (quotaAtTarget && expiryAtTarget && enableAtTarget && metadataAtTarget && ownerAtTarget)
            return Result(RecoveryOutcome.Applied, summary);

        var completePreState = preSnapshot != null && quotaAtPre && expiryAtPre && enableAtPre && metadataAtPre && ownerAtPre;
        if (completePreState)
            return Result(RecoveryOutcome.DefinitelyPreMutation, summary);

        var changedFieldShowsTarget =
            (preSnapshot == null || targetPayload.TotalBytes != preSnapshot.TotalBytes) &&
                (quotaAtTarget || HasMovedTowardTarget(totalBytes, preSnapshot?.TotalBytes, targetPayload.TotalBytes)) ||
            (preSnapshot == null || targetPayload.ExpiryTime != preSnapshot.ExpiryTime) &&
                (expiryAtTarget || HasMovedTowardTarget(expiry, preSnapshot?.ExpiryTime, targetPayload.ExpiryTime)) ||
            (preSnapshot == null || targetPayload.Enable != preSnapshot.Enable) && enableAtTarget ||
            (preSnapshot == null || !SemanticJsonEquals(targetPayload.Comment, preSnapshot.Comment)) && metadataAtTarget ||
            ownerChanged && ownerAtTarget;
        return Result(
            changedFieldShowsTarget ? RecoveryOutcome.PartiallyApplied : RecoveryOutcome.Drifted,
            summary);
    }

    /// <summary>Detects a numeric value moving away from pre-state in the target direction without reaching target.</summary>
    /// <param name="actual">Fresh observed quota or expiry representation.</param>
    /// <param name="pre">Stored pre-mutation value, or null when historical evidence is insufficient.</param>
    /// <param name="target">Absolute mutation target.</param>
    /// <returns><c>true</c> only when the value moved from pre toward target.</returns>
    /// <remarks>Partial progress holds the lock even when another field has not changed yet.</remarks>
    /// <example><code>HasMovedTowardTarget(15, 10, 20); // true</code></example>
    private static bool HasMovedTowardTarget(long actual, long? pre, long target)
    {
        if (!pre.HasValue || pre.Value == target)
            return false;

        return target > pre.Value
            ? actual > pre.Value
            : actual < pre.Value;
    }

    /// <summary>Compares private panel metadata structurally, ignoring insignificant JSON formatting and member order.</summary>
    /// <param name="left">Observed panel comment, possibly null or a legacy plain string. Never log it.</param>
    /// <param name="right">Frozen target or pre-mutation comment, possibly null. Never log it.</param>
    /// <returns>True for identical text or equivalent JSON, preserving array order and case.</returns>
    /// <remarks>Malformed, nonidentical plain text is not evidence of equivalence. No date parsing or casing conversions.</remarks>
    /// <example><code>SemanticJsonEquals("{ }", "{}"); // true</code></example>
    private static bool SemanticJsonEquals(string? left, string? right)
    {
        if (string.Equals(left ?? string.Empty, right ?? string.Empty, StringComparison.Ordinal))
            return true;
        try
        {
            using var first = JsonDocument.Parse(left ?? "null");
            using var second = JsonDocument.Parse(right ?? "null");
            return JsonElement.DeepEquals(first.RootElement, second.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Maps target/pre booleans to a non-sensitive field relation label.</summary>
    /// <param name="target">Whether the observed value satisfies target semantics.</param>
    /// <param name="pre">Whether the observed value equals the pre-mutation snapshot.</param>
    /// <returns><c>target</c>, <c>pre</c>, or <c>other</c>.</returns>
    /// <remarks>Prefer the target label when the field did not change.</remarks>
    /// <example><code>Relation(false, true); // pre</code></example>
    private static string Relation(bool target, bool pre) => target ? "target" : pre ? "pre" : "other";

    /// <summary>Creates a bounded operational outcome from predefined field labels only.</summary>
    /// <param name="outcome">Closed proof category; uncertainty must not imply a successful update.</param>
    /// <param name="summary">Value-free relations from controlled fields and a short read-source label.</param>
    /// <returns>Non-null proof safe for the diagnostic column and structured logs.</returns>
    /// <remarks>Do not pass panel error text, input identifiers or exception messages.</remarks>
    /// <example><code>return Result(RecoveryOutcome.Unavailable, "read=invalid");</code></example>
    public static RenewalComparisonResult Result(RecoveryOutcome outcome, string summary) =>
        new() { Outcome = outcome, Summary = summary.Length <= 1000 ? summary : summary[..1000] };

    /// <summary>Classifies missing, invalid or inaccessible evidence as inconclusive.</summary>
    /// <param name="summary">Non-sensitive reason code from transport or durable-payload validation.</param>
    /// <returns>A result that neither authorizes settlement nor increases exact pre-state evidence.</returns>
    /// <remarks>Unavailability supplies no pre-mutation observation. It neither releases the account nor authorizes a payment.</remarks>
    /// <example><code>return Unavailable("identity=unavailable");</code></example>
    public static RenewalComparisonResult Unavailable(string summary) => Result(RecoveryOutcome.Unavailable, summary);
}
