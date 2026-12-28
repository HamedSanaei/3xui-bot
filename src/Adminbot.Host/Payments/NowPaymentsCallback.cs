using Adminbot.Application.Payments;
using Adminbot.Domain;
using Adminbot.Domain.Payments;
using Microsoft.EntityFrameworkCore;

/// <summary>Verifies signed NOWPayments evidence and compares the saved invoice, currency and quote before settlement.</summary>
/// <param name="_userDbContextFactory">Factory for short-lived users.db contexts; local payment ids are global within this store.</param>
/// <param name="config">Host configuration providing private verification material; never log it.</param>
/// <param name="_settlementService">Applies verified wallet receipts exactly once in the configured credit currency.</param>
/// <param name="_tenantOrderFulfiller">Idempotent delivery for the original paid tenant order; never infer a tenant from the sender.</param>
/// <param name="_logger">Structured diagnostic sink. Never log bodies, signatures, addresses or credentials.</param>
/// <remarks>The durable wallet receipt or original tenant order guards duplicate callbacks even after delivery errors. Network calls are outside the invoice save.</remarks>
internal sealed class NowPaymentsCallback(
    UserDbContextFactory _userDbContextFactory,
    IConfiguration config,
    NowPaymentsSettlementService _settlementService,
    ITenantGatewayOrderFulfiller _tenantOrderFulfiller,
    ILogger _logger) : IPaymentCallback<NowPaymentsEvidence>
{
    /// <summary>Serializes concurrent signals for the same NowPayments invoice across request scopes; durable receipts protect restarts.</summary>
    private static readonly AsyncKeyedGate IpnLock = new();
    /// <summary>Private gateway verification settings from the host configuration, never included in response bodies.</summary>
    private readonly AppConfig _appConfig = config.Get<AppConfig>();

    /// <summary>Verifies signed NOWPayments evidence and compares the saved invoice, currency and quote before settlement.</summary>
    /// <param name="signal">Untrusted NowPayments evidence from the shared gateway routes. Do not log raw fields.</param>
    /// <param name="cancellationToken">Request lifetime for reads and handoff. A disconnect does not reverse persisted effects.</param>
    /// <returns>Public response disposition and provider-compatible acknowledgment, not a delivery or wallet instruction.</returns>
    /// <remarks>A signature authenticates the sender, not the transfer amount. Require the original quote,
    /// both references and full crypto payment for tenant sales, exactly as for a manual inquiry. Late unpaid
    /// observations must not undo an accepted receipt. Wallet credit and delivery stay outside the invoice save.</remarks>
    /// <exception cref="OperationCanceledException">The caller cancelled a cancellable read or gate acquisition.</exception>
    /// <example><code>var reply = await handler.HandleAsync(signal, cancellationToken);</code></example>
    public async Task<CallbackReply> HandleAsync(NowPaymentsEvidence signal, CancellationToken cancellationToken)
    {
        var failure = SignedInvoiceVerifier.Verify<NowPaymentsIpn>(
            signal, _appConfig.IpnSecretKey, "NowPayments", NowPaymentsIpnSignature.Verify, out var ipn);
        if (failure != null)
            return failure;

        var body = signal.Body;
        var matchedPayment = await FindPaymentAsync(ipn, cancellationToken);
        using var callbackLease = await IpnLock.EnterAsync(matchedPayment?.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown", cancellationToken);
        var payment = await FindPaymentAsync(ipn, cancellationToken);
        if (payment == null)
        {
            _logger.LogWarning("NowPayments IPN received for unknown invoice.");
            return new(CallbackDisposition.Unknown, new { message = "Payment was not found." });
        }

        PaymentVerificationResult nowVerification;
        var paymentId = payment.Id;
        // Serialize IPN row mutations with concurrent partial/finished wallet settlement on the same invoice id.
        using (await NowPaymentsSettlementService.EnterPaymentGateAsync(paymentId, cancellationToken))
        {
            var updateStore = new UserWorkflowStore(_userDbContextFactory);
            payment = await updateStore.ReadAsync(async db => await db.SwapinoPaymentInfos.SingleAsync(x => x.Id == paymentId, cancellationToken));
            nowVerification = payment.VerifyNotification(ipn);
            // A stale pending event cannot regress a verified row or erase a durable partial wallet credit.
            if (!nowVerification.IsVerified && (payment.IsAddedToBalance || NowPaymentsStatuses.IsPaid(payment.PaymentStatus)))
            {
                _logger.LogDebug("NOWPayments ignored a late non-paying event. PaymentId={PaymentId}", paymentId);
            }
            else if (!nowVerification.IsVerified && nowVerification.ErrorCode != "provider_not_paid")
            {
                payment.ErrorCode = payment.ErrorMessage = nowVerification.ErrorCode;
                payment.UpdatedAtUtc = DateTime.UtcNow;
                await updateStore.SaveAsync(cancellationToken);
            }
            else
            {
                ApplyIpnToPayment(payment, ipn);
                payment.RawIpnJson = body;
                // A full event arriving after partial credit may not change its referral classification.
                if (payment.ErrorCode != "partial_settlement")
                    payment.ErrorCode = payment.ErrorMessage = null;
                await updateStore.SaveAsync(cancellationToken);
            }
        }

        if (!nowVerification.IsVerified &&
            !string.Equals(nowVerification.ErrorCode, "provider_not_paid", StringComparison.Ordinal))
        {
            _logger.LogCritical(
                "NOWPayments IPN verification mismatch. paymentId={PaymentId}, orderId={OrderId}, errorCode={ErrorCode}",
                payment.Id, payment.OrderId, nowVerification.ErrorCode);
            return new(CallbackDisposition.Conflict, new { message = "NOWPayments IPN mismatch.", error = nowVerification.ErrorCode });
        }

        if (!nowVerification.IsVerified)
        {
            return new(CallbackDisposition.Received, new
            {
                message = "IPN accepted.",
                status = ipn.payment_status,
                orderId = payment.OrderId
            });
        }

        var target = PaymentRoutingPolicy.ResolveSettlementTarget(
            payment.PaymentPurpose,
            payment.TenantBotOrderId.HasValue,
            allowBlankLegacyWalletCharge: false);
        if (target == PaymentSettlementTarget.Rejected)
        {
            _logger.LogCritical(
                "NOWPayments IPN purpose/order linkage rejected. paymentId={PaymentId}, orderId={OrderId}, purpose={Purpose}",
                payment.Id, payment.OrderId, payment.PaymentPurpose);
            return new(CallbackDisposition.Conflict, new { message = "NOWPayments payment purpose mismatch.", error = "payment_purpose_mismatch" });
        }

        var settlement = target == PaymentSettlementTarget.TenantDirectOrder
            ? await _tenantOrderFulfiller.ApplyPaidTenantOrderAsync(
                payment,
                "ipn",
                cancellationToken)
            : await _settlementService.ApplyFinishedPaymentAsync(
                payment,
                "ipn",
                cancellationToken: cancellationToken);
        _logger.LogDebug("NowPayments IPN accepted. PaymentId={PaymentId} Result={Result}",
            paymentId, settlement.Status);
        return new(CallbackDisposition.Received, new
        {
            message = "IPN accepted.",
            status = ipn.payment_status,
            settlement = settlement.Status.ToString(),
            orderId = payment.OrderId
        });
    }

    /// <summary>
    /// Finds the local NOWPayments payment row by order id, invoice id, payment id, or legacy JSON metadata.
    /// </summary>
    /// <param name="ipn">Verified NOWPayments IPN payload.</param>
    /// <param name="cancellationToken">Cancellation token for database lookup.</param>
    /// <returns>Matched payment row, or null when the callback cannot be matched.</returns>
    /// <remarks>Lookups own factory contexts and return detached data. Callback writes reload payment rows under invoice-specific gates; provider and Telegram calls remain outside write transactions.</remarks>
    /// <example><code>var candidate = await FindPaymentAsync(ipn, cancellationToken);</code></example>
    private async Task<SwapinoPaymentInfo> FindPaymentAsync(NowPaymentsIpn ipn, CancellationToken cancellationToken)
    {
        var _workflow = new UserWorkflowStore(_userDbContextFactory);
        if (!string.IsNullOrWhiteSpace(ipn.order_id))
        {
            var byOrderId = await _workflow.ReadAsync(async db => await db.SwapinoPaymentInfos
                .FirstOrDefaultAsync(p => p.OrderId == ipn.order_id, cancellationToken));
            if (byOrderId != null)
                return byOrderId;
        }

        if (!string.IsNullOrWhiteSpace(ipn.invoice_id))
        {
            var byInvoiceId = await _workflow.ReadAsync(async db => await db.SwapinoPaymentInfos
                .FirstOrDefaultAsync(p => p.InvoiceId == ipn.invoice_id, cancellationToken));
            if (byInvoiceId != null)
                return byInvoiceId;
        }

        if (!string.IsNullOrWhiteSpace(ipn.payment_id))
        {
            var byPaymentId = await _workflow.ReadAsync(async db => await db.SwapinoPaymentInfos
                .FirstOrDefaultAsync(p => p.PaymentId == ipn.payment_id, cancellationToken));
            if (byPaymentId != null)
                return byPaymentId;
        }

        var recentPayments = await _workflow.ReadAsync(async db => await db.SwapinoPaymentInfos
            .OrderByDescending(p => p.Id)
            .Take(200)
            .ToListAsync(cancellationToken));

        return recentPayments.FirstOrDefault(p =>
        {
            var data = p.GetNowPaymentsData();
            return (!string.IsNullOrWhiteSpace(ipn.payment_id) &&
                    string.Equals(data.PaymentId, ipn.payment_id, StringComparison.OrdinalIgnoreCase)) ||
                   (!string.IsNullOrWhiteSpace(ipn.invoice_id) &&
                    string.Equals(data.InvoiceId, ipn.invoice_id, StringComparison.OrdinalIgnoreCase)) ||
                   (!string.IsNullOrWhiteSpace(ipn.order_id) &&
                    string.Equals(data.OrderId, ipn.order_id, StringComparison.OrdinalIgnoreCase));
        });
    }

    /// <summary>
    /// Copies NOWPayments IPN fields into both the normalized columns and the legacy JSON payload on the payment row.
    /// </summary>
    /// <param name="payment">Local payment row to update.</param>
    /// <param name="ipn">Verified NOWPayments IPN payload.</param>
    /// <remarks>Only mutates a matched invoice. Keep the issued identifiers if a legacy wallet status
    /// omits optional references. The caller saves the result under the payment lease.</remarks>
    /// <example><code>ApplyIpnToPayment(payment, ipn);</code></example>
    private static void ApplyIpnToPayment(SwapinoPaymentInfo payment, NowPaymentsIpn ipn)
    {
        var data = payment.GetNowPaymentsData();
        data.Apply(ipn);
        data.InvoiceId ??= payment.InvoiceId;
        data.InvoiceUrl ??= payment.InvoiceUrl;
        data.OrderId ??= payment.OrderId;
        payment.SetNowPaymentsData(data);

        payment.IpnCallbackUrl ??= data.InvoiceUrl;
        payment.BaseAmount = data.PriceAmount == 0 ? payment.BaseAmount : data.PriceAmount;
        payment.OutcomeAmount = data.PayAmount == 0 ? payment.OutcomeAmount : data.PayAmount;
        payment.PaymentStatus = data.PaymentStatus ?? payment.PaymentStatus;
        payment.PaymentId = data.PaymentId ?? payment.PaymentId;
        payment.InvoiceId = data.InvoiceId ?? payment.InvoiceId;
        payment.InvoiceUrl = data.InvoiceUrl ?? payment.InvoiceUrl;
        payment.PayAddress = data.PayAddress ?? payment.PayAddress;
        payment.PayCurrency = data.PayCurrency ?? payment.PayCurrency;
        payment.PayinHash = data.PayinHash ?? payment.PayinHash;
        payment.PayoutHash = data.PayoutHash ?? payment.PayoutHash;
        payment.UpdatedAtUtc = DateTime.UtcNow;
    }
}
