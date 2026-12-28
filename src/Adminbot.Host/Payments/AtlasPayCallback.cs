using Adminbot.Application.Payments;
using Adminbot.Domain;
using Adminbot.Domain.Payments;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using System.Text;

/// <summary>Records verified signed receipts and requests a fresh inquiry without granting delivery from callback fields.</summary>
/// <param name="_userDbContextFactory">Factory for short-lived users.db contexts; local payment ids are global within this store.</param>
/// <param name="config">Host configuration providing private verification material; never log it.</param>
/// <param name="_atlasPayReconciliation">Bounded in-process fast path for already persisted receipts.</param>
/// <param name="_logger">Structured diagnostic sink. Never log bodies, signatures, addresses or credentials.</param>
/// <remarks>Exact provider order, merchant reference and toman total must match. A full wake-up queue leaves the durable receipt recoverable by the polling coordinator.</remarks>
internal sealed class AtlasPayCallback(
    UserDbContextFactory _userDbContextFactory,
    IConfiguration config,
    AtlasPayReconciliationHostedService _atlasPayReconciliation,
    ILogger _logger) : IPaymentCallback<AtlasPayEvidence>
{
    /// <summary>Private gateway verification settings from the host configuration, never included in response bodies.</summary>
    private readonly AppConfig _appConfig = config.Get<AppConfig>();

    /// <summary>Records verified signed receipts and requests a fresh inquiry without granting delivery from callback fields.</summary>
    /// <param name="signal">Untrusted AtlasPay evidence from the shared gateway routes. Do not log raw fields.</param>
    /// <param name="cancellationToken">Request lifetime for reads and handoff. A disconnect does not reverse persisted effects.</param>
    /// <returns>Public response disposition and provider-compatible acknowledgment, not a delivery or wallet instruction.</returns>
    /// <remarks>Exact provider order, merchant reference and toman total must match. A full wake-up queue leaves the durable receipt recoverable by the polling coordinator.</remarks>
    /// <exception cref="OperationCanceledException">The caller cancelled a cancellable read or gate acquisition.</exception>
    /// <example><code>var reply = await handler.HandleAsync(signal, cancellationToken);</code></example>
    public async Task<CallbackReply> HandleAsync(AtlasPayEvidence signal, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_appConfig?.AtlasPayWebhookSecret))
        {
            _logger.LogWarning("AtlasPay webhook received while webhook verification is not configured.");
            return new(CallbackDisposition.Unavailable, new { status = false, message = "webhook not configured" });
        }

        var rawBody = signal.Bytes.ToArray();
        var signature = signal.Signature;
        if (!AtlasPayWebhookSignature.Verify(rawBody, signature, _appConfig.AtlasPayWebhookSecret))
        {
            // Do not record the header, body, secret or untrusted order id; header presence narrows proxy versus HMAC investigations.
            _logger.LogWarning(
                "Rejected AtlasPay webhook with an invalid signature. SignatureHeaderPresent={SignatureHeaderPresent}",
                !string.IsNullOrWhiteSpace(signature));
            return new(CallbackDisposition.Unauthenticated, new { status = false, message = "invalid signature" });
        }

        AtlasPayWebhookPayload payload;
        try { payload = JsonConvert.DeserializeObject<AtlasPayWebhookPayload>(Encoding.UTF8.GetString(rawBody)); }
        catch (JsonException)
        {
            return new(CallbackDisposition.Invalid, new { status = false, message = "invalid payload" });
        }
        if (payload == null || !payload.IsStructurallyValid())
            return new(CallbackDisposition.Invalid, new { status = false, message = "invalid payload" });

        await using var db = _userDbContextFactory.CreateDbContext();
        var payment = await db.AtlasPayPaymentInfos
            .FirstOrDefaultAsync(x => x.ProviderOrderId == payload.OrderId, cancellationToken);
        if (payment == null)
            return new(CallbackDisposition.Unknown, new { status = false, message = "payment not found" });

        if (!AtlasPayWebhookPolicy.MatchesSavedOrder(
                payment.ProviderOrderId,
                payment.MerchantOrderRef,
                payment.TotalAmountToman,
                payload.OrderId,
                payload.MerchantOrderRef,
                payload.TotalAmountToman))
        {
            _logger.LogCritical(
                "AtlasPay webhook identity mismatch. paymentId={PaymentId}, providerOrderId={ProviderOrderId}",
                payment.Id, payload.OrderId);
            return new(CallbackDisposition.Conflict, new { status = false, message = "payment identity mismatch" });
        }

        // Persist the authenticated event before acknowledging it. AtlasPay does not retry failed webhook delivery,
        // so this durable marker is the recovery source if the in-memory wake-up queue is lost or the process restarts.
        var receivedAtUtc = DateTime.UtcNow;
        payment.WebhookEvent = payload.Event;
        payment.WebhookReceivedAtUtc = receivedAtUtc;
        payment.WebhookProviderTimestampUtc = payload.Timestamp.UtcDateTime;
        payment.UpdatedAtUtc = receivedAtUtc;

        if (payment.IsAddedToBalance &&
            !payment.IsProvisionallyApproved &&
            string.Equals(payment.SettlementState, AtlasPaySettlementStates.Settled, StringComparison.Ordinal))
        {
            payment.WebhookProcessedAtUtc = receivedAtUtc;
            await db.SaveChangesAsync(cancellationToken);
            return new(CallbackDisposition.Received, new { status = true, accepted = true, queued = false, alreadySettled = true });
        }

        await db.SaveChangesAsync(cancellationToken);

        var queued = _atlasPayReconciliation.TryQueueWebhookTrigger(payment.Id);
        if (!queued)
        {
            _logger.LogWarning(
                "AtlasPay webhook wake-up queue is full; the durable webhook receipt will be recovered from users.db. paymentId={PaymentId}",
                payment.Id);
        }

        return new(CallbackDisposition.Received, new { status = true, accepted = true, queued, durableRecovery = true });
    }
}
