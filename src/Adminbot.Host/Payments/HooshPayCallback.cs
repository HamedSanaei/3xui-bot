using Adminbot.Application.Payments;
using Adminbot.Domain;
using Adminbot.Domain.Payments;
using Microsoft.EntityFrameworkCore;

/// <summary>Validates signed HooshPay IPNs against the stored invoice and fee contract in toman before settlement.</summary>
/// <param name="_userDbContextFactory">Factory for short-lived users.db contexts; local payment ids are global within this store.</param>
/// <param name="config">Host configuration providing private verification material; never log it.</param>
/// <param name="_hooshPaySettlementService">Applies verified wallet credits in toman or confirms a prior provisional receipt.</param>
/// <param name="_tenantOrderFulfiller">Idempotent delivery for the original paid tenant order; never infer a tenant from the sender.</param>
/// <param name="_logger">Structured diagnostic sink. Never log bodies, signatures, addresses or credentials.</param>
/// <remarks>Reconciles prior provisional credits, never credits a tenant customer wallet for an order and leaves delivery retries to the existing durable settlement workflow.</remarks>
internal sealed class HooshPayCallback(
    UserDbContextFactory _userDbContextFactory,
    IConfiguration config,
    HooshPaySettlementService _hooshPaySettlementService,
    ITenantGatewayOrderFulfiller _tenantOrderFulfiller,
    ILogger _logger) : IPaymentCallback<HooshPayEvidence>
{
    /// <summary>Serializes concurrent signals for the same HooshPay invoice across request scopes; durable receipts protect restarts.</summary>
    private static readonly AsyncKeyedGate HooshPayIpnLock = new();
    /// <summary>Private gateway verification settings from the host configuration, never included in response bodies.</summary>
    private readonly AppConfig _appConfig = config.Get<AppConfig>();

    /// <summary>Validates signed HooshPay IPNs against the stored invoice and fee contract in toman before settlement.</summary>
    /// <param name="signal">Untrusted HooshPay evidence from the shared gateway routes. Do not log raw fields.</param>
    /// <param name="cancellationToken">Request lifetime for reads and handoff. A disconnect does not reverse persisted effects.</param>
    /// <returns>Public response disposition and provider-compatible acknowledgment, not a delivery or wallet instruction.</returns>
    /// <remarks>Reconciles prior provisional credits without converting sales into wallet charges.
    /// A delayed unpaid notification cannot erase official confirmation. The original settlement and delivery
    /// workflows retain their receipt and retry responsibilities.</remarks>
    /// <exception cref="OperationCanceledException">The caller cancelled a cancellable read or gate acquisition.</exception>
    /// <example><code>var reply = await handler.HandleAsync(signal, cancellationToken);</code></example>
    public async Task<CallbackReply> HandleAsync(HooshPayEvidence signal, CancellationToken cancellationToken)
    {
        var failure = SignedInvoiceVerifier.Verify<HooshPayIpn>(
            signal, _appConfig.HooshPayIpnSecretKey, "HooshPay", HooshPaySignature.Verify, out var ipn);
        if (failure != null)
            return failure;

        var body = signal.Body;
        var matchedPayment = await FindHooshPayPaymentAsync(ipn, cancellationToken);
        using var callbackLease = await HooshPayIpnLock.EnterAsync(matchedPayment?.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown", cancellationToken);
        var payment = await FindHooshPayPaymentAsync(ipn, cancellationToken);
        if (payment == null)
        {
            _logger.LogWarning("HooshPay IPN received for unknown invoice.");
            return new(CallbackDisposition.Unknown, new { message = "Payment was not found." });
        }

        PaymentVerificationResult hooshVerification;
        var paymentId = payment.Id;
        // Serialize signed IPN row mutations with concurrent provisional/official wallet settlement on the same invoice id.
        using (await HooshPaySettlementService.EnterPaymentGateAsync(paymentId, cancellationToken))
        {
            var updateStore = new UserWorkflowStore(_userDbContextFactory);
            payment = await updateStore.ReadAsync(async db => await db.HooshPayPaymentInfos.SingleAsync(x => x.Id == paymentId, cancellationToken));
            // Verify signed IPN identity, amount, and stored fee contract before mutating the local payment row.
            hooshVerification = HooshPayVerificationPolicy.VerifyEvidence(
                payment.OrderId,
                payment.InvoiceUid,
                payment.AmountToman,
                payment.FeeMode,
                payment.PayableAmountToman,
                payment.MerchantCreditToman,
                payment.FeeAmountToman,
                payment.FeePercent,
                providerSuccess: true,
                actualOrderId: ipn.order_id,
                actualInvoiceUid: ipn.invoice,
                actualAmountToman: ipn.amount,
                actualFeeMode: ipn.fee_mode,
                actualPayableAmountToman: ipn.payable_amount,
                actualMerchantCreditToman: ipn.merchant_credit,
                actualFeeAmountToman: ipn.fee_amount,
                actualFeePercent: payment.FeePercent,
                actualStatus: ipn.status);
            if (!hooshVerification.IsVerified && HooshPayStatuses.IsPaid(payment.PaymentStatus))
            {
                // Webhook arrival order is not a provider status sequence.
                _logger.LogDebug("HooshPay ignored a late non-paying event. PaymentId={PaymentId}", paymentId);
            }
            else if (!hooshVerification.IsVerified &&
                !string.Equals(hooshVerification.ErrorCode, "provider_not_paid", StringComparison.Ordinal))
            {
                payment.ErrorCode = hooshVerification.ErrorCode;
                payment.ErrorMessage = hooshVerification.ErrorCode;
                payment.UpdatedAtUtc = DateTime.UtcNow;
                await updateStore.SaveAsync(cancellationToken);
            }
            else
            {
                payment.Apply(ipn);
                payment.RawIpnJson = body;
                await updateStore.SaveAsync(cancellationToken);
            }
        }

        if (!hooshVerification.IsVerified &&
            !string.Equals(hooshVerification.ErrorCode, "provider_not_paid", StringComparison.Ordinal))
        {
            _logger.LogCritical(
                "HooshPay IPN verification mismatch. paymentId={PaymentId}, orderId={OrderId}, errorCode={ErrorCode}, expectedAmount={ExpectedAmount}, actualAmount={ActualAmount}",
                payment.Id, payment.OrderId, hooshVerification.ErrorCode, payment.AmountToman, ipn.amount);
            return new(CallbackDisposition.Conflict, new { message = "HooshPay IPN mismatch.", error = hooshVerification.ErrorCode });
        }


        if (!hooshVerification.IsVerified)
        {
            return new(CallbackDisposition.Received, new
            {
                message = "IPN accepted.",
                status = ipn.status,
                orderId = payment.OrderId
            });
        }

        // Tenant orders create accounts and credit owners; wallet charges only add user balance.
        var target = PaymentRoutingPolicy.ResolveSettlementTarget(payment.PaymentPurpose, payment.TenantBotOrderId.HasValue);
        if (target == PaymentSettlementTarget.Rejected)
        {
            _logger.LogCritical(
                "HooshPay IPN purpose/order linkage rejected. paymentId={PaymentId}, orderId={OrderId}, purpose={Purpose}",
                payment.Id, payment.OrderId, payment.PaymentPurpose);
            return new(CallbackDisposition.Conflict, new { message = "HooshPay payment purpose mismatch.", error = "payment_purpose_mismatch" });
        }

        var isTenantOrder = target == PaymentSettlementTarget.TenantDirectOrder;
        var provisionalReconciled = !isTenantOrder && await _hooshPaySettlementService
            .RecordProviderConfirmationAfterProvisionalAsync(payment, "ipn", cancellationToken);
        var settlement = isTenantOrder
            ? await _tenantOrderFulfiller.ApplyPaidTenantOrderAsync(
                payment,
                "ipn",
                cancellationToken)
            : await _hooshPaySettlementService.ApplyFinishedPaymentAsync(
                payment,
                "ipn",
                cancellationToken: cancellationToken);
        _logger.LogDebug("HooshPay IPN accepted. PaymentId={PaymentId} Result={Result} ProvisionalConfirmed={ProvisionalConfirmed}",
            paymentId, settlement.Status, provisionalReconciled);
        return new(CallbackDisposition.Received, new
        {
            message = "IPN accepted.",
            status = ipn.status,
            settlement = settlement.Status.ToString(),
            orderId = payment.OrderId
        });
    }

    /// <summary>
    /// Finds the local HooshPay payment row for a webhook by order id or invoice uid.
    /// </summary>
    /// <param name="ipn">Verified HooshPay IPN payload.</param>
    /// <param name="cancellationToken">Cancellation token for the database lookup.</param>
    /// <returns>Matched payment row, or null when the callback cannot be matched.</returns>
    /// <remarks>Lookups own factory contexts and return detached data. Callback writes reload payment rows under invoice-specific gates; provider and Telegram calls remain outside write transactions.</remarks>
    /// <example><code>var candidate = await FindHooshPayPaymentAsync(ipn, cancellationToken);</code></example>
    private async Task<HooshPayPaymentInfo> FindHooshPayPaymentAsync(HooshPayIpn ipn, CancellationToken cancellationToken)
    {
        var _workflow = new UserWorkflowStore(_userDbContextFactory);
        if (!string.IsNullOrWhiteSpace(ipn.order_id))
        {
            var byOrderId = await _workflow.ReadAsync(async db => await db.HooshPayPaymentInfos
                .FirstOrDefaultAsync(p => p.OrderId == ipn.order_id, cancellationToken));
            if (byOrderId != null)
                return byOrderId;
        }

        if (!string.IsNullOrWhiteSpace(ipn.invoice))
        {
            var byInvoiceUid = await _workflow.ReadAsync(async db => await db.HooshPayPaymentInfos
                .FirstOrDefaultAsync(p => p.InvoiceUid == ipn.invoice, cancellationToken));
            if (byInvoiceUid != null)
                return byInvoiceUid;
        }

        return null;
    }
}
