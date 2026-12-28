namespace Adminbot.Persistence.PostgreSql.Rows;

/// <summary>AtlasPay attempt. Keep merchant and provider references distinct; creation and settlement have independent claims.</summary>
/// <remarks>Storage only: users.db/AtlasPayPaymentInfos to app.atlas_pay_payments. Keep this row inside Persistence.</remarks>
internal sealed class AtlasPayPaymentInfoRow
{
    /// <summary>Local identity in atlas_pay_payments; preserve assigned values and the original sequence high-water mark.</summary>
    public int Id { get; set; }
    /// <summary>Merchant order ref from AtlasPayPaymentInfos.MerchantOrderRef.</summary>
    public required string MerchantOrderRef { get; set; }
    /// <summary>Provider order id from AtlasPayPaymentInfos.ProviderOrderId.</summary>
    public int? ProviderOrderId { get; set; }
    /// <summary>Tracking code from AtlasPayPaymentInfos.TrackingCode.</summary>
    public string? TrackingCode { get; set; }
    /// <summary>Customer start link preserved verbatim; keep out of diagnostics.</summary>
    public string? CustomerStartLink { get; set; }
    /// <summary>Card number masked preserved verbatim; keep out of diagnostics.</summary>
    public string? CardNumberMasked { get; set; }
    /// <summary>Base amount in whole Iranian toman; preserve the recorded sign.</summary>
    public long BaseAmountToman { get; set; }
    /// <summary>Total amount in whole Iranian toman; preserve the recorded sign.</summary>
    public long? TotalAmountToman { get; set; }
    /// <summary>Actual received amount in whole Iranian toman; preserve the recorded sign.</summary>
    public long? ActualReceivedAmountToman { get; set; }
    /// <summary>Provider status from AtlasPayPaymentInfos.ProviderStatus.</summary>
    public string? ProviderStatus { get; set; }
    /// <summary>Requires manual delivery from AtlasPayPaymentInfos.RequiresManualDelivery.</summary>
    public bool RequiresManualDelivery { get; set; }
    /// <summary>Numeric Telegram user identity; bot and store permissions require separate checks.</summary>
    public long TelegramUserId { get; set; }
    /// <summary>Signed Telegram chat ID; a destination, not proof of ownership.</summary>
    public long ChatId { get; set; }
    /// <summary>Tel msg id from AtlasPayPaymentInfos.TelMsgId.</summary>
    public int? TelMsgId { get; set; }
    /// <summary>Internal routing key of the originating bot, not the Telegram bot number.</summary>
    public string? BotId { get; set; }
    /// <summary>Bot username from AtlasPayPaymentInfos.BotUsername.</summary>
    public string? BotUsername { get; set; }
    /// <summary>Distinguishes an independent wallet charge from a storefront order.</summary>
    public string? PaymentPurpose { get; set; }
    /// <summary>Local integer key of the tenant order, not the public reference.</summary>
    public int? TenantBotOrderId { get; set; }
    /// <summary>Tenant owner telegram user id from AtlasPayPaymentInfos.TenantOwnerTelegramUserId.</summary>
    public long? TenantOwnerTelegramUserId { get; set; }
    /// <summary>Persisted attempt classification. Ambiguity never permits another provider create.</summary>
    public required string CreationState { get; set; }
    /// <summary>Creation attempt count from AtlasPayPaymentInfos.CreationAttemptCount.</summary>
    public int CreationAttemptCount { get; set; }
    /// <summary>Creation attempted at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? CreationAttemptedAtUtc { get; set; }
    /// <summary>Creation resolved at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? CreationResolvedAtUtc { get; set; }
    /// <summary>Creation error code from AtlasPayPaymentInfos.CreationErrorCode.</summary>
    public string? CreationErrorCode { get; set; }
    /// <summary>Last inquiry at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? LastInquiryAtUtc { get; set; }
    /// <summary>Next inquiry at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? NextInquiryAtUtc { get; set; }
    /// <summary>Inquiry attempt count from AtlasPayPaymentInfos.InquiryAttemptCount.</summary>
    public int InquiryAttemptCount { get; set; }
    /// <summary>Paid at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? PaidAtUtc { get; set; }
    /// <summary>Settled at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? SettledAtUtc { get; set; }
    /// <summary>Persisted settlement marker. Delivery status cannot authorize another credit.</summary>
    public bool IsAddedToBalance { get; set; }
    /// <summary>Settlement state from AtlasPayPaymentInfos.SettlementState.</summary>
    public required string SettlementState { get; set; }
    /// <summary>Settlement attempt id from AtlasPayPaymentInfos.SettlementAttemptId.</summary>
    public string? SettlementAttemptId { get; set; }
    /// <summary>Settlement started at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? SettlementStartedAtUtc { get; set; }
    /// <summary>Balance before in whole Iranian toman; preserve the recorded sign.</summary>
    public long? BalanceBefore { get; set; }
    /// <summary>Balance after in whole Iranian toman; preserve the recorded sign.</summary>
    public long? BalanceAfter { get; set; }
    /// <summary>Error code from AtlasPayPaymentInfos.ErrorCode.</summary>
    public string? ErrorCode { get; set; }
    /// <summary>Error message preserved verbatim; keep out of diagnostics.</summary>
    public string? ErrorMessage { get; set; }
    /// <summary>Last error logged at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? LastErrorLoggedAtUtc { get; set; }
    /// <summary>Success logged at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? SuccessLoggedAtUtc { get; set; }
    /// <summary>Payment deadline at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? PaymentDeadlineAtUtc { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime UpdatedAtUtc { get; set; }
    /// <summary>Reconciliation exhausted at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ReconciliationExhaustedAtUtc { get; set; }
    /// <summary>Reconciliation state from AtlasPayPaymentInfos.ReconciliationState.</summary>
    public required string ReconciliationState { get; set; }
    /// <summary>Immutable wallet-charge origin type; historical rows default to owned. Tenant origin never grants owned referral rewards.</summary>
    public string? WalletOriginBotType { get; set; }
    /// <summary>Immutable numeric BotFather identity of a tenant-origin wallet invoice; null for legacy or owned rows.</summary>
    public long? WalletOriginTelegramBotId { get; set; }
    /// <summary>Is provisionally approved from AtlasPayPaymentInfos.IsProvisionallyApproved.</summary>
    public bool IsProvisionallyApproved { get; set; }
    /// <summary>Provider confirmed after provisional at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ProviderConfirmedAfterProvisionalAtUtc { get; set; }
    /// <summary>Provisional approved at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ProvisionalApprovedAtUtc { get; set; }
    /// <summary>Telegram user id of the configured super-admin who approved the provisional wallet credit.</summary>
    public long? ProvisionalApprovedByTelegramUserId { get; set; }
    /// <summary>Last authenticated AtlasPay webhook event name received for this provider order.</summary>
    public string? WebhookEvent { get; set; }
    /// <summary>Webhook processed at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? WebhookProcessedAtUtc { get; set; }
    /// <summary>Webhook provider timestamp as a UTC instant with exact .NET ticks.</summary>
    public DateTime? WebhookProviderTimestampUtc { get; set; }
    /// <summary>Webhook received at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? WebhookReceivedAtUtc { get; set; }
}

