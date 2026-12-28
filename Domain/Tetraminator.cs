using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using System.Text;
using Adminbot.Domain.Logging;
using Adminbot.Domain.Payments;
using Adminbot.Infrastructure.Payments;
using Adminbot.Utils;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Telegram.Bot;
using Telegram.Bot.Types.Enums;

namespace Adminbot.Domain;

/// <summary>
/// Persists one Tetraminator invoice in <c>users.db</c> for an owned wallet charge or tenant order.
/// </summary>
/// <remarks>
/// The provider callback is unsigned, so this row is never settled from callback data alone. The saved
/// <see cref="PayId"/> must be inquired from Tetraminator and the returned amount must match <see cref="AmountToman"/>.
/// </remarks>
public sealed class TetraminatorPaymentInfo
{
    /// <summary>Internal users.db primary key; never sent to the provider as proof of payment.</summary>
    [Key]
    public int Id { get; set; }
    /// <summary>Globally unique local order id used to locate an unsigned callback.</summary>
    public string OrderId { get; set; }
    /// <summary>Provider pay id returned by invoice creation and required for authoritative inquiry.</summary>
    public string PayId { get; set; }
    /// <summary>Legacy payment_link bot URL, shown first; historical saved URLs are retained without reinterpretation.</summary>
    public string PaymentLink { get; set; }
    /// <summary>Optional gateway_link online payment URL for the SAME invoice, shown after the bot link.</summary>
    /// <remarks>Persisted independently because inquiry overwrites RawResponseJson. Null for historical rows; no backfill or financial effect.</remarks>
    public string GatewayLink { get; set; }

    /// <summary>Gets the first available invoice URL for legacy single-URL consumers without hiding either stored choice.</summary>
    /// <returns>Nonblank trimmed bot URL, otherwise gateway URL, or null if creation supplied neither.</returns>
    /// <remarks>Presentation fallback only. Both URLs refer to one PayId; never issue another create to obtain a missing route.</remarks>
    /// <example><code>order.PaymentUrl = payment.GetPrimaryPaymentLink();</code></example>
    public string GetPrimaryPaymentLink() => !string.IsNullOrWhiteSpace(PaymentLink) ? PaymentLink.Trim()
        : !string.IsNullOrWhiteSpace(GatewayLink) ? GatewayLink.Trim() : null;
    /// <summary>Exact expected gross payment amount in Iranian toman.</summary>
    public long AmountToman { get; set; }
    /// <summary>Latest provider payment status; only exact <c>paid</c> is final success.</summary>
    public string PaymentStatus { get; set; } = TetraminatorStatuses.Pending;
    /// <summary>Invoice-specific public callback URL containing only the non-secret local order id.</summary>
    public string CallbackUrl { get; set; }
    /// <summary>Telegram user id of the owned-wallet payer or tenant customer.</summary>
    public long TelegramUserId { get; set; }
    /// <summary>Telegram chat id used for best-effort payment notifications.</summary>
    public long ChatId { get; set; }
    /// <summary>Optional Telegram invoice message id.</summary>
    public long? TelMsgId { get; set; }
    /// <summary>Internal owned or tenant bot id that originated the invoice.</summary>
    /// <summary>Immutable wallet-charge origin type; historical rows default to owned. Tenant origin never grants owned referral rewards.</summary>
    public string WalletOriginBotType { get; set; } = BotInstanceTypes.Owned;
    /// <summary>Immutable numeric BotFather identity of a tenant-origin wallet invoice; null for legacy or owned rows.</summary>
    public long? WalletOriginTelegramBotId { get; set; }
    public string BotId { get; set; } = BotContextAccessor.DefaultBotId;
    /// <summary>Bot username captured for audit without a token.</summary>
    public string BotUsername { get; set; } = BotContextAccessor.DefaultBotId;
    /// <summary>Payment target: owned wallet charge or direct tenant order.</summary>
    public string PaymentPurpose { get; set; } = TenantBotPaymentPurposes.WalletCharge;
    /// <summary>Optional users.db tenant order primary key; required for tenant fulfillment.</summary>
    public int? TenantBotOrderId { get; set; }
    /// <summary>Optional Telegram user id of the tenant storefront owner.</summary>
    public long? TenantOwnerTelegramUserId { get; set; }
    /// <summary>Sanitized invoice request JSON that never contains the API key.</summary>
    public string RawRequestJson { get; set; }
    /// <summary>Latest provider response JSON retained for protected operational diagnostics.</summary>
    public string RawResponseJson { get; set; }
    /// <summary>Whether the public unsigned callback endpoint was reached.</summary>
    public bool CallbackReceived { get; set; }
    /// <summary>UTC timestamp of the first callback trigger.</summary>
    public DateTime? CallbackReceivedAtUtc { get; set; }
    /// <summary>UTC timestamp of the latest authoritative provider inquiry.</summary>
    public DateTime? LastInquiryAtUtc { get; set; }
    /// <summary>Total provider inquiry attempts observed for this row.</summary>
    public int InquiryAttemptCount { get; set; }
    /// <summary>UTC timestamp when the local payment row was created.</summary>
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    /// <summary>UTC timestamp of the latest local status or audit update.</summary>
    public DateTime? UpdatedAtUtc { get; set; }
    /// <summary>UTC timestamp when Tetraminator first returned verified <c>paid</c>.</summary>
    public DateTime? PaidAtUtc { get; set; }
    /// <summary>UTC timestamp when wallet credit or tenant fulfillment completed.</summary>
    public DateTime? SettledAtUtc { get; set; }
    /// <summary>Exactly-once local settlement marker; for tenant rows it represents delivery, not customer wallet credit.</summary>
    public bool IsAddedToBalance { get; set; }
    /// <summary>Wallet balance in toman before the owned or tenant-owner settlement.</summary>
    public long? BalanceBefore { get; set; }
    /// <summary>Wallet balance in toman after the owned or tenant-owner settlement.</summary>
    public long? BalanceAfter { get; set; }
    /// <summary>Stable non-sensitive verification or provider error code.</summary>
    public string ErrorCode { get; set; }
    /// <summary>Protected operational error detail that must not be exposed verbatim to customers.</summary>
    public string ErrorMessage { get; set; }
    /// <summary>Whether a super-admin provisionally credited an owned wallet before official confirmation.</summary>
    public bool IsProvisionallyApproved { get; set; }
    /// <summary>UTC timestamp of the provisional financial exception.</summary>
    public DateTime? ProvisionalApprovedAtUtc { get; set; }
    /// <summary>Telegram user id of the authenticated super-admin who approved the exception.</summary>
    public long? ProvisionalApprovedByTelegramUserId { get; set; }
    /// <summary>UTC timestamp when official paid status reconciled a prior provisional credit without another mutation.</summary>
    public DateTime? ProviderConfirmedAfterProvisionalAtUtc { get; set; }

