using Adminbot.Domain;
using Adminbot.Domain.Payments;
using Newtonsoft.Json;

/// <summary>Records authenticated invoice inquiries without racing a webhook's settlement marker.</summary>
/// <remarks>
/// The caller first authenticates the actor and selects a bot-scoped invoice. The local users.db payment id
/// is globally unique within its provider. Use the same lease as that provider's callback, reload after waiting,
/// and release before entering settlement, which takes its own lease. No transaction spans a provider request.
/// These observations never create invoices, approve provisional credit, issue accounts or move money.
/// </remarks>
internal static class InvoiceObservationStore
{
    /// <summary>Matches a Tetraminator inquiry to the original pay id and exact whole-toman charge.</summary>
    /// <param name="store">Handler-local users.db workflow without unsaved edits to this invoice.</param>
    /// <param name="payment">Existing authorized wallet or direct-order row, refreshed in place.</param>
    /// <param name="inquiry">Official read-only response, never Telegram input or a callback payload.</param>
    /// <param name="token">Cancellation while waiting for the payment lease or saving the observation.</param>
    /// <returns>The current proof, not a cached paid flag; only a verified result permits settlement.</returns>
    /// <remarks>Failed verification records a bounded diagnostic but cannot downgrade a previously paid row.</remarks>
    /// <example><code>var proof = await store.RecordTetraminatorAsync(payment, inquiry, token);</code></example>
    /// <exception cref="OperationCanceledException">The caller cancelled the wait or database operation.</exception>
    internal static async Task<PaymentVerificationResult> RecordTetraminatorAsync(
        this UserWorkflowStore store, TetraminatorPaymentInfo payment, TetraminatorInquiryResponse inquiry, CancellationToken token)
    {
        using var lease = await TetraminatorSettlementService.EnterPaymentGateAsync(payment.Id, token);
        await store.ReloadAsync(payment, token);
        var proof = payment.Apply(inquiry);
        if (proof.IsVerified || (proof.ErrorCode == "provider_not_paid" && !payment.PaidAtUtc.HasValue))
            payment.RawResponseJson = JsonConvert.SerializeObject(inquiry);
        await store.SaveAsync(token);
        return proof;
    }

    /// <summary>Verifies the HooshPay tenant invoice against a fresh copy of its issued UID and price.</summary>
    /// <param name="store">Store scoped to this authenticated tenant or operator interaction.</param>
    /// <param name="payment">Existing linked tenant payment in users.db, never a customer-provided id.</param>
    /// <param name="response">Untrusted verification result for that UID and its original toman fee agreement.</param>
    /// <param name="token">Cancellation for the invoice lease and short database operations.</param>
    /// <returns>A verified, pending or rejected observation. Only a matching paid response authorizes delivery.</returns>
    /// <remarks>Does not consume a retry authorization. A later order check independently binds buyer and store.</remarks>
    /// <example><code>var proof = await store.RecordHooshPayAsync(payment, verify, token);</code></example>
    /// <exception cref="OperationCanceledException">The handler cancelled observation persistence.</exception>
    internal static async Task<PaymentVerificationResult> RecordHooshPayAsync(
        this UserWorkflowStore store, HooshPayPaymentInfo payment, HooshPayVerifyResponse response, CancellationToken token)
    {
        using var lease = await HooshPaySettlementService.EnterPaymentGateAsync(payment.Id, token);
        await store.ReloadAsync(payment, token);
        var proof = payment.ObserveVerification(response);
        if (proof.IsVerified)
            payment.RawResponseJson = JsonConvert.SerializeObject(response);
        await store.SaveAsync(token);
        return proof;
    }

