using Adminbot.Domain;
using Adminbot.Services;
using Microsoft.EntityFrameworkCore;

/// <summary>Rechecks provider evidence under the order gate for live fulfillment and receipt-only recovery.</summary>
public partial class TenantBotService
{
    /// <summary>Minimal users.db projection; no external secrets, raw payloads or provider fees.</summary>
    /// <param name="Gateway">Provider table discriminator; numeric invoice ids overlap across different gateways.</param>
    /// <param name="Id">Provider table primary key, local to users.db.</param>
    /// <param name="Purpose">Original payment purpose, not the provider status.</param>
    /// <param name="BotId">Internal originating storefront id.</param>
    /// <param name="Buyer">Paying customer's numeric Telegram id, not the account owner.</param>
    /// <param name="Owner">Store owner's numeric Telegram id, nullable on unrelated wallet top-ups.</param>
    /// <param name="Amount">Original sale in whole toman before provider surcharges.</param>
    /// <param name="Paid">Provider confirmation timestamp in UTC, null for unconfirmed attempts.</param>
    /// <param name="Status">Provider-specific status requiring its own success classifier.</param>
    /// <param name="Held">True when manual delivery is required even after confirmation.</param>
    /// <param name="PublicOrderId">Merchant order id for the three providers using it; null for independent hashes.</param>
    private sealed record GatewayProof(PaymentGateway Gateway, int Id, string Purpose, string BotId, long Buyer, long? Owner,
        long Amount, DateTime? Paid, string Status, bool Held, string PublicOrderId)
    {
        /// <summary>Checks the local invoice assignment before provider inquiry and again under the order gate.</summary>
        /// <param name="order">Required purchase or renewal matched by the payment's forward users.db key.</param>
        /// <param name="linkedId">Reverse invoice id from the selected provider's column, never the remote provider id.</param>
        /// <returns>True if this buyer, owner, store, purpose, immutable sale and invoice belong to the same order.</returns>
        /// <remarks>Checks identity, not payment. AtlasPay merchant references and UniquePay hashes are not public order ids.</remarks>
        /// <example><code>proof.BelongsTo(order, order.HooshPayPaymentInfoId);</code></example>
        internal bool BelongsTo(TenantBotOrder order, int? linkedId)
        {
            if (Gateway is PaymentGateway.HooshPay or PaymentGateway.NowPayments or PaymentGateway.Tetraminator &&
                (string.IsNullOrWhiteSpace(order.OrderId) || !string.Equals(order.OrderId, PublicOrderId, StringComparison.Ordinal)))
                return false;

            return Id > 0 && Id == linkedId &&
                Adminbot.Domain.Payments.PaymentPurposePolicy.CanFulfillAsTenantDirectOrder(Purpose) &&
                !string.IsNullOrWhiteSpace(BotId) && BotId == order.TenantBotId &&
                Buyer > 0 && Buyer == order.CustomerTelegramUserId && Owner is > 0 && Owner == order.OwnerTelegramUserId &&
                Amount > 0 && Amount == order.SalePriceToman;
        }

        /// <summary>Checks official success after the order link has been proven, isolating provider-specific statuses.</summary>
        /// <param name="incoming">Verified gateway and users.db invoice id, or null for receipt-only recovery.</param>
        /// <returns>True only when this bound invoice represents authoritative funding for this order.</returns>
        /// <remarks>On the first HooshPay or NOWPayments callback the gate persists the paid timestamp with
        /// the order. Recovery requires the committed timestamp. No current catalog prices are consulted.</remarks>
        /// <example><code>proof.IsPaid((PaymentGateway.NowPayments, payment.Id));</code></example>
        internal bool IsPaid((PaymentGateway Gateway, int PaymentId)? incoming)
        {
            if (Held || (!Paid.HasValue && (incoming == null || Gateway is not (PaymentGateway.HooshPay or PaymentGateway.NowPayments))))
                return false;
            if (incoming is { } source && (source.Gateway != Gateway || source.PaymentId != Id))
                return false;

            return Gateway switch
            {
                PaymentGateway.HooshPay => HooshPayStatuses.IsPaid(Status),
                PaymentGateway.NowPayments => NowPaymentsStatuses.IsPaid(Status),
                PaymentGateway.Tetraminator => TetraminatorStatuses.IsPaid(Status),
                PaymentGateway.AtlasPay => AtlasPayStatuses.IsSuccess(Status),
                PaymentGateway.UniquePay => UniquePayStatuses.IsPaid(Status),
                _ => false
            };
        }
    }

