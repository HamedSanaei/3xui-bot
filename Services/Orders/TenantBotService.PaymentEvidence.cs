using Adminbot.Domain;
using Adminbot.Services;
using Microsoft.EntityFrameworkCore;

/// <summary>Shared local paid-order proof used by reviewed purchases and receipt-only tenant renewals.</summary>
public partial class TenantBotService
{
    /// <summary>Minimal users.db projection; no external secrets, raw payloads or provider fees.</summary>
    /// <param name="Id">Provider table primary key, local to users.db.</param>
    /// <param name="Purpose">Original payment purpose, not the provider status.</param>
    /// <param name="BotId">Internal originating storefront id.</param>
    /// <param name="Buyer">Paying customer's numeric Telegram id, not the account owner.</param>
    /// <param name="Owner">Store owner's numeric Telegram id, nullable on unrelated wallet top-ups.</param>
    /// <param name="Amount">Original sale in whole toman before provider surcharges.</param>
    /// <param name="Paid">Provider confirmation timestamp in UTC, null for unconfirmed attempts.</param>
    /// <param name="Status">Provider-specific status requiring its own success classifier.</param>
    /// <param name="Held">True when manual delivery is required even after confirmation.</param>
    private sealed record GatewayProof(int Id, string Purpose, string BotId, long Buyer, long? Owner,
        long Amount, DateTime? Paid, string Status, bool Held)
    {
        /// <summary>Preserves reviewed purchase rules and pins the complete financial identity on renewals.</summary>
        /// <param name="order">Persisted order already matched by internal id in the provider table query.</param>
        /// <param name="linkedId">Order's reverse provider row id, mandatory for automatic renewal settlement.</param>
        /// <returns>True for an eligible link only. Always check the provider status separately.</returns>
        /// <remarks>No payment or credit; a mismatched receipt keeps the operation locked for review.</remarks>
        /// <example><code>if (!proof.Matches(order, order.HooshPayPaymentInfoId)) return false;</code></example>
        internal bool Matches(TenantBotOrder order, int? linkedId) =>
            Paid.HasValue && !Held && (order.OrderKind != TenantBotOrderKinds.Renew ||
            (Id == linkedId && Purpose == TenantBotPaymentPurposes.TenantOrder && BotId == order.TenantBotId &&
             Buyer == order.CustomerTelegramUserId && Owner == order.OwnerTelegramUserId &&
             Amount > 0 && Amount == order.SalePriceToman));
    }

