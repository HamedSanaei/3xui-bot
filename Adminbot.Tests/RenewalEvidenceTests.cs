using Adminbot.Domain;
using Newtonsoft.Json;
using Xunit;
using Outcome = Adminbot.Domain.Renewals.RecoveryOutcome;

/// <summary>Characterizes read-only renewal evidence independently of Telegram, settlement and the panel transport.</summary>
/// <remarks>All values are synthetic. The comparison never grants a new mutation claim or performs a debit.</remarks>
public sealed class RenewalEvidenceTests
{
    /// <summary>Distinguishes a delayed complete update from unchanged, partial, replaced and ineligible targets.</summary>
    /// <remarks>
    /// The same panel identity is observed before and after a simulated timeout. Only the absolute controlled target
    /// can enter settlement. Neither inbound membership nor JSON property order is a renewal-controlled change.
    /// A matching email must not compensate for a replaced UUID. Historical operations are never eligible by default.
    /// </remarks>
    [Fact]
    public void Delayed_renewal_requires_the_complete_eligible_target_on_the_original_identity()
    {
        var observed = new XuiV3Client
        {
            Email = "fixture@example.invalid", Uuid = "00000000-0000-4000-8000-000000000001",
            TotalGB = 10L << 30, ExpiryTime = 1_800_000_000_000, Enable = false,
            Comment = """{"cycle":1}""", InboundIds = [1], TgId = 5150
        };
        var target = new XuiV3ClientPayload
        {
            Email = observed.Email, Uuid = observed.Uuid, TotalGB = 20L << 30,
            ExpiryTime = 1_802_592_000_000, Enable = true, TgId = observed.TgId,
            Comment = """{"cycle":2,"serviceKey":"normal"}"""
        };
        var operation = new XuiV3RenewalOperation
        {
            TargetEmail = target.Email, TargetUuid = target.Uuid, RecoveryEligible = true,
            ExpectedTotalBytesBefore = observed.TotalGB, ExpectedExpiryTimeBefore = observed.ExpiryTime,
            TargetTotalBytes = target.TotalGB, TargetExpiryTime = target.ExpiryTime,
            PreMutationSnapshotJson = XuiV3RenewalOperationStore.BuildPreMutationSnapshotJson(observed),
            MutationPayloadJson = JsonConvert.SerializeObject(target)
        };

        Assert.Equal(Outcome.DefinitelyPreMutation, XuiV3RenewalOperationStore.CompareRenewalState(observed, operation).Outcome);
        // A malformed snapshot must never prove a negative and release an ambiguous account.
        var exact = operation.PreMutationSnapshotJson;
        foreach (var broken in new[]
        {
            exact.Replace("\"Enable\":false", "\"Enable\":\"false\"", StringComparison.Ordinal),
            exact.Insert(1, "\"Enable\":true,"),
            exact.Insert(1, "\"enable\":false,")
        })
        {
            operation.PreMutationSnapshotJson = broken;
            Assert.Equal(Outcome.Unavailable, XuiV3RenewalOperationStore.CompareRenewalState(observed, operation).Outcome);
        }
        operation.PreMutationSnapshotJson = exact;
        operation.ExpectedTotalBytesBefore++;
        Assert.Equal(Outcome.Unavailable, XuiV3RenewalOperationStore.CompareRenewalState(observed, operation).Outcome);
        operation.ExpectedTotalBytesBefore--;
        observed.TotalGB = target.TotalGB;
        Assert.Equal(Outcome.PartiallyApplied, XuiV3RenewalOperationStore.CompareRenewalState(observed, operation).Outcome);
        observed.ExpiryTime = target.ExpiryTime;
        observed.Comment = """{ "serviceKey": "normal", "cycle": 2 }""";
        Assert.Equal(Outcome.PartiallyApplied, XuiV3RenewalOperationStore.CompareRenewalState(observed, operation).Outcome);
        observed.Enable = true;
        observed.InboundIds = [2, 3];
        Assert.Equal(Outcome.Applied, XuiV3RenewalOperationStore.CompareRenewalState(observed, operation).Outcome);

        // Identical target values are insufficient for historical rows, even on a successful panel read.
        operation.RecoveryEligible = false;
        Assert.Equal(Outcome.Unavailable, XuiV3RenewalOperationStore.CompareRenewalState(observed, operation).Outcome);
        operation.RecoveryEligible = true;
        observed.Uuid = "00000000-0000-4000-8000-000000000002";
        var drift = XuiV3RenewalOperationStore.CompareRenewalState(observed, operation);
        Assert.Equal(Outcome.Drifted, drift.Outcome);
        Assert.DoesNotContain(observed.Email, drift.Summary);
        Assert.DoesNotContain(observed.Uuid, drift.Summary);
    }
}