    /// <summary>Checks local payment evidence before touching the order, balances or XUI. No provider calls.</summary>
    /// <param name="order">Required original storefront order and its provider, customer and owner links.</param>
    /// <param name="cancellationToken">Cancels only local reads in users.db or credentials.db.</param>
    /// <param name="incoming">Optional typed provider and users.db row id checked just before entering the order gate.
    /// A new provider event cannot be replaced by a wallet or manual card approval while waiting for the gate.</param>
    /// <returns>True for committed wallet proof, approved card receipt or a linked final provider payment.</returns>
    /// <remarks>Refunded wallet orders, unknown providers and incomplete renewal links fail closed. No wallet,
    /// order, notification or panel write occurs here. A later fulfillment must still enforce its own claim.</remarks>
    /// <example><code>if (!await HasDurablePaidTenantOrderEvidenceAsync(order, token)) return;</code></example>
    private async Task<bool> HasDurablePaidTenantOrderEvidenceAsync(
        TenantBotOrder order,
        CancellationToken cancellationToken,
        (PaymentGateway Gateway, int PaymentId)? incoming = null)
    {
        if (incoming.HasValue && (order.OrderKind is not (TenantBotOrderKinds.Purchase or TenantBotOrderKinds.Renew) ||
            order.PaymentProvider == "wallet" || string.Equals(order.PaymentProvider, "tenant_card", StringComparison.OrdinalIgnoreCase)))
            return false;
        if (order.PaymentProvider == "wallet")
            return await _serviceProvider.GetRequiredService<TenantCustomerWalletFunding>().ReadPaidEvidenceAsync(order, cancellationToken) != null;
        if (!incoming.HasValue && !order.PaidAtUtc.HasValue)
            return false;

        if (string.Equals(order.PaymentProvider, "tenant_card", StringComparison.OrdinalIgnoreCase))
            return await _workflow.ReadAsync(async db => await db.TenantManualPaymentReceipts.AsNoTracking().AnyAsync(x =>
                x.TenantBotOrderId == order.Id && x.Status == TenantManualPaymentReceiptStatuses.Approved &&
                x.ApprovedAtUtc != null && x.FinalConfirmedAtUtc != null &&
                (order.OrderKind != TenantBotOrderKinds.Renew ||
                 (x.TenantBotId == order.TenantBotId && x.OrderId == order.OrderId &&
                  x.OwnerTelegramUserId == order.OwnerTelegramUserId && x.CustomerTelegramUserId == order.CustomerTelegramUserId &&
                  x.AmountToman == order.SalePriceToman)), cancellationToken));
        var proof = await ReadTenantGatewayProofAsync(order, cancellationToken);
        return proof?.IsPaid(incoming) == true;
    }