    /// <summary>Reads immutable provider evidence before paid-order recovery, never initiating a provider call.</summary>
    /// <param name="order">Required original storefront order and its provider, customer and owner links.</param>
    /// <param name="cancellationToken">Cancels only local reads in users.db or credentials.db.</param>
    /// <returns>True for committed wallet proof, approved card receipt or a linked final provider payment.</returns>
    /// <remarks>Refunded wallet orders, unknown providers and incomplete renewal links fail closed. No wallet,
    /// order, notification or panel write occurs here. A later fulfillment must still enforce its own claim.</remarks>
    /// <example><code>if (!await HasDurablePaidTenantOrderEvidenceAsync(order, token)) return;</code></example>
    private async Task<bool> HasDurablePaidTenantOrderEvidenceAsync(
        TenantBotOrder order,
        CancellationToken cancellationToken)
    {
        if (order.PaymentProvider == "wallet")
            return await _serviceProvider.GetRequiredService<TenantCustomerWalletFunding>().ReadPaidEvidenceAsync(order, cancellationToken) != null;
        if (!order.PaidAtUtc.HasValue)
            return false;

        if (string.Equals(order.PaymentProvider, "tenant_card", StringComparison.OrdinalIgnoreCase))
            return await _workflow.ReadAsync(async db => await db.TenantManualPaymentReceipts.AsNoTracking().AnyAsync(x =>
                x.TenantBotOrderId == order.Id && x.Status == TenantManualPaymentReceiptStatuses.Approved &&
                x.ApprovedAtUtc != null && x.FinalConfirmedAtUtc != null &&
                (order.OrderKind != TenantBotOrderKinds.Renew ||
                 (x.TenantBotId == order.TenantBotId && x.OrderId == order.OrderId &&
                  x.OwnerTelegramUserId == order.OwnerTelegramUserId && x.CustomerTelegramUserId == order.CustomerTelegramUserId &&
                  x.AmountToman == order.SalePriceToman)), cancellationToken));
        if (string.Equals(order.PaymentProvider, "hooshpay", StringComparison.OrdinalIgnoreCase))
        {
            var evidence = await _workflow.ReadAsync(async db => await db.HooshPayPaymentInfos.AsNoTracking()
                .Where(x => x.TenantBotOrderId == order.Id).Select(x => new GatewayProof(
                    x.Id, x.PaymentPurpose, x.BotId, x.TelegramUserId, x.TenantOwnerTelegramUserId, x.AmountToman,
                    x.PaidAtUtc, x.PaymentStatus, false))
                .SingleOrDefaultAsync(cancellationToken));
            return evidence != null && evidence.Matches(order, order.HooshPayPaymentInfoId) &&
                   HooshPayStatuses.IsPaid(evidence.Status);
        }
        if (string.Equals(order.PaymentProvider, "nowpayments", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(order.PaymentProvider, "swapino", StringComparison.OrdinalIgnoreCase))
        {
            var evidence = await _workflow.ReadAsync(async db => await db.SwapinoPaymentInfos.AsNoTracking()
                .Where(x => x.TenantBotOrderId == order.Id).Select(x => new GatewayProof(
                    x.Id, x.PaymentPurpose, x.BotId, x.TelegramUserId, x.TenantOwnerTelegramUserId, x.AmountToman,
                    x.PaidAtUtc, x.PaymentStatus, false))
                .SingleOrDefaultAsync(cancellationToken));
            return evidence != null && evidence.Matches(order, order.NowPaymentsPaymentInfoId) &&
                   NowPaymentsStatuses.IsPaid(evidence.Status);
        }
        if (string.Equals(order.PaymentProvider, "tetraminator", StringComparison.OrdinalIgnoreCase))
        {
            var evidence = await _workflow.ReadAsync(async db => await db.TetraminatorPaymentInfos.AsNoTracking()
                .Where(x => x.TenantBotOrderId == order.Id).Select(x => new GatewayProof(
                    x.Id, x.PaymentPurpose, x.BotId, x.TelegramUserId, x.TenantOwnerTelegramUserId, x.AmountToman,
                    x.PaidAtUtc, x.PaymentStatus, false))
                .SingleOrDefaultAsync(cancellationToken));
            return evidence != null && evidence.Matches(order, order.TetraminatorPaymentInfoId) &&
                   TetraminatorStatuses.IsPaid(evidence.Status);
        }
        if (string.Equals(order.PaymentProvider, "atlaspay", StringComparison.OrdinalIgnoreCase))
        {
            var evidence = await _workflow.ReadAsync(async db => await db.AtlasPayPaymentInfos.AsNoTracking()
                .Where(x => x.TenantBotOrderId == order.Id).Select(x => new GatewayProof(
                    x.Id, x.PaymentPurpose, x.BotId, x.TelegramUserId, x.TenantOwnerTelegramUserId, x.BaseAmountToman,
                    x.PaidAtUtc, x.ProviderStatus, x.RequiresManualDelivery))
                .SingleOrDefaultAsync(cancellationToken));
            return evidence != null && evidence.Matches(order, order.AtlasPayPaymentInfoId) &&
                   AtlasPayStatuses.IsSuccess(evidence.Status);
        }
        if (string.Equals(order.PaymentProvider, "uniquepay", StringComparison.OrdinalIgnoreCase))
        {
            var evidence = await _workflow.ReadAsync(async db => await db.UniquePayPaymentInfos.AsNoTracking()
                .Where(x => x.TenantBotOrderId == order.Id).Select(x => new GatewayProof(
                    x.Id, x.PaymentPurpose, x.BotId, x.TelegramUserId, x.TenantOwnerTelegramUserId, x.BaseAmountToman,
                    x.PaidAtUtc, x.PaymentStatus, false))
                .SingleOrDefaultAsync(cancellationToken));
            return evidence != null && evidence.Matches(order, order.UniquePayPaymentInfoId) &&
                   UniquePayStatuses.IsPaid(evidence.Status);
        }
        return false;
    }
}
