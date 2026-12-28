using Adminbot.Application.Renewals;
using Adminbot.Domain;
using Adminbot.Domain.Renewals;
using Xunit;

namespace Adminbot.Tests;

/// <summary>Checks absolute, clock-driven renewal decisions without network, bot state or a live catalog.</summary>
public sealed class RenewalPolicyTests
{
    /// <summary>Synthetic UTC millisecond reference. Never uses local time or a production expiry.</summary>
    private const long Now = 2_000_000_000_000;

    /// <summary>One signed first-use day in XUI milliseconds.</summary>
    private const long Day = 86_400_000;

    /// <summary>Verifies active and expired metered renewals and each FUP duration mode.</summary>
    /// <param name="fixedFup">True for unlimited fair-usage plans, false for metered plans.</param>
    /// <param name="expiry">Starting panel value, in signed milliseconds.</param>
    /// <param name="days">New whole days. Zero represents a lifetime metered purchase.</param>
    /// <param name="end">Exact expected panel value in milliseconds, retaining time of day.</param>
    /// <param name="total">Absolute target quota in synthetic bytes, not displayed whole gigabytes.</param>
    /// <param name="remaining">FUP balance in synthetic bytes or newly purchased metered amount.</param>
    /// <param name="finalDays">Rounded whole-day equivalent recorded in the final metadata.</param>
    /// <remarks>A single instant decides whether to replace quota, so an expiry between reads cannot change terms.</remarks>
    [Theory]
    [InlineData(true, Now - 1, 31, -31 * Day, 20, 20, 31)]
    [InlineData(true, Now + 1, 31, Now + 1 + 31 * Day, 30, 26, 32)]
    [InlineData(true, 0, 31, -31 * Day, 30, 26, 31)]
    [InlineData(true, -2 * Day, 31, -33 * Day, 30, 26, 33)]
    [InlineData(true, Now, 0, 0, 20, 20, 0)]
    [InlineData(true, Now + 1, 0, Now + 1, 30, 26, 1)]
    [InlineData(false, Now, 30, Now + 30 * Day, 20, 20, 30)]
    [InlineData(false, Now + 1, 30, Now + 30 * Day + 1, 30, 20, 31)]
    [InlineData(false, 0, 0, 0, 30, 20, 0)]
    public void Renewal_preserves_the_signed_panel_clock(bool fixedFup, long expiry, int days, long end,
        long total, long remaining, int finalDays)
    {
        var target = RenewalTarget.Calculate(fixedFup, 10, 4, expiry, 20, days, DateTimeOffset.FromUnixTimeMilliseconds(Now));
        Assert.Equal(expiry is > 0 and <= Now, target.Expired);
        Assert.Equal(end, target.ExpiryTime);
        Assert.Equal(total, target.TotalBytes);
        Assert.Equal(remaining, target.AvailableBytes);
        Assert.Equal(finalDays, target.FinalDays);
    }

    /// <summary>Rejects malformed counters before permanently reserving a renewal operation.</summary>
    [Fact]
    public void Renewal_rejects_overflow_and_negative_quota()
    {
        var clock = DateTimeOffset.FromUnixTimeMilliseconds(Now);
        Assert.Throws<OverflowException>(() => RenewalTarget.Calculate(true, long.MaxValue, 0, 0, 1, 1, clock));
        Assert.Throws<OverflowException>(() => RenewalTarget.Calculate(true, 1, 0, long.MinValue, 1, 1, clock));
        Assert.Throws<ArgumentOutOfRangeException>(() => RenewalTarget.Calculate(false, 1, 0, 0, -1, 1, clock));
        Assert.Throws<ArgumentOutOfRangeException>(() => RenewalTarget.Calculate(false, 1, 0, 0, 1, -1, clock));
    }

    /// <summary>Requires exact lifetime and first-use values, even when quota and semantic metadata already match.</summary>
    /// <param name="targetExpiry">Expected signed panel expiry in milliseconds.</param>
    /// <param name="actualExpiry">Different signed expiry still visible on GET.</param>
    /// <remarks>The old zero-expiry shortcut accepted a finite client for a lifetime purchase.</remarks>
    [Theory]
    [InlineData(0, Now)]
    [InlineData(-31 * Day, -30 * Day)]
    [InlineData(Now, Now - 1)]
    public void Renewal_requires_exact_nonpositive_expiry(long targetExpiry, long actualExpiry)
    {
        var before = new RenewalClientSnapshot { ExpiryTime = actualExpiry, TotalBytes = 10 };
        var observed = new RenewalClientSnapshot { ExpiryTime = actualExpiry, TotalBytes = 20, Comment = "note" };
        var target = new RenewalClientSnapshot { ExpiryTime = targetExpiry, TotalBytes = 20, Comment = "note" };
        Assert.Equal(RecoveryOutcome.PartiallyApplied, RenewalEvidence.Compare(observed, target, before).Outcome);
        Assert.Equal(RecoveryOutcome.Applied, RenewalEvidence.Compare(target, target, before).Outcome);
    }