    /// <summary>
    /// Creates a pending Tetraminator wallet-charge row for the currently routed owned bot.
    /// </summary>
    /// <param name="telegramUserId">Numeric Telegram id of the wallet owner.</param>
    /// <param name="amountToman">Requested wallet credit in Iranian toman; it must satisfy configured provider limits.</param>
    /// <param name="callbackUrl">Invoice-specific public callback URL containing the generated order id.</param>
    /// <param name="chatId">Telegram chat receiving invoice and status messages.</param>
    /// <returns>An unsaved payment row whose API key is deliberately not persisted.</returns>
    public static TetraminatorPaymentInfo CreateWalletCharge(
        long telegramUserId,
        long amountToman,
        string callbackUrl,
        long chatId)
    {
        return new TetraminatorPaymentInfo
        {
            OrderId = CreateOrderId(telegramUserId),
            AmountToman = amountToman,
            CallbackUrl = callbackUrl,
            TelegramUserId = telegramUserId,
            ChatId = chatId,
            BotId = BotContextAccessor.CurrentBotId,
            BotUsername = BotContextAccessor.CurrentBotUsername,
            PaymentPurpose = TenantBotPaymentPurposes.WalletCharge,
            PaymentStatus = TetraminatorStatuses.Pending,
            CreatedAtUtc = DateTime.UtcNow
        };
    }

    /// <summary>
    /// Generates a globally unique local order id used to correlate the unsigned provider callback.
    /// </summary>
    /// <param name="telegramUserId">Telegram user id included only for operational correlation.</param>
    /// <returns>A non-secret order id with timestamp and random suffix.</returns>
    public static string CreateOrderId(long telegramUserId)
        => $"TelBotTetra-{DateTime.UtcNow:yyyyMMddHHmmss}-{telegramUserId}-{Guid.NewGuid():N}";

