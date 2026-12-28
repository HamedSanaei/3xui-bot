using Adminbot.Domain;
using Adminbot.Domain.Renewals;
using Newtonsoft.Json;

namespace Adminbot.Services.Renewals;

/// <summary>Immediate result of the sole authorized foreground renewal mutation across both storefronts.</summary>
internal enum RenewalWrite
{
    /// <summary>A different executor or expired claim forbids any further dispatch.</summary>
    ClaimLost,
    /// <summary>A well-formed negative panel envelope permitted definitive failure without settlement.</summary>
    Rejected,
    /// <summary>The application has no complete proof. Recovery uses GET only; the account stays locked.</summary>
    Uncertain,
    /// <summary>Original affirmative response, durably recorded by this executor, permits normal foreground completion.</summary>
    Acknowledged,
    /// <summary>A separate GET proved the target. Financial settlement is allowed but no further panel write is permitted.</summary>
    Observed
}

/// <summary>Single-shot send adapter shared by new owned and tenant confirmations, never injected into a worker.</summary>
internal static class RenewalDispatch
{
    /// <summary>Persists the start marker, sends one frozen target, and classifies any unusable response by GET only.</summary>
    /// <param name="store">Durable renewal journal holding the global target lock and the executor token.</param>
    /// <param name="server">Selected private panel, from the authenticated host configuration.</param>
    /// <param name="settings">Current request budget and transport settings; never logged.</param>
    /// <param name="row">Newly claimed row; bot, buyer, email, UUID and serialized target were frozen before admission.</param>
    /// <param name="token">Cancellation after the marker leaves recovery to the GET-only worker.</param>
    /// <returns>Evidence disposition. Only a directly acknowledged transition can enter foreground panel follow-ups.</returns>
    /// <remarks>HTTP errors, malformed success envelopes and lost acknowledgments are not evidence of rejection.
    /// Neither application menu can replay a POST, refund, or release a claim on a transport error.</remarks>
    /// <exception cref="OperationCanceledException">Application cancellation leaves a committed marker in place.</exception>
    /// <example><code>var result = await RenewalDispatch.SendOnceAsync(store, panel, config, fresh, token);</code></example>
    internal static async Task<RenewalWrite> SendOnceAsync(XuiV3RenewalOperationStore store, ServerInfo server,
        IConfiguration settings, XuiV3RenewalOperation row, CancellationToken token)
    {
        if (!row.RecoveryEligible || row.Status != XuiV3RenewalOperationStatuses.Processing ||
            row.MutationStartedAtUtc.HasValue || string.IsNullOrWhiteSpace(row.ClaimToken))
            return RenewalWrite.ClaimLost;
        var payload = JsonConvert.DeserializeObject<XuiV3ClientPayload>(row.MutationPayloadJson);
        if (payload == null || row.TargetEmail != payload.Email ||
            !RenewalIdentity.Matches(row, payload.Uuid, payload.Email) ||
            row.TargetTotalBytes != payload.TotalGB || row.TargetExpiryTime != payload.ExpiryTime)
            throw new InvalidOperationException("Conflicting renewal target.");
        if (!await store.MarkMutationStartedAsync(row, token))
            return RenewalWrite.ClaimLost;

        bool accepted;
        try
        {
            accepted = (await ApiServicev3.UpdateClientAsync(server, settings, row.TargetEmail, payload,
                token, XuiV3RequestRetryMode.NoAutomaticRetry)).Success;
        }
        catch (Exception ex) when (!token.IsCancellationRequested &&
            (ApiServicev3.IsTransientXuiTransportException(ex, token) ||
             ex is XuiV3ApiException or HttpRequestException or InvalidDataException or JsonException))
        {
            var (evidence, _) = await store.RecoverByReadBackAsync(row, server, settings, token);
            if (evidence.Outcome == RecoveryOutcome.Applied)
                return await store.ResolveAmbiguousToAppliedAsync(row, evidence, token)
                    ? RenewalWrite.Observed : RenewalWrite.ClaimLost;

            await store.MarkAmbiguousAsync(row, "Panel update unconfirmed; see GET-only evidence.", token, evidence);
            return RenewalWrite.Uncertain;
        }

        if (!accepted)
        {
            await store.MarkFailedAsync(row, "Panel rejected the renewal.", token);
            return RenewalWrite.Rejected;
        }
        return await store.MarkAppliedAsync(row, token) ? RenewalWrite.Acknowledged : RenewalWrite.ClaimLost;
    }
}