    /// <summary>Serializes the two-read HooshPay status check with wallet settlement and signed callbacks.</summary>
    /// <param name="store">The current Telegram handler's workflow, with no unsaved invoice edits.</param>
    /// <param name="gateway">Configured HooshPay adapter for the issued invoice, not a caller-selected URL.</param>
    /// <param name="payment">Authorized users.db invoice. Its original UID must survive the wait unchanged.</param>
    /// <param name="token">Cancellation of the lease, official GET and verification, and local persistence.</param>
    /// <returns>The official proof. An unavailable or mismatched reply cannot authorize provisional approval.</returns>
    /// <remarks>No Telegram I/O or settlement takes place while this invoice lease is held.</remarks>
    /// <example><code>var proof = await store.CheckHooshPayAsync(gateway, payment, token);</code></example>
    /// <exception cref="OperationCanceledException">The caller cancelled the wait, provider lookup or local save.</exception>
    internal static async Task<PaymentVerificationResult> CheckHooshPayAsync(
        this UserWorkflowStore store, HooshPay gateway, HooshPayPaymentInfo payment, CancellationToken token)
    {
        var uid = payment.InvoiceUid;
        using var lease = await HooshPaySettlementService.EnterPaymentGateAsync(payment.Id, token);
        await store.ReloadAsync(payment, token);
        if (payment.InvoiceUid != uid) return PaymentVerificationResult.Rejected("provider_invoice_mismatch");
        var proof = await gateway.CheckIssuedInvoiceAsync(payment, token);
        if (proof.IsVerified || proof.ErrorCode == "provider_not_paid")
            await store.SaveAsync(token);
        return proof;
    }

    /// <summary>Publishes a crypto wallet observation under the same lease as NOWPayments IPNs and credits.</summary>
    /// <param name="store">Current scoped users.db workflow. Unsaved invoice edits are not allowed.</param>
    /// <param name="payment">Buyer- or administrator-authorized local wallet row to reload in place.</param>
    /// <param name="response">Untrusted status read for the issued crypto payment, not Telegram callback data.</param>
    /// <param name="token">Cancels waiting for a competing writer or saving the local observation.</param>
    /// <returns>Fresh evidence for the caller. Only a verified transfer may enter full wallet settlement.</returns>
    /// <remarks>Never copies transaction details to a different sale, replaces the toman principal or infers
    /// a new quote. This does not authorize credit on partial transfers. Pending data arriving after a
    /// paid IPN cannot revive a partial-credit offer or erase a verified payment.</remarks>
    /// <example><code>var proof = await store.RecordCryptoWalletAsync(payment, status, token);</code></example>
    /// <exception cref="OperationCanceledException">The caller cancelled the payment wait or save.</exception>
    internal static async Task<PaymentVerificationResult> RecordCryptoWalletAsync(
        this UserWorkflowStore store, SwapinoPaymentInfo payment, NowPaymentsPaymentStatusResult response, CancellationToken token)
    {
        using var lease = await NowPaymentsSettlementService.EnterPaymentGateAsync(payment.Id, token);
        await store.ReloadAsync(payment, token);
        if (payment.TenantBotOrderId.HasValue || !PaymentPurposePolicy.CanSettleAsWalletCharge(payment.PaymentPurpose, false))
            return PaymentVerificationResult.Rejected("payment_purpose_mismatch");

        var data = payment.GetNowPaymentsData();
        var proof = payment.VerifyInquiry(data, response);
        if (!proof.IsVerified)
        {
            if (proof.ErrorCode != "provider_not_paid") return proof;
            if (payment.IsAddedToBalance || NowPaymentsStatuses.IsPaid(payment.PaymentStatus))
                return PaymentVerificationResult.Rejected("provider_observation_stale");
        }

        data.Apply(response);
        data.InvoiceId ??= payment.InvoiceId;
        data.InvoiceUrl ??= payment.InvoiceUrl;
        data.OrderId ??= payment.OrderId;
        payment.SetNowPaymentsData(data);
        if (data.PayAmount > 0) payment.OutcomeAmount = data.PayAmount;
        await store.SaveAsync(token);
        return proof;
    }
}