    /// <summary>Reads only the selected gateway's invoice from users.db, ignoring unrelated or superseded rows.</summary>
    /// <param name="order">Required scoped order with the stored sale and payment id, not a customer-supplied invoice.</param>
    /// <param name="cancellationToken">Cancels the single read; no wallet or provider changes are attempted.</param>
    /// <returns>Untracked minimal evidence for the exact bound order or null if unavailable. Not proof of payment by itself.</returns>
    /// <remarks>Match both directions of the local relation. A stale button must not query another customer's
    /// invoice or display its URL. Reload evidence again inside the order gate before fulfillment.</remarks>
    /// <example><code>var link = await ReadTenantGatewayProofAsync(order, token);</code></example>
    /// <exception cref="OperationCanceledException">Cancellation interrupts the database read.</exception>
    private async Task<GatewayProof> ReadTenantGatewayProofAsync(TenantBotOrder order, CancellationToken cancellationToken)
    {
        if (order.OrderKind is not (TenantBotOrderKinds.Purchase or TenantBotOrderKinds.Renew))
            return null;
        if (string.Equals(order.PaymentProvider, "hooshpay", StringComparison.OrdinalIgnoreCase))
        {
            var evidence = await _workflow.ReadAsync(async db => await db.HooshPayPaymentInfos.AsNoTracking()
                .Where(x => x.Id == order.HooshPayPaymentInfoId && x.TenantBotOrderId == order.Id &&
                    (string.IsNullOrEmpty(order.HooshPayInvoiceUid) || x.InvoiceUid == order.HooshPayInvoiceUid)).Select(x => new GatewayProof(
                    PaymentGateway.HooshPay, x.Id, x.PaymentPurpose, x.BotId, x.TelegramUserId, x.TenantOwnerTelegramUserId, x.AmountToman,
                    x.PaidAtUtc, x.PaymentStatus, false, x.OrderId))
                .SingleOrDefaultAsync(cancellationToken));
            return evidence?.BelongsTo(order, order.HooshPayPaymentInfoId) == true ? evidence : null;
        }
        if (string.Equals(order.PaymentProvider, "nowpayments", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(order.PaymentProvider, "swapino", StringComparison.OrdinalIgnoreCase))
        {
            var evidence = await _workflow.ReadAsync(async db => await db.SwapinoPaymentInfos.AsNoTracking()
                .Where(x => x.Id == order.NowPaymentsPaymentInfoId && x.TenantBotOrderId == order.Id).Select(x => new GatewayProof(
                    PaymentGateway.NowPayments, x.Id, x.PaymentPurpose, x.BotId, x.TelegramUserId, x.TenantOwnerTelegramUserId, x.AmountToman,
                    x.PaidAtUtc, x.PaymentStatus, false, x.OrderId))
                .SingleOrDefaultAsync(cancellationToken));
            return evidence?.BelongsTo(order, order.NowPaymentsPaymentInfoId) == true ? evidence : null;
        }
        if (string.Equals(order.PaymentProvider, "tetraminator", StringComparison.OrdinalIgnoreCase))
        {
            var evidence = await _workflow.ReadAsync(async db => await db.TetraminatorPaymentInfos.AsNoTracking()
                .Where(x => x.Id == order.TetraminatorPaymentInfoId && x.TenantBotOrderId == order.Id).Select(x => new GatewayProof(
                    PaymentGateway.Tetraminator, x.Id, x.PaymentPurpose, x.BotId, x.TelegramUserId, x.TenantOwnerTelegramUserId, x.AmountToman,
                    x.PaidAtUtc, x.PaymentStatus, false, x.OrderId))
                .SingleOrDefaultAsync(cancellationToken));
            return evidence?.BelongsTo(order, order.TetraminatorPaymentInfoId) == true ? evidence : null;
        }
        if (string.Equals(order.PaymentProvider, "atlaspay", StringComparison.OrdinalIgnoreCase))
        {
            var evidence = await _workflow.ReadAsync(async db => await db.AtlasPayPaymentInfos.AsNoTracking()
                .Where(x => x.Id == order.AtlasPayPaymentInfoId && x.TenantBotOrderId == order.Id).Select(x => new GatewayProof(
                    PaymentGateway.AtlasPay, x.Id, x.PaymentPurpose, x.BotId, x.TelegramUserId, x.TenantOwnerTelegramUserId, x.BaseAmountToman,
                    x.PaidAtUtc, x.ProviderStatus, x.RequiresManualDelivery, null))
                .SingleOrDefaultAsync(cancellationToken));
            return evidence?.BelongsTo(order, order.AtlasPayPaymentInfoId) == true ? evidence : null;
        }
        if (string.Equals(order.PaymentProvider, "uniquepay", StringComparison.OrdinalIgnoreCase))
        {
            var evidence = await _workflow.ReadAsync(async db => await db.UniquePayPaymentInfos.AsNoTracking()
                .Where(x => x.Id == order.UniquePayPaymentInfoId && x.TenantBotOrderId == order.Id).Select(x => new GatewayProof(
                    PaymentGateway.UniquePay, x.Id, x.PaymentPurpose, x.BotId, x.TelegramUserId, x.TenantOwnerTelegramUserId, x.BaseAmountToman,
                    x.PaidAtUtc, x.PaymentStatus, false, null))
                .SingleOrDefaultAsync(cancellationToken));
            return evidence?.BelongsTo(order, order.UniquePayPaymentInfoId) == true ? evidence : null;
        }
        return null;
    }
}
