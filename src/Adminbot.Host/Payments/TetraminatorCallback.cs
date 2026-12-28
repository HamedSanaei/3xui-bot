using Adminbot.Application.Payments;
using Adminbot.Domain;
using Adminbot.Domain.Payments;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;

/// <summary>Uses the stored order and authoritative inquiry to route verified toman amounts to the original beneficiary.</summary>
/// <param name="_userDbContextFactory">Factory for short-lived users.db contexts; local payment ids are global within this store.</param>
/// <param name="_tetraminator">Official client for read-only payment inquiry.</param>
/// <param name="_tetraminatorSettlementService">Applies a verified wallet credit once per local payment.</param>
/// <param name="_tenantOrderFulfiller">Idempotent delivery for the original paid tenant order; never infer a tenant from the sender.</param>
/// <param name="_logger">Structured diagnostic sink. Never log bodies, signatures, addresses or credentials.</param>
/// <remarks>Competing callbacks serialize by order. Invoice state is saved under the settlement gate before handing off to the idempotent wallet or tenant workflow.</remarks>
internal sealed class TetraminatorCallback(
    UserDbContextFactory _userDbContextFactory,
    Tetraminator _tetraminator,
    TetraminatorSettlementService _tetraminatorSettlementService,
    ITenantGatewayOrderFulfiller _tenantOrderFulfiller,
    ILogger _logger) : IPaymentCallback<TetraminatorTrigger>
{
    /// <summary>Serializes concurrent signals for the same Tetraminator invoice across request scopes; durable receipts protect restarts.</summary>
    private static readonly AsyncKeyedGate TetraminatorCallbackLock = new();

    /// <summary>Uses the stored order and authoritative inquiry to route verified toman amounts to the original beneficiary.</summary>
    /// <param name="signal">Untrusted Tetraminator evidence from the shared gateway routes. Do not log raw fields.</param>
    /// <param name="cancellationToken">Request lifetime for reads and handoff. A disconnect does not reverse persisted effects.</param>
    /// <returns>Public response disposition and provider-compatible acknowledgment, not a delivery or wallet instruction.</returns>
    /// <remarks>Competing callbacks serialize by order. Invoice state is saved under the settlement gate before handing off to the idempotent wallet or tenant workflow.</remarks>
    /// <exception cref="OperationCanceledException">The caller cancelled a cancellable read or gate acquisition.</exception>
    /// <example><code>var reply = await handler.HandleAsync(signal, cancellationToken);</code></example>
    public async Task<CallbackReply> HandleAsync(TetraminatorTrigger signal, CancellationToken cancellationToken)
    {
        var orderId = signal.OrderId;
        var legacyOrderId = signal.LegacyOrderId;
        var _workflow = new UserWorkflowStore(_userDbContextFactory);
        if (!TetraminatorCallbackLookup.TryResolveOrderId(orderId, legacyOrderId, out var resolvedOrderId, out var lookupError))
            return new(CallbackDisposition.Invalid, new { status = false, message = lookupError == "conflicting_order_id" ? "conflicting order_id parameters" : "order_id is required" });

        using var callbackLease = await TetraminatorCallbackLock.EnterAsync(resolvedOrderId, cancellationToken);

        var payment = await _workflow.ReadAsync(async db => await db.TetraminatorPaymentInfos.FirstOrDefaultAsync(
            x => x.OrderId == resolvedOrderId,
            cancellationToken));
        if (payment == null)
            return new(CallbackDisposition.Unknown, new { status = false, message = "payment not found" });

        var paymentId = payment.Id;
        var payId = payment.PayId;
        try
        {
            // Execute the read-only provider inquiry outside the per-payment write gate so network I/O never blocks settlement commits.
            var inquiry = await _tetraminator.InquiryAsync(payId, cancellationToken);
            bool verified;
            string errorCode;
            string providerStatus;
            long expectedAmount;
            PaymentSettlementTarget target;

            using (await TetraminatorSettlementService.EnterPaymentGateAsync(paymentId, cancellationToken))
            {
                var updateStore = new UserWorkflowStore(_userDbContextFactory);
                payment = await updateStore.ReadAsync(async db => await db.TetraminatorPaymentInfos.SingleAsync(x => x.Id == paymentId, cancellationToken));
                payment.CallbackReceived = true;
                payment.CallbackReceivedAtUtc ??= DateTime.UtcNow;
                payment.RawResponseJson = JsonConvert.SerializeObject(inquiry);
                payment.Apply(inquiry);
                verified = TetraminatorPaymentVerifier.IsVerifiedPaid(payment, inquiry, out errorCode);
                payment.ErrorCode = errorCode;
                payment.ErrorMessage = verified ? null : errorCode;
                providerStatus = payment.PaymentStatus;
                expectedAmount = payment.AmountToman;
                if (!verified)
                {
                    await updateStore.SaveAsync(cancellationToken);
                }
                else
                {
                    payment.PaymentStatus = TetraminatorStatuses.Paid;
                    payment.PaidAtUtc ??= DateTime.UtcNow;
                    await updateStore.SaveAsync(cancellationToken);
                }

                target = PaymentRoutingPolicy.ResolveSettlementTarget(payment.PaymentPurpose, payment.TenantBotOrderId.HasValue);
            }

            if (!verified)
            {
                if (string.Equals(errorCode, "provider_not_paid", StringComparison.Ordinal))
                    return new(CallbackDisposition.Pending, new { status = true, settled = false, providerStatus });

                _logger.LogCritical(
                    "Tetraminator callback verification mismatch. paymentId={PaymentId}, orderId={OrderId}, errorCode={ErrorCode}, expectedAmount={ExpectedAmount}, actualAmount={ActualAmount}",
                    payment.Id,
                    payment.OrderId,
                    errorCode,
                    expectedAmount,
                    inquiry?.Amount);
                return new(CallbackDisposition.Conflict, new { status = false, settled = false, error = errorCode });
            }

            if (target == PaymentSettlementTarget.Rejected)
            {
                _logger.LogCritical(
                    "Tetraminator callback purpose/order linkage rejected. paymentId={PaymentId}, orderId={OrderId}, purpose={Purpose}",
                    payment.Id, payment.OrderId, payment.PaymentPurpose);
                return new(CallbackDisposition.Conflict, new { status = false, settled = false, error = "payment_purpose_mismatch" });
            }

            var settlement = target == PaymentSettlementTarget.TenantDirectOrder
                ? await _tenantOrderFulfiller.ApplyPaidTenantOrderAsync(payment, "tetraminator-callback", cancellationToken)
                : await _tetraminatorSettlementService.ApplyOfficialPaymentAsync(payment, "callback", cancellationToken: cancellationToken);
            return new(CallbackDisposition.Received, new { status = true, settled = true, result = settlement.Status.ToString() });
        }
        catch (Exception ex) when (ex is TetraminatorApiException or HttpRequestException or OperationCanceledException)
        {
            using (await TetraminatorSettlementService.EnterPaymentGateAsync(paymentId, CancellationToken.None))
            {
                var errorStore = new UserWorkflowStore(_userDbContextFactory);
                payment = await errorStore.ReadAsync(async db => await db.TetraminatorPaymentInfos.SingleAsync(x => x.Id == paymentId, CancellationToken.None));
                payment.CallbackReceived = true;
                payment.CallbackReceivedAtUtc ??= DateTime.UtcNow;
                payment.ErrorCode = "provider_inquiry_failed";
                payment.ErrorMessage = "provider_inquiry_failed";
                payment.UpdatedAtUtc = DateTime.UtcNow;
                await errorStore.SaveAsync(CancellationToken.None);
            }
            _logger.LogWarning("Tetraminator callback inquiry failed. PaymentId={PaymentId} ErrorType={ErrorType}",
                paymentId, ex.GetType().Name);
            return new(CallbackDisposition.Unavailable, new { status = false, message = "provider inquiry unavailable" });
        }
    }
}