/// <summary>HooshPay invoice attempt. Gross payable, fee and merchant credit are independent amounts.</summary>
/// <remarks>Storage only: users.db/HooshPayPaymentInfos to app.hoosh_pay_payments. Keep this row inside Persistence.</remarks>
internal sealed class HooshPayPaymentInfoRow
{
    /// <summary>Local identity in hoosh_pay_payments; preserve assigned values and the original sequence high-water mark.</summary>
    public int Id { get; set; }
    /// <summary>Order id from HooshPayPaymentInfos.OrderId.</summary>
    public required string OrderId { get; set; }
    /// <summary>Invoice uid from HooshPayPaymentInfos.InvoiceUid.</summary>
    public string? InvoiceUid { get; set; }
    /// <summary>Payment url preserved verbatim; keep out of diagnostics.</summary>
    public string? PaymentUrl { get; set; }
    /// <summary>Amount in whole Iranian toman; preserve the recorded sign.</summary>
    public long AmountToman { get; set; }
    /// <summary>Payable amount in whole Iranian toman; preserve the recorded sign.</summary>
    public long PayableAmountToman { get; set; }
    /// <summary>Merchant credit in whole Iranian toman; preserve the recorded sign.</summary>
    public long MerchantCreditToman { get; set; }
    /// <summary>Fee amount in whole Iranian toman; preserve the recorded sign.</summary>
    public long FeeAmountToman { get; set; }
    /// <summary>Fee percent from HooshPayPaymentInfos.FeePercent.</summary>
    public decimal FeePercent { get; set; }
    /// <summary>Fee mode from HooshPayPaymentInfos.FeeMode.</summary>
    public string? FeeMode { get; set; }
    /// <summary>Payment status from HooshPayPaymentInfos.PaymentStatus.</summary>
    public string? PaymentStatus { get; set; }
    /// <summary>Tracking code from HooshPayPaymentInfos.TrackingCode.</summary>
    public string? TrackingCode { get; set; }
    /// <summary>Raw request json preserved verbatim; keep out of diagnostics.</summary>
    public string? RawRequestJson { get; set; }
    /// <summary>Raw response json preserved verbatim; keep out of diagnostics.</summary>
    public string? RawResponseJson { get; set; }
    /// <summary>Raw ipn json preserved verbatim; keep out of diagnostics.</summary>
    public string? RawIpnJson { get; set; }
    /// <summary>Ipn callback url preserved verbatim; keep out of diagnostics.</summary>
    public string? IpnCallbackUrl { get; set; }
    /// <summary>Return url preserved verbatim; keep out of diagnostics.</summary>
    public string? ReturnUrl { get; set; }
    /// <summary>Numeric Telegram user identity; bot and store permissions require separate checks.</summary>
    public long TelegramUserId { get; set; }
    /// <summary>Signed Telegram chat ID; a destination, not proof of ownership.</summary>
    public long ChatId { get; set; }
    /// <summary>Tel msg id from HooshPayPaymentInfos.TelMsgId.</summary>
    public long? TelMsgId { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? UpdatedAtUtc { get; set; }
    /// <summary>Paid at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? PaidAtUtc { get; set; }
    /// <summary>Settled at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? SettledAtUtc { get; set; }
    /// <summary>Persisted settlement marker. Delivery status cannot authorize another credit.</summary>
    public bool IsAddedToBalance { get; set; }
    /// <summary>Balance before in whole Iranian toman; preserve the recorded sign.</summary>
    public long? BalanceBefore { get; set; }
    /// <summary>Balance after in whole Iranian toman; preserve the recorded sign.</summary>
    public long? BalanceAfter { get; set; }
    /// <summary>Error code from HooshPayPaymentInfos.ErrorCode.</summary>
    public string? ErrorCode { get; set; }
    /// <summary>Error message preserved verbatim; keep out of diagnostics.</summary>
    public string? ErrorMessage { get; set; }
    /// <summary>Internal routing key of the originating bot, not the Telegram bot number.</summary>
    public string? BotId { get; set; }
    /// <summary>Bot username from HooshPayPaymentInfos.BotUsername.</summary>
    public string? BotUsername { get; set; }
    /// <summary>Distinguishes an independent wallet charge from a storefront order.</summary>
    public string? PaymentPurpose { get; set; }
    /// <summary>Local integer key of the tenant order, not the public reference.</summary>
    public int? TenantBotOrderId { get; set; }
    /// <summary>Tenant owner telegram user id from HooshPayPaymentInfos.TenantOwnerTelegramUserId.</summary>
    public long? TenantOwnerTelegramUserId { get; set; }
    /// <summary>Is provisionally approved from HooshPayPaymentInfos.IsProvisionallyApproved.</summary>
    public bool IsProvisionallyApproved { get; set; }
    /// <summary>Provider confirmed after provisional at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ProviderConfirmedAfterProvisionalAtUtc { get; set; }
    /// <summary>Provisional approved at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ProvisionalApprovedAtUtc { get; set; }
    /// <summary>Numeric Telegram user id of the super-admin who performed the provisional wallet credit.</summary>
    public long? ProvisionalApprovedByTelegramUserId { get; set; }
    /// <summary>Immutable wallet-charge origin type; historical rows default to owned. Tenant origin never grants owned referral rewards.</summary>
    public string? WalletOriginBotType { get; set; }
    /// <summary>Immutable numeric BotFather identity of a tenant-origin wallet invoice; null for legacy or owned rows.</summary>
    public long? WalletOriginTelegramBotId { get; set; }
}

/// <summary>NOWPayments attempt. Retain parent chain, provider currencies, partial transfer evidence and original precision.</summary>
/// <remarks>Storage only: users.db/SwapinoPaymentInfos to app.swapino_payments. Keep this row inside Persistence.</remarks>
internal sealed class SwapinoPaymentInfoRow
{
    /// <summary>Local identity in swapino_payments; preserve assigned values and the original sequence high-water mark.</summary>
    public int Id { get; set; }
    /// <summary>Order id from SwapinoPaymentInfos.OrderId.</summary>
    public required string OrderId { get; set; }
    /// <summary>Parent order id from SwapinoPaymentInfos.ParentOrderId.</summary>
    public string? ParentOrderId { get; set; }
    /// <summary>Root order id from SwapinoPaymentInfos.RootOrderId.</summary>
    public string? RootOrderId { get; set; }
    /// <summary>Attempt no from SwapinoPaymentInfos.AttemptNo.</summary>
    public int AttemptNo { get; set; }
    /// <summary>Result from SwapinoPaymentInfos.Result.</summary>
    public string? Result { get; set; }
    /// <summary>Raw request json preserved verbatim; keep out of diagnostics.</summary>
    public string? RawRequestJson { get; set; }
    /// <summary>Raw response json preserved verbatim; keep out of diagnostics.</summary>
    public string? RawResponseJson { get; set; }
    /// <summary>Raw ipn json preserved verbatim; keep out of diagnostics.</summary>
    public string? RawIpnJson { get; set; }
    /// <summary>Ipn callback url preserved verbatim; keep out of diagnostics.</summary>
    public string? IpnCallbackUrl { get; set; }
    /// <summary>Success url preserved verbatim; keep out of diagnostics.</summary>
    public string? SuccessUrl { get; set; }
    /// <summary>Cancel url preserved verbatim; keep out of diagnostics.</summary>
    public string? CancelUrl { get; set; }
    /// <summary>Amount in whole Iranian toman; preserve the recorded sign.</summary>
    public long AmountToman { get; set; }
    /// <summary>Base currency from SwapinoPaymentInfos.BaseCurrency.</summary>
    public string? BaseCurrency { get; set; }
    /// <summary>Base amount from SwapinoPaymentInfos.BaseAmount.</summary>
    public decimal BaseAmount { get; set; }
    /// <summary>Pay currency from SwapinoPaymentInfos.PayCurrency.</summary>
    public string? PayCurrency { get; set; }
    /// <summary>Invoice id from SwapinoPaymentInfos.InvoiceId.</summary>
    public string? InvoiceId { get; set; }
    /// <summary>Invoice url preserved verbatim; keep out of diagnostics.</summary>
    public string? InvoiceUrl { get; set; }
    /// <summary>Payment id from SwapinoPaymentInfos.PaymentId.</summary>
    public string? PaymentId { get; set; }
    /// <summary>Parent payment id from SwapinoPaymentInfos.ParentPaymentId.</summary>
    public string? ParentPaymentId { get; set; }
    /// <summary>Payment status from SwapinoPaymentInfos.PaymentStatus.</summary>
    public string? PaymentStatus { get; set; }
    /// <summary>Pay address from SwapinoPaymentInfos.PayAddress.</summary>
    public string? PayAddress { get; set; }
    /// <summary>Payin hash preserved verbatim; keep out of diagnostics.</summary>
    public string? PayinHash { get; set; }
    /// <summary>Payout hash preserved verbatim; keep out of diagnostics.</summary>
    public string? PayoutHash { get; set; }
    /// <summary>Outcome currency from SwapinoPaymentInfos.OutcomeCurrency.</summary>
    public string? OutcomeCurrency { get; set; }
    /// <summary>Outcome amount from SwapinoPaymentInfos.OutcomeAmount.</summary>
    public decimal OutcomeAmount { get; set; }
    /// <summary>Actually paid from SwapinoPaymentInfos.ActuallyPaid.</summary>
    public decimal ActuallyPaid { get; set; }
    /// <summary>Actually paid at fiat from SwapinoPaymentInfos.ActuallyPaidAtFiat.</summary>
    public decimal ActuallyPaidAtFiat { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? UpdatedAtUtc { get; set; }
    /// <summary>Paid at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? PaidAtUtc { get; set; }
    /// <summary>Settled at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? SettledAtUtc { get; set; }
    /// <summary>Persisted settlement marker. Delivery status cannot authorize another credit.</summary>
    public bool IsAddedToBalance { get; set; }
    /// <summary>Balance before in whole Iranian toman; preserve the recorded sign.</summary>
    public long? BalanceBefore { get; set; }
    /// <summary>Balance after in whole Iranian toman; preserve the recorded sign.</summary>
    public long? BalanceAfter { get; set; }
    /// <summary>Signed Telegram chat ID; a destination, not proof of ownership.</summary>
    public long ChatId { get; set; }
    /// <summary>Tel msg id from SwapinoPaymentInfos.TelMsgId.</summary>
    public long? TelMsgId { get; set; }
    /// <summary>Error code from SwapinoPaymentInfos.ErrorCode.</summary>
    public string? ErrorCode { get; set; }
    /// <summary>Error message preserved verbatim; keep out of diagnostics.</summary>
    public string? ErrorMessage { get; set; }
    /// <summary>Numeric Telegram user identity; bot and store permissions require separate checks.</summary>
    public long TelegramUserId { get; set; }
    /// <summary>Internal routing key of the originating bot, not the Telegram bot number.</summary>
    public string? BotId { get; set; }
    /// <summary>Bot username from SwapinoPaymentInfos.BotUsername.</summary>
    public string? BotUsername { get; set; }
    /// <summary>Distinguishes an independent wallet charge from a storefront order.</summary>
    public string? PaymentPurpose { get; set; }
    /// <summary>Local integer key of the tenant order, not the public reference.</summary>
    public int? TenantBotOrderId { get; set; }
    /// <summary>Tenant owner telegram user id from SwapinoPaymentInfos.TenantOwnerTelegramUserId.</summary>
    public long? TenantOwnerTelegramUserId { get; set; }
    /// <summary>Immutable wallet-charge origin type; historical rows default to owned. Tenant origin never grants owned referral rewards.</summary>
    public string? WalletOriginBotType { get; set; }
    /// <summary>Immutable numeric BotFather identity of a tenant-origin wallet invoice; null for legacy or owned rows.</summary>
    public long? WalletOriginTelegramBotId { get; set; }
}

/// <summary>Tetraminator invoice. Both payment links reference the same provider attempt.</summary>
/// <remarks>Storage only: users.db/TetraminatorPaymentInfos to app.tetraminator_payments. Keep this row inside Persistence.</remarks>
internal sealed class TetraminatorPaymentInfoRow
{
    /// <summary>Local identity in tetraminator_payments; preserve assigned values and the original sequence high-water mark.</summary>
    public int Id { get; set; }
    /// <summary>Globally unique local order id used to locate an unsigned callback.</summary>
    public required string OrderId { get; set; }
    /// <summary>Provider pay id returned by invoice creation and required for authoritative inquiry.</summary>
    public string? PayId { get; set; }
    /// <summary>Payment link preserved verbatim; keep out of diagnostics.</summary>
    public string? PaymentLink { get; set; }
    /// <summary>Exact expected gross payment amount in Iranian toman.</summary>
    public long AmountToman { get; set; }
    /// <summary>Payment status from TetraminatorPaymentInfos.PaymentStatus.</summary>
    public string? PaymentStatus { get; set; }
    /// <summary>Callback url preserved verbatim; keep out of diagnostics.</summary>
    public string? CallbackUrl { get; set; }
    /// <summary>Telegram user id of the owned-wallet payer or tenant customer.</summary>
    public long TelegramUserId { get; set; }
    /// <summary>Telegram chat id used for best-effort payment notifications.</summary>
    public long ChatId { get; set; }
    /// <summary>Optional Telegram invoice message id.</summary>
    public long? TelMsgId { get; set; }
    /// <summary>Internal routing key of the originating bot, not the Telegram bot number.</summary>
    public string? BotId { get; set; }
    /// <summary>Bot username captured for audit without a token.</summary>
    public string? BotUsername { get; set; }
    /// <summary>Distinguishes an independent wallet charge from a storefront order.</summary>
    public string? PaymentPurpose { get; set; }
    /// <summary>Local integer key of the tenant order, not the public reference.</summary>
    public int? TenantBotOrderId { get; set; }
    /// <summary>Optional Telegram user id of the tenant storefront owner.</summary>
    public long? TenantOwnerTelegramUserId { get; set; }
    /// <summary>Sanitized invoice request JSON that never contains the API key.</summary>
    public string? RawRequestJson { get; set; }
    /// <summary>Latest provider response JSON retained for protected operational diagnostics.</summary>
    public string? RawResponseJson { get; set; }
    /// <summary>Whether the public unsigned callback endpoint was reached.</summary>
    public bool CallbackReceived { get; set; }
    /// <summary>Callback received at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? CallbackReceivedAtUtc { get; set; }
    /// <summary>Last inquiry at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? LastInquiryAtUtc { get; set; }
    /// <summary>Total provider inquiry attempts observed for this row.</summary>
    public int InquiryAttemptCount { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? UpdatedAtUtc { get; set; }
    /// <summary>Paid at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? PaidAtUtc { get; set; }
    /// <summary>Settled at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? SettledAtUtc { get; set; }
    /// <summary>Persisted settlement marker. Delivery status cannot authorize another credit.</summary>
    public bool IsAddedToBalance { get; set; }
    /// <summary>Balance before in whole Iranian toman; preserve the recorded sign.</summary>
    public long? BalanceBefore { get; set; }
    /// <summary>Balance after in whole Iranian toman; preserve the recorded sign.</summary>
    public long? BalanceAfter { get; set; }
    /// <summary>Stable non-sensitive verification or provider error code.</summary>
    public string? ErrorCode { get; set; }
    /// <summary>Error message preserved verbatim; keep out of diagnostics.</summary>
    public string? ErrorMessage { get; set; }
    /// <summary>Whether a super-admin provisionally credited an owned wallet before official confirmation.</summary>
    public bool IsProvisionallyApproved { get; set; }
    /// <summary>Provisional approved at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ProvisionalApprovedAtUtc { get; set; }
    /// <summary>Telegram user id of the authenticated super-admin who approved the exception.</summary>
    public long? ProvisionalApprovedByTelegramUserId { get; set; }
    /// <summary>Provider confirmed after provisional at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ProviderConfirmedAfterProvisionalAtUtc { get; set; }
    /// <summary>Immutable wallet-charge origin type; historical rows default to owned. Tenant origin never grants owned referral rewards.</summary>
    public string? WalletOriginBotType { get; set; }
    /// <summary>Immutable numeric BotFather identity of a tenant-origin wallet invoice; null for legacy or owned rows.</summary>
    public long? WalletOriginTelegramBotId { get; set; }
    /// <summary>Gateway link preserved verbatim; keep out of diagnostics.</summary>
    public string? GatewayLink { get; set; }
}

/// <summary>UniquePay invoice attempt. Ambiguous creation permits inquiry by hash only, not another create request.</summary>
/// <remarks>Storage only: users.db/UniquePayPaymentInfos to app.unique_pay_payments. Keep this row inside Persistence.</remarks>
internal sealed class UniquePayPaymentInfoRow
{
    /// <summary>Local identity in unique_pay_payments; preserve assigned values and the original sequence high-water mark.</summary>
    public int Id { get; set; }
    /// <summary>Globally unique merchant hash sent to both UniquePay create and check operations.</summary>
    public required string HashId { get; set; }
    /// <summary>Provider reference returned after invoice creation; stored as text because the API returns numeric and string forms.</summary>
    public string? RefId { get; set; }
    /// <summary>Payment link preserved verbatim; keep out of diagnostics.</summary>
    public string? PaymentLink { get; set; }
    /// <summary>Local source-of-truth wallet credit or tenant order amount in Iranian toman, excluding gateway fees.</summary>
    public long BaseAmountToman { get; set; }
    /// <summary>Invoice amount most recently reported by UniquePay in Iranian toman.</summary>
    public long? ProviderAmountToman { get; set; }
    /// <summary>Gateway fee in Iranian toman most recently reported by UniquePay.</summary>
    public long? ProviderFeeToman { get; set; }
    /// <summary>Fee percentage snapshotted when the invoice was created; expected to be 12 for current business rules.</summary>
    public decimal FeePercent { get; set; }
    /// <summary>Fee payer from UniquePayPaymentInfos.FeePayer.</summary>
    public string? FeePayer { get; set; }
    /// <summary>Currency from UniquePayPaymentInfos.Currency.</summary>
    public string? Currency { get; set; }
    /// <summary>Latest local provider payment state: pending, paid, or failed verification.</summary>
    public string? PaymentStatus { get; set; }
    /// <summary>Is provider verified from UniquePayPaymentInfos.IsProviderVerified.</summary>
    public bool IsProviderVerified { get; set; }
    /// <summary>Telegram user id of the owned-wallet payer or tenant customer.</summary>
    public long TelegramUserId { get; set; }
    /// <summary>Telegram chat id used for invoice and best-effort settlement notifications.</summary>
    public long ChatId { get; set; }
    /// <summary>Optional Telegram message id containing the payment buttons.</summary>
    public long? TelMsgId { get; set; }
    /// <summary>Internal routing key of the originating bot, not the Telegram bot number.</summary>
    public string? BotId { get; set; }
    /// <summary>Originating bot username captured for safe audit attribution.</summary>
    public string? BotUsername { get; set; }
    /// <summary>Distinguishes an independent wallet charge from a storefront order.</summary>
    public string? PaymentPurpose { get; set; }
    /// <summary>Local integer key of the tenant order, not the public reference.</summary>
    public int? TenantBotOrderId { get; set; }
    /// <summary>Nullable Telegram id of the tenant owner whose profit is credited after fulfillment.</summary>
    public long? TenantOwnerTelegramUserId { get; set; }
    /// <summary>Sanitized bot-gateway form payload retained for audit, including merchant hash, amount, return, and callback URLs; it never contains the bearer token.</summary>
    public string? RawRequestJson { get; set; }
    /// <summary>Latest provider JSON response retained for protected diagnostics.</summary>
    public string? RawResponseJson { get; set; }
    /// <summary>Last inquiry at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? LastInquiryAtUtc { get; set; }
    /// <summary>Next inquiry at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? NextInquiryAtUtc { get; set; }
    /// <summary>Total number of read-only provider inquiries recorded for the invoice across worker and explicit triggers; the configured recovery cap uses this value only to stop future automatic scans.</summary>
    public int InquiryAttemptCount { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? UpdatedAtUtc { get; set; }
    /// <summary>Paid at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? PaidAtUtc { get; set; }
    /// <summary>Settled at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? SettledAtUtc { get; set; }
    /// <summary>Persisted settlement marker. Delivery status cannot authorize another credit.</summary>
    public bool IsAddedToBalance { get; set; }
    /// <summary>Durable settlement claim state used to prevent concurrent worker, return, and customer-check processors from repeating wallet credit or tenant fulfillment.</summary>
    public required string SettlementState { get; set; }
    /// <summary>Non-secret unique id of the current settlement attempt, retained for crash and operator diagnosis.</summary>
    public string? SettlementAttemptId { get; set; }
    /// <summary>Settlement started at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? SettlementStartedAtUtc { get; set; }
    /// <summary>Balance before in whole Iranian toman; preserve the recorded sign.</summary>
    public long? BalanceBefore { get; set; }
    /// <summary>Balance after in whole Iranian toman; preserve the recorded sign.</summary>
    public long? BalanceAfter { get; set; }
    /// <summary>Stable, non-secret provider or verification error code.</summary>
    public string? ErrorCode { get; set; }
    /// <summary>Error message preserved verbatim; keep out of diagnostics.</summary>
    public string? ErrorMessage { get; set; }
    /// <summary>Last error logged at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? LastErrorLoggedAtUtc { get; set; }
    /// <summary>Success logged at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? SuccessLoggedAtUtc { get; set; }
    /// <summary>Whether a configured super-admin credited this owned wallet before UniquePay officially confirmed payment. Tenant orders can never set this flag.</summary>
    public bool IsProvisionallyApproved { get; set; }
    /// <summary>Provisional approved at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ProvisionalApprovedAtUtc { get; set; }
    /// <summary>Telegram user id of the configured super-admin who approved the provisional wallet credit.</summary>
    public long? ProvisionalApprovedByTelegramUserId { get; set; }
    /// <summary>Provider confirmed after provisional at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ProviderConfirmedAfterProvisionalAtUtc { get; set; }
    /// <summary>Number of create-invoice POST attempts reserved for this merchant hash; safe rows must never exceed one.</summary>
    public int CreationAttemptCount { get; set; }
    /// <summary>Creation attempted at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? CreationAttemptedAtUtc { get; set; }
    /// <summary>Creation error code from UniquePayPaymentInfos.CreationErrorCode.</summary>
    public string? CreationErrorCode { get; set; }
    /// <summary>Creation resolved at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? CreationResolvedAtUtc { get; set; }
    /// <summary>Persisted attempt classification. Ambiguity never permits another provider create.</summary>
    public required string CreationState { get; set; }
    /// <summary>Immutable wallet-charge origin type; historical rows default to owned. Tenant origin never grants owned referral rewards.</summary>
    public string? WalletOriginBotType { get; set; }
    /// <summary>Immutable numeric BotFather identity of a tenant-origin wallet invoice; null for legacy or owned rows.</summary>
    public long? WalletOriginTelegramBotId { get; set; }
}

/// <summary>Legacy Zibal attempt. The provider amount is in rial, not whole toman.</summary>
/// <remarks>Storage only: users.db/ZibalPaymentInfos to app.zibal_payments. Keep this row inside Persistence.</remarks>
internal sealed class ZibalPaymentInfoRow
{
    /// <summary>Local identity in zibal_payments; preserve assigned values and the original sequence high-water mark.</summary>
    public int Id { get; set; }
    /// <summary>Original provider amount in rial. Preserve the unit on round trip.</summary>
    public long Amount { get; set; }
    /// <summary>Attempts remaining from ZibalPaymentInfos.AttemptsRemaining.</summary>
    public int AttemptsRemaining { get; set; }
    /// <summary>Callback url preserved verbatim; keep out of diagnostics.</summary>
    public string? CallbackUrl { get; set; }
    /// <summary>Signed Telegram chat ID; a destination, not proof of ownership.</summary>
    public long ChatId { get; set; }
    /// <summary>Created at as a legacy wall clock without an assumed offset.</summary>
    public DateTime CreatedAt { get; set; }
    /// <summary>Persisted settlement marker. Delivery status cannot authorize another credit.</summary>
    public bool IsAddedToBalance { get; set; }
    /// <summary>Is expired from ZibalPaymentInfos.IsExpired.</summary>
    public bool IsExpired { get; set; }
    /// <summary>Is paid from ZibalPaymentInfos.IsPaid.</summary>
    public bool IsPaid { get; set; }
    /// <summary>Paid at as a legacy wall clock without an assumed offset.</summary>
    public DateTime PaidAt { get; set; }
    /// <summary>Result from ZibalPaymentInfos.Result.</summary>
    public string? Result { get; set; }
    /// <summary>Tel msg id from ZibalPaymentInfos.TelMsgId.</summary>
    public long TelMsgId { get; set; }
    /// <summary>Numeric Telegram user identity; bot and store permissions require separate checks.</summary>
    public long TelegramUserId { get; set; }
    /// <summary>Track id from ZibalPaymentInfos.TrackId.</summary>
    public long TrackId { get; set; }
    /// <summary>Internal routing key of the originating bot, not the Telegram bot number.</summary>
    public string? BotId { get; set; }
    /// <summary>Bot username from ZibalPaymentInfos.BotUsername.</summary>
    public string? BotUsername { get; set; }
}
