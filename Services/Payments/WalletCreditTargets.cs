using Adminbot.Application.Wallets;

namespace Adminbot.Domain;

/// <summary>Maps the five active gateway models and legacy Zibal to the same immutable wallet evidence contract.</summary>
/// <remarks>Never infer a customer's wallet from a direct order, ambient bot, current price or a provider total including fees.</remarks>
internal static class WalletCreditTargets
{
    /// <summary>Projects the HooshPay stored AmountToman principal, not the payable total.</summary>
    /// <param name="row">Required persisted HooshPay invoice, previously located by its positive internal payment ID.</param>
    /// <returns>Detached evidence input with the original bot and beneficiary. The caller must still validate its purpose and authority.</returns>
    /// <remarks>Shared by live settlement and crash repair; no provider query, wallet effect or fee recomputation.</remarks>
    /// <example><code>var target = WalletCreditTargets.From(row);</code></example>
    internal static WalletCreditTarget From(HooshPayPaymentInfo row) =>
        new("hooshpay", row.Id, row.TelegramUserId, row.BotId, row.AmountToman, row.PaymentPurpose, row.TenantBotOrderId);

    /// <summary>Projects the NowPayments stored AmountToman principal, not the payable total.</summary>
    /// <param name="row">Required persisted NowPayments invoice, previously located by its positive internal payment ID.</param>
    /// <returns>Detached evidence input with the original bot and beneficiary. The caller must still validate its purpose and authority.</returns>
    /// <remarks>Shared by live settlement and crash repair; no provider query, wallet effect or fee recomputation.</remarks>
    /// <example><code>var target = WalletCreditTargets.From(row);</code></example>
    internal static WalletCreditTarget From(SwapinoPaymentInfo row) =>
        new("nowpayments", row.Id, row.TelegramUserId, row.BotId, row.AmountToman, row.PaymentPurpose, row.TenantBotOrderId);

    /// <summary>Projects the Tetraminator stored AmountToman principal, not the payable total.</summary>
    /// <param name="row">Required persisted Tetraminator invoice, previously located by its positive internal payment ID.</param>
    /// <returns>Detached evidence input with the original bot and beneficiary. The caller must still validate its purpose and authority.</returns>
    /// <remarks>Shared by live settlement and crash repair; no provider query, wallet effect or fee recomputation.</remarks>
    /// <example><code>var target = WalletCreditTargets.From(row);</code></example>
    internal static WalletCreditTarget From(TetraminatorPaymentInfo row) =>
        new("tetraminator", row.Id, row.TelegramUserId, row.BotId, row.AmountToman, row.PaymentPurpose, row.TenantBotOrderId);

    /// <summary>Projects the UniquePay stored BaseAmountToman principal, not the payable total.</summary>
    /// <param name="row">Required persisted UniquePay invoice, previously located by its positive internal payment ID.</param>
    /// <returns>Detached evidence input with the original bot and beneficiary. The caller must still validate its purpose and authority.</returns>
    /// <remarks>Shared by live settlement and crash repair; no provider query, wallet effect or fee recomputation.</remarks>
    /// <example><code>var target = WalletCreditTargets.From(row);</code></example>
    internal static WalletCreditTarget From(UniquePayPaymentInfo row) =>
        new("uniquepay", row.Id, row.TelegramUserId, row.BotId, row.BaseAmountToman, row.PaymentPurpose, row.TenantBotOrderId);

    /// <summary>Projects the Zibal historical rial amount in whole toman.</summary>
    /// <param name="row">Required persisted Zibal invoice, previously located by its positive internal payment ID.</param>
    /// <returns>Detached evidence input with the original bot and beneficiary. The caller must still validate its purpose and authority.</returns>
    /// <remarks>Legacy Zibal uses ten rial per toman and predates tenant orders.</remarks>
    /// <example><code>var target = WalletCreditTargets.From(row);</code></example>
    internal static WalletCreditTarget From(ZibalPaymentInfo row) =>
        new("zibal", row.Id, row.TelegramUserId, row.BotId, row.Amount / 10, "wallet_charge", null);

    /// <summary>Projects the AtlasPay stored BaseAmountToman principal, not the payable total.</summary>
    /// <param name="row">Required persisted AtlasPay invoice, previously located by its positive internal payment ID.</param>
    /// <returns>Detached evidence input with the original bot and beneficiary. The caller must still validate its purpose and authority.</returns>
    /// <remarks>Shared by live settlement and crash repair; no provider query, wallet effect or fee recomputation.</remarks>
    /// <example><code>var target = WalletCreditTargets.From(row);</code></example>
    internal static WalletCreditTarget From(AtlasPayPaymentInfo row) =>
        new("atlaspay", row.Id, row.TelegramUserId, row.BotId, row.BaseAmountToman, row.PaymentPurpose, row.TenantBotOrderId);
}
