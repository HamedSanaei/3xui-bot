using Adminbot.Domain;
using Adminbot.Domain.Renewals;

namespace Adminbot.Services.Renewals;

/// <summary>Guards the limited foreground-only steps after a directly acknowledged renewal POST.</summary>
/// <remarks>Recovery must never call the reset or activation paths, even after proving the target by GET.</remarks>
internal static class RenewalFollowUp
{
    /// <summary>Checks the current client against the exact identity and entitlement just written.</summary>
    /// <param name="client">Fresh detail response, or null if unreadable. Never log the raw response.</param>
    /// <param name="email">Required panel email from the original accepted payload.</param>
    /// <param name="uuid">Pinned panel UUID; a legacy UUID-less target only matches another UUID-less record.</param>
    /// <param name="quota">Exact new quota in bytes; zero represents unlimited traffic.</param>
    /// <param name="expiry">Exact signed panel expiry in milliseconds, including zero or a negative first-use duration.</param>
    /// <returns>True only for the same target. A stale or superseded snapshot cannot authorize a new write.</returns>
    /// <remarks>Use direct fields, not a list overlay: the enable endpoint replaces the full client with this snapshot.</remarks>
    /// <example><code>if (!Matches(current, target.Email, target.Uuid, target.TotalGB, target.ExpiryTime)) return false;</code></example>
    internal static bool Matches(XuiV3Client client, string email, string uuid, long quota, long expiry)
    {
        if (client == null || string.IsNullOrWhiteSpace(email) ||
            RenewalIdentity.NormalizeEmail(email) != RenewalIdentity.NormalizeEmail(client.Email) ||
            client.TotalGB != quota || client.ExpiryTime != expiry)
            return false;

        if (string.IsNullOrWhiteSpace(uuid))
            return string.IsNullOrWhiteSpace(client.Uuid);

        var expected = RenewalIdentity.NormalizeUuid(uuid);
        return expected.Length != 0 && expected == RenewalIdentity.NormalizeUuid(client.Uuid);
    }

    /// <summary>Clears the previous expired cycle's traffic only after verifying the target on the same panel.</summary>
    /// <param name="server">Required panel that accepted the original foreground write. Never log its credentials.</param>
    /// <param name="settings">Host transport configuration for this panel.</param>
    /// <param name="renewal">Original completed calculation with absolute payload, never recomputed during recovery.</param>
    /// <param name="logger">Caller category for identifier-free operational warnings.</param>
    /// <param name="token">Cancels foreground work, never grants permission to repeat a write.</param>
    /// <returns>True only for an acknowledged reset; false when unnecessary, unavailable, rejected or uncertain.</returns>
    /// <remarks>
    /// No financial effects. The legacy counter fallback is allowed only after explicit refusal and another identity
    /// check. Neither write is retried on ambiguous transport failure: another reset could delete fresh usage.
    /// </remarks>
    /// <example><code>var reset = await ResetAsync(panel, config, accepted, logger, token);</code></example>
    internal static async Task<bool> ResetAsync(ServerInfo server, IConfiguration settings,
        XuiV3RenewalCalculation renewal, ILogger logger, CancellationToken token)
    {
        if (renewal?.ShouldResetTraffic != true)
            return false;

        var target = renewal.Payload;
        try
        {
            // Each endpoint addresses a mutable email. A rename or replacement must invalidate the next step.
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var detail = await ApiServicev3.GetClientAsync(server, settings, target.Email, token,
                    suppressIdentifierBearingRetryLogs: true);
                if (!detail.Success || !Matches(detail.Obj, target.Email, target.Uuid, target.TotalGB, target.ExpiryTime))
                {
                    logger.LogWarning("Renewal traffic reset withheld: current account target not verified.");
                    return false;
                }

                var outcome = attempt == 0
                    ? await ApiServicev3.ResetClientTrafficAsync(server, settings, target.Email, token,
                        XuiV3RequestRetryMode.NoAutomaticRetry)
                    : await ApiServicev3.UpdateClientTrafficAsync(server, settings, target.Email, 0, 0, token,
                        XuiV3RequestRetryMode.NoAutomaticRetry);
                if (outcome.Success)
                    return true;
            }
            logger.LogWarning("Renewal traffic reset rejected by panel.");
        }
        catch (Exception failure) when (!token.IsCancellationRequested)
        {
            logger.LogWarning("Renewal traffic reset unconfirmed. ErrorType={ErrorType}", failure.GetType().Name);
        }
        return false;
    }
}