    /// <summary>
    /// Applies a successful invoice-creation response without changing settlement state.
    /// </summary>
    /// <param name="response">Nullable response for this invoice containing its provider pay id and available payment links; never log its URLs.</param>
    /// <remarks>Stores bot and gateway URLs independently for owned/tenant wallet charges, purchases and renewals,
    /// preserving the provider order so the customer chooses ONE route to the same invoice.
    /// No amount, provider status, wallet, ledger or settlement marker changes. The caller must persist the updated row.</remarks>
    /// <example><code>payment.Apply(invoice); await workflow.SaveAsync(token); // Display both saved routes.</code></example>
    public void Apply(TetraminatorCreateInvoiceResponse response)
    {
        if (response == null)
            return;
        PayId = response.PayId ?? PayId;
        if (!string.IsNullOrWhiteSpace(response.PaymentLink)) PaymentLink = response.PaymentLink.Trim();
        if (!string.IsNullOrWhiteSpace(response.GatewayLink)) GatewayLink = response.GatewayLink.Trim();
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Counts an inquiry and adopts only evidence for the saved pay id and original amount in toman.</summary>
    /// <param name="response">Untrusted official inquiry, or null if no evidence was returned. Never log the raw body.</param>
    /// <returns>Verified only for a matching paid invoice; a rejection never authorizes a credit or delivery.</returns>
    /// <remarks>Mutates the tracked row but does not save it. A late pending or mismatched response cannot
    /// undo a verified payment. Save with the existing users.db unit of work, then route by payment purpose.</remarks>
    /// <example><code>var proof = payment.Apply(inquiry); await store.SaveAsync(token);</code></example>
    public PaymentVerificationResult Apply(TetraminatorInquiryResponse response)
    {
        var verified = TetraminatorPaymentVerifier.IsVerifiedPaid(this, response, out var errorCode);
        InquiryAttemptCount++;
        LastInquiryAtUtc = UpdatedAtUtc = DateTime.UtcNow;
        if (verified)
        {
            PaymentStatus = TetraminatorStatuses.Paid;
            PaidAtUtc ??= DateTime.UtcNow;
            ErrorCode = ErrorMessage = null;
            return PaymentVerificationResult.Verified;
        }

        if (!PaidAtUtc.HasValue || !TetraminatorStatuses.IsPaid(PaymentStatus))
        {
            if (errorCode == "provider_not_paid")
                PaymentStatus = response.PaymentStatus ?? PaymentStatus;
            ErrorCode = ErrorMessage = errorCode;
        }
        return PaymentVerificationResult.Rejected(errorCode);
    }
}

/// <summary>
/// Known Tetraminator payment statuses used by local settlement guards.
/// </summary>
public static class TetraminatorStatuses
{
    /// <summary>Initial or not-yet-paid provider state.</summary>
    public const string Pending = "pending";
    /// <summary>The only documented Tetraminator status accepted for settlement.</summary>
    public const string Paid = "paid";

