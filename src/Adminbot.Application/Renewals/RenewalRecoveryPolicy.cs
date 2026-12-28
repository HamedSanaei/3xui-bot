using Adminbot.Domain;
using Adminbot.Domain.Renewals;

namespace Adminbot.Application.Renewals;

/// <summary>Next GET-only recovery step, persisted with a single conditional update against the current claim.</summary>
/// <param name="Attempt">New positive number of completed non-applied observations, including transport failures.</param>
/// <param name="PreCount">Successful exact pre-mutation observations; transport failures do not increment it.</param>
/// <param name="FirstObserved">UTC time of first exact observation, null until proven.</param>
/// <param name="Action">Whether to keep polling, hold for review, or conclude non-application without settlement.</param>
/// <param name="NextAttempt">UTC eligibility for another GET, null for a terminal decision.</param>
public readonly record struct RenewalRecoveryStep(int Attempt, int PreCount, DateTime? FirstObserved,
    ReconciliationDisposition Action, DateTime? NextAttempt);

/// <summary>Decides what incomplete read-only evidence permits independently of UI, database and panel transports.</summary>
public static class RenewalRecoveryPolicy
{
    /// <summary>Maximum automatic GET-only attempts before an inconclusive operation requires manual review.</summary>
    public const int MaximumAutomaticReconcileAttempts = 12;

    /// <summary>Maximum age of an ambiguous operation before automatic recovery escalates it to manual review.</summary>
    public static readonly TimeSpan MaximumAutomaticReconcileAge = TimeSpan.FromHours(24);

    /// <summary>Minimum successful unchanged observations before a timed-out mutation can be declared not applied.</summary>
    public const int MinimumPreMutationObservations = 3;

    /// <summary>Conservative time over which an unchanged client must be observed before releasing its renewal lock.</summary>
    public static readonly TimeSpan PreMutationCommitGrace = TimeSpan.FromMinutes(10);

    /// <summary>Evaluates one non-applied result for a previously claimed eligible operation.</summary>
    /// <param name="operation">Detached durable operation with prior observations, never a newly calculated target.</param>
    /// <param name="outcome">Result of comparing a single GET, including a transport failure as unavailable.</param>
    /// <param name="now">UTC observation instant shared with the atomic evidence write.</param>
    /// <returns>Pure decision. Only definitive non-application releases the lock, never a payment or debit.</returns>
    /// <remarks>Require at least three successful GETs spanning ten minutes after the recorded start.
    /// A partial effect or drift cannot age into a retry. Unavailable reads never add evidence.</remarks>
    /// <exception cref="ArgumentException">The operation is historical or the target was proven; neither may use this path.</exception>
    /// <example><code>var step = RenewalRecoveryPolicy.Decide(row, evidence.Outcome, clock.GetUtcNow().UtcDateTime);</code></example>
    public static RenewalRecoveryStep Decide(XuiV3RenewalOperation operation, RecoveryOutcome outcome, DateTime now)
    {
        if (!operation.RecoveryEligible || outcome == RecoveryOutcome.Applied)
            throw new ArgumentException("Expected an eligible unresolved comparison.", nameof(outcome));

        var attempt = operation.ReconcileAttemptCount + 1;
        var preObservation = outcome == RecoveryOutcome.DefinitelyPreMutation;
        var preservePreEvidence = outcome == RecoveryOutcome.Unavailable;
        var preCount = preObservation
            ? operation.PreMutationObservationCount + 1
            : preservePreEvidence ? operation.PreMutationObservationCount : 0;
        var firstPreObservedAt = preObservation
            ? operation.FirstPreMutationObservedAtUtc ?? now
            : preservePreEvidence ? operation.FirstPreMutationObservedAtUtc : (DateTime?)null;
        var graceElapsed = preObservation &&
                           preCount >= MinimumPreMutationObservations &&
                           firstPreObservedAt.HasValue &&
                           now - firstPreObservedAt.Value >= PreMutationCommitGrace &&
                           operation.MutationStartedAtUtc.HasValue &&
                           firstPreObservedAt.Value >= operation.MutationStartedAtUtc.Value;
        var manualReview = (!preObservation && !preservePreEvidence) ||
                           (!graceElapsed &&
                            (attempt >= MaximumAutomaticReconcileAttempts ||
                             operation.CreatedAtUtc <= now.Subtract(MaximumAutomaticReconcileAge)));
        var delaySeconds = Math.Min(1800, 15 * Math.Pow(2, Math.Min(attempt - 1, 7)));
        var action = graceElapsed ? ReconciliationDisposition.DefinitivelyFailed :
            manualReview ? ReconciliationDisposition.ManualReview : ReconciliationDisposition.RetryScheduled;
        return new(attempt, preCount, firstPreObservedAt, action, manualReview || graceElapsed ? null : now.AddSeconds(delaySeconds));
    }
}