    /// <summary>Only a controlled owner change matters; zero quota and private nested JSON need exact semantics.</summary>
    /// <remarks>Plain text is ordinal, objects ignore order, arrays preserve it, and output is value-free.</remarks>
    [Fact]
    public void Renewal_prior_evidence_differentiates_partial_and_drift()
    {
        var before = new RenewalClientSnapshot { TotalBytes = 10, TgId = 7, Comment = "old" };
        var target = new RenewalClientSnapshot { TotalBytes = 0, TgId = 8, Comment = """{"b":[true,1],"c":{"a":1}}""" };
        var exact = new RenewalClientSnapshot { TgId = 8, Comment = """{"c": {"a": 1}, "b": [true,1]}""" };
        var changedArray = new RenewalClientSnapshot { TgId = 8, Comment = """{"b":[1,true],"c":{"a":1}}""" };
        var wrongOwner = new RenewalClientSnapshot { TgId = 7, Comment = exact.Comment };
        var wrongQuota = new RenewalClientSnapshot { TotalBytes = 1, TgId = 8, Comment = exact.Comment };
        var drift = new RenewalClientSnapshot { TotalBytes = 11, TgId = 7, Comment = "OLD" };
        Assert.Equal(RecoveryOutcome.Applied, RenewalEvidence.Compare(exact, target, before).Outcome);
        Assert.Equal(RecoveryOutcome.PartiallyApplied, RenewalEvidence.Compare(changedArray, target, before).Outcome);
        Assert.Equal(RecoveryOutcome.PartiallyApplied, RenewalEvidence.Compare(wrongOwner, target, before).Outcome);
        Assert.Equal(RecoveryOutcome.PartiallyApplied, RenewalEvidence.Compare(wrongQuota, target, before).Outcome);
        var result = RenewalEvidence.Compare(drift, target, before);
        Assert.Equal(RecoveryOutcome.Drifted, result.Outcome);
        Assert.Contains("quota=other", result.Summary);
        Assert.DoesNotContain("OLD", result.Summary);
        Assert.Equal(RecoveryOutcome.DefinitelyPreMutation, RenewalEvidence.Compare(before, target, before).Outcome);
    }

    /// <summary>Only three exact reads spanning the grace period release; delayed transport alone proves nothing.</summary>
    /// <remarks>The same operation must not debit a wallet or generate a second mutation to determine its state.</remarks>
    [Fact]
    public void Renewal_grace_and_evidence_are_independent_limits()
    {
        var start = DateTimeOffset.FromUnixTimeMilliseconds(Now).UtcDateTime;
        var row = new XuiV3RenewalOperation { RecoveryEligible = true, CreatedAtUtc = start, MutationStartedAtUtc = start };
        var retry = RenewalRecoveryPolicy.Decide(row, RecoveryOutcome.Unavailable, start);
        Assert.Equal(start.AddSeconds(15), retry.NextAttempt);
        Assert.Equal(0, retry.PreCount);
        Assert.Null(retry.FirstObserved);
        row.PreMutationObservationCount = 2;
        row.FirstPreMutationObservedAtUtc = start;
        var early = RenewalRecoveryPolicy.Decide(row, RecoveryOutcome.DefinitelyPreMutation, start.AddMinutes(10).AddTicks(-1));
        Assert.Equal(ReconciliationDisposition.RetryScheduled, early.Action);
        var missing = RenewalRecoveryPolicy.Decide(row, RecoveryOutcome.Unavailable, start.AddMinutes(10));
        Assert.Equal(2, missing.PreCount);
        Assert.Equal(start, missing.FirstObserved);
        var exact = RenewalRecoveryPolicy.Decide(row, RecoveryOutcome.DefinitelyPreMutation, start.AddMinutes(10));
        Assert.Equal(3, exact.PreCount);
        Assert.Null(exact.NextAttempt);
        Assert.Equal(ReconciliationDisposition.DefinitivelyFailed, exact.Action);
        row.FirstPreMutationObservedAtUtc = start.AddMinutes(-1);
        Assert.Equal(ReconciliationDisposition.RetryScheduled,
            RenewalRecoveryPolicy.Decide(row, RecoveryOutcome.DefinitelyPreMutation, start.AddMinutes(12)).Action);
        foreach (var outcome in new[] { RecoveryOutcome.PartiallyApplied, RecoveryOutcome.Drifted })
        {
            var decision = RenewalRecoveryPolicy.Decide(row, outcome, start.AddSeconds(1));
            Assert.Equal(ReconciliationDisposition.ManualReview, decision.Action);
            Assert.Equal(0, decision.PreCount);
        }

        Assert.Equal(ReconciliationDisposition.ManualReview,
            RenewalRecoveryPolicy.Decide(row, RecoveryOutcome.Unavailable, start.AddDays(1)).Action);
        row.ReconcileAttemptCount = 11;
        Assert.Equal(ReconciliationDisposition.ManualReview,
            RenewalRecoveryPolicy.Decide(row, RecoveryOutcome.Unavailable, start.AddHours(1)).Action);
        Assert.Throws<ArgumentException>(() => RenewalRecoveryPolicy.Decide(row, RecoveryOutcome.Applied, start));
        row.RecoveryEligible = false;
        Assert.Throws<ArgumentException>(() => RenewalRecoveryPolicy.Decide(row, RecoveryOutcome.Unavailable, start));
    }
}