    /// <summary>
    /// Checks whether the provider explicitly returned its only documented successful status.
    /// </summary>
    /// <param name="status">Raw provider status; null and unknown values are not paid.</param>
    /// <returns><c>true</c> only for an exact case-insensitive <c>paid</c> value.</returns>
    public static bool IsPaid(string status)
        => TetraminatorVerificationPolicy.IsPaidStatus(status);
}

/// <summary>
/// Validates that an inquiry response belongs to the expected local invoice before settlement.
/// </summary>
public static class TetraminatorPaymentVerifier
{
    /// <summary>
    /// Checks provider success, paid status, pay-id equality, and exact toman amount equality.
    /// </summary>
    /// <param name="payment">Local users.db invoice used as the expected source of truth.</param>
    /// <param name="inquiry">Authoritative provider inquiry response.</param>
    /// <param name="errorCode">Receives a stable non-sensitive failure code for audit and UI routing.</param>
    /// <returns><c>true</c> only when all provider identity and amount checks pass.</returns>
    /// <remarks>
    /// Callback query values are untrusted and are deliberately absent from this decision. A mismatch must never
    /// change a wallet, fulfill a tenant order, or be converted into a paid local status.
    /// </remarks>
    public static bool IsVerifiedPaid(
        TetraminatorPaymentInfo payment,
        TetraminatorInquiryResponse inquiry,
        out string errorCode)
    {
        var result = payment == null || inquiry == null
            ? PaymentVerificationResult.Rejected("provider_inquiry_unsuccessful")
            : TetraminatorVerificationPolicy.VerifyInquiry(
                payment.PayId,
                payment.AmountToman,
                inquiry.Status,
                inquiry.PayId,
                inquiry.Amount,
                inquiry.PaymentStatus);
        errorCode = result.ErrorCode;
        return result.IsVerified;
    }
}

/// <summary>
/// Host facade that binds runtime configuration and latency telemetry to <see cref="TetraminatorGatewayClient"/>.
/// </summary>
/// <remarks>
/// Invoice creation is never automatically retried because the API exposes no idempotency key. Read-only inquiry
/// requests retry only transient transport and HTTP failures. The API key is added as a header and never logged.
/// </remarks>
public sealed class Tetraminator
{
    private readonly TetraminatorGatewayClient _client;

    /// <summary>
    /// Creates the production API client from application configuration.
    /// </summary>
    /// <param name="configuration">Configuration containing Tetraminator URL, key, timeout, and retry settings.</param>
    public Tetraminator(IConfiguration configuration)
        : this(configuration, null)
    {
    }

    /// <summary>
    /// Creates an API client with an injected HTTP transport for deterministic verification.
    /// </summary>
    /// <param name="configuration">Application configuration; the API key is required for live calls.</param>
    /// <param name="httpClient">Optional HTTP client used for provider requests; ownership remains with the caller.</param>
    /// <remarks>
    /// A missing base URL is tolerated while the gateway is disabled so application startup remains available. Live
    /// invoice or inquiry calls fail with a controlled configuration exception until a valid HTTP/HTTPS URL exists.
    /// </remarks>
    public Tetraminator(IConfiguration configuration, HttpClient httpClient)
    {
        var appConfig = configuration.Get<AppConfig>() ?? new AppConfig();
        var options = new TetraminatorGatewayOptions(
            appConfig.TetraminatorApiKey,
            appConfig.TetraminatorApiBaseUrl,
            appConfig.TetraminatorRequestTimeoutSeconds,
            appConfig.TetraminatorInquiryRetryCount,
            appConfig.TetraminatorMinimumAmountToman);
        _client = new TetraminatorGatewayClient(
            options,
            httpClient,
            () => TelegramUpdateLatencyScope.Current?.Measure(TelegramUpdateStage.ProviderRead));
    }

    /// <summary>
    /// Creates one provider invoice without automatic retry.
    /// </summary>
    /// <param name="amountToman">Invoice amount in Iranian toman.</param>
    /// <param name="callbackUrl">Absolute callback URL containing the local order id.</param>
    /// <param name="cancellationToken">Cancellation token for the single non-idempotent HTTP request.</param>
    /// <returns>A response with a non-empty pay id and at least one payment URL; callers must display both available choices.</returns>
    /// <exception cref="TetraminatorApiException">Thrown for provider rejection, malformed responses, or transport failure.</exception>
    /// <remarks>Owned and tenant callers must Apply the response before displaying its saved URLs.
    /// The provider POST still executes once, even when the response is incomplete or ambiguous. This method never settles money.</remarks>
    public Task<TetraminatorCreateInvoiceResponse> CreateInvoiceAsync(
        long amountToman,
        string callbackUrl,
        CancellationToken cancellationToken = default)
        => _client.CreateInvoiceAsync(amountToman, callbackUrl, cancellationToken);

    /// <summary>
    /// Reads the authoritative status and amount for a saved Tetraminator pay id.
    /// </summary>
    /// <param name="payId">Provider pay id returned by invoice creation; it must not be empty.</param>
    /// <param name="cancellationToken">Cancellation token for retry delays and HTTP requests.</param>
    /// <returns>The provider inquiry response; callers must additionally compare pay id and amount.</returns>
    public Task<TetraminatorInquiryResponse> InquiryAsync(string payId, CancellationToken cancellationToken = default)
        => _client.InquiryAsync(payId, cancellationToken);
}
