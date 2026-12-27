using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Adminbot.Domain.Logging;
using Adminbot.Domain.Payments;
using Adminbot.Infrastructure.Payments;
using Adminbot.Utils;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Telegram.Bot;
using Telegram.Bot.Types.Enums;

namespace Adminbot.Domain
{
    /// <summary>
    /// Local <c>users.db</c> record for a HooshPay invoice.
    /// </summary>
    /// <remarks>
    /// The same table is used for wallet top-ups and tenant storefront direct purchases.
    /// <see cref="PaymentPurpose"/> decides which settlement service may process the paid invoice.
    /// </remarks>
    public class HooshPayPaymentInfo
    {
        [Key]
        public int Id { get; set; }
        public string OrderId { get; set; }
        public string InvoiceUid { get; set; }
        public string PaymentUrl { get; set; }
        public long AmountToman { get; set; }
        public long PayableAmountToman { get; set; }
        public long MerchantCreditToman { get; set; }
        public long FeeAmountToman { get; set; }
        public decimal FeePercent { get; set; }
        public string FeeMode { get; set; } = HooshPayFeeModes.Buyer;
        public string PaymentStatus { get; set; }
        public string TrackingCode { get; set; }
        public string RawRequestJson { get; set; }
        public string RawResponseJson { get; set; }
        public string RawIpnJson { get; set; }
        public string IpnCallbackUrl { get; set; }
        public string ReturnUrl { get; set; }
        public long TelegramUserId { get; set; }
        public long ChatId { get; set; }
        public long? TelMsgId { get; set; }
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAtUtc { get; set; }
        public DateTime? PaidAtUtc { get; set; }
        public DateTime? SettledAtUtc { get; set; }
        public bool IsAddedToBalance { get; set; }
        public long? BalanceBefore { get; set; }
        public long? BalanceAfter { get; set; }
        public string ErrorCode { get; set; }
        public string ErrorMessage { get; set; }
        /// <summary>
        /// Indicates that a super-admin provisionally credited this wallet charge before HooshPay reported <c>paid</c>.
        /// </summary>
        /// <remarks>
        /// This sticky audit flag is separate from <see cref="IsAddedToBalance"/>. The latter prevents duplicate wallet
        /// credits; this flag lets a later official gateway callback be logged as reconciliation rather than another
        /// successful payment settlement.
        /// </remarks>
        public bool IsProvisionallyApproved { get; set; }
        /// <summary>
        /// UTC timestamp when a super-admin provisionally credited this wallet charge.
        /// </summary>
        public DateTime? ProvisionalApprovedAtUtc { get; set; }
        /// <summary>
        /// Numeric Telegram user id of the super-admin who performed the provisional wallet credit.
        /// </summary>
        public long? ProvisionalApprovedByTelegramUserId { get; set; }
        /// <summary>
        /// UTC timestamp when HooshPay later confirmed a provisionally credited payment as officially paid.
        /// </summary>
        /// <remarks>
        /// A non-null value means the reconciliation audit log was already emitted. Repeated IPNs and manual checks
        /// must preserve this value and must not create another wallet ledger credit or another confirmation log.
        /// </remarks>
        public DateTime? ProviderConfirmedAfterProvisionalAtUtc { get; set; }
        /// <summary>Immutable wallet-charge origin type; historical rows default to owned. Tenant origin never grants owned referral rewards.</summary>
        public string WalletOriginBotType { get; set; } = BotInstanceTypes.Owned;
        /// <summary>Immutable numeric BotFather identity of a tenant-origin wallet invoice; null for legacy or owned rows.</summary>
        public long? WalletOriginTelegramBotId { get; set; }
        public string BotId { get; set; } = BotContextAccessor.DefaultBotId;
        public string BotUsername { get; set; } = BotContextAccessor.DefaultBotId;
        // Distinguishes wallet top-ups from tenant storefront orders during IPN settlement.
        public string PaymentPurpose { get; set; } = TenantBotPaymentPurposes.WalletCharge;
        public int? TenantBotOrderId { get; set; }
        public long? TenantOwnerTelegramUserId { get; set; }

        /// <summary>
        /// Creates a new local HooshPay payment row for charging a user's shared wallet balance.
        /// </summary>
        /// <param name="telegramUserId">Telegram user id whose wallet will be charged after payment confirmation.</param>
        /// <param name="amountToman">Wallet charge amount in toman, excluding the HooshPay buyer fee.</param>
        /// <param name="callbackUrl">IPN callback URL sent to HooshPay.</param>
        /// <param name="returnUrl">Telegram return URL used after the user leaves the gateway.</param>
        /// <param name="chatId">Optional chat id used for payment status messages.</param>
        /// <returns>Initialized pending payment row. The caller must add it to <see cref="UserDbContext.HooshPayPaymentInfos"/>.</returns>
        public static HooshPayPaymentInfo CreateWalletCharge(
            long telegramUserId,
            long amountToman,
            string callbackUrl,
            string returnUrl,
            long? chatId = null)
        {
            return new HooshPayPaymentInfo
            {
                OrderId = CreateOrderId(telegramUserId),
                AmountToman = amountToman,
                FeeMode = HooshPayFeeModes.Buyer,
                IpnCallbackUrl = callbackUrl,
                ReturnUrl = returnUrl,
                TelegramUserId = telegramUserId,
                ChatId = chatId ?? 0,
                BotId = BotContextAccessor.CurrentBotId,
                BotUsername = BotContextAccessor.CurrentBotUsername,
                PaymentPurpose = TenantBotPaymentPurposes.WalletCharge,
                PaymentStatus = HooshPayStatuses.Pending,
                CreatedAtUtc = DateTime.UtcNow
            };
        }

        /// <summary>
        /// Builds the public order id used for HooshPay wallet charge invoices created by the Telegram bot.
        /// </summary>
        /// <param name="telegramUserId">Telegram user id included in the order id for diagnostics.</param>
        /// <returns>Unique order id with <c>TelBotHoosh</c> prefix, UTC timestamp, user id, and random suffix.</returns>
        public static string CreateOrderId(long telegramUserId)
        {
            var suffix = Guid.NewGuid().ToString("N")[..8];
            return $"TelBotHoosh-{DateTime.UtcNow:yyyyMMddHHmmss}-{telegramUserId}-{suffix}";
        }

        /// <summary>
        /// Applies invoice data returned by create, get, or verify API calls without overwriting known values with blanks.
        /// </summary>
        /// <param name="data">Invoice data returned from HooshPay.</param>
        public void Apply(HooshPayInvoiceData data)
        {
            if (data == null)
                return;

            InvoiceUid = data.uid ?? InvoiceUid;
            AmountToman = data.amount == 0 ? AmountToman : data.amount;
            FeeMode = data.fee_mode ?? FeeMode;
            FeePercent = data.fee_percent == 0 ? FeePercent : data.fee_percent;
            FeeAmountToman = data.fee_amount == 0 ? FeeAmountToman : data.fee_amount;
            PayableAmountToman = data.payable_amount == 0 ? PayableAmountToman : data.payable_amount;
            MerchantCreditToman = data.merchant_credit == 0 ? MerchantCreditToman : data.merchant_credit;
            PaymentStatus = data.status ?? PaymentStatus;
            PaymentUrl = data.payment_url ?? PaymentUrl;
            TrackingCode = data.tracking_code ?? TrackingCode;
            PaidAtUtc = data.paid_at ?? PaidAtUtc;
            UpdatedAtUtc = DateTime.UtcNow;
        }

        /// <summary>
        /// Applies HooshPay webhook data to the local payment row.
        /// </summary>
        /// <param name="ipn">Verified HooshPay IPN payload.</param>
        public void Apply(HooshPayIpn ipn)
        {
            if (ipn == null)
                return;

            InvoiceUid = ipn.invoice ?? InvoiceUid;
            AmountToman = ipn.amount == 0 ? AmountToman : ipn.amount;
            PayableAmountToman = ipn.payable_amount == 0 ? PayableAmountToman : ipn.payable_amount;
            MerchantCreditToman = ipn.merchant_credit == 0 ? MerchantCreditToman : ipn.merchant_credit;
            FeeAmountToman = ipn.fee_amount == 0 ? FeeAmountToman : ipn.fee_amount;
            FeeMode = ipn.fee_mode ?? FeeMode;
            PaymentStatus = ipn.status ?? PaymentStatus;
            TrackingCode = ipn.tracking_code ?? TrackingCode;
            PaidAtUtc = ipn.paid_at ?? PaidAtUtc;
            UpdatedAtUtc = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// Host facade for HooshPay wallet charges and tenant storefront purchases, delegating HTTP work to <see cref="HooshPayGatewayClient"/>.
    /// </summary>
    /// <remarks>
    /// The adapter sends <c>X-API-KEY</c>, always requests <c>fee_mode = buyer</c>, validates <see cref="HooshPayAmountRules"/>
    /// before any outbound network call, and never automatically retries invoice creation or verification POSTs.
    /// </remarks>
    public class HooshPay
    {
        private readonly HooshPayGatewayClient _client;

        /// <summary>
        /// Creates a HooshPay client with a non-redirecting <see cref="HttpClient"/>.
        /// </summary>
        /// <param name="configuration">Application configuration containing HooshPay API settings.</param>
        public HooshPay(IConfiguration configuration)
            : this(configuration, null)
        {
        }

        /// <summary>
        /// Creates a HooshPay client with an injected HTTP client for runtime use or tests.
        /// </summary>
        /// <param name="configuration">Application configuration containing HooshPay API settings.</param>
        /// <param name="httpClient">Optional HTTP client used for HooshPay API calls.</param>
        public HooshPay(IConfiguration configuration, HttpClient httpClient)
        {
            var appConfig = configuration.Get<AppConfig>() ?? new AppConfig();
            var options = new HooshPayGatewayOptions(
                appConfig.HooshPayApiKey,
                appConfig.HooshPayBaseUrl,
                appConfig.HooshPayIpnUrl,
                appConfig.HooshPayReturnUrl);
            _client = new HooshPayGatewayClient(
                options,
                httpClient,
                () => TelegramUpdateLatencyScope.Current?.Measure(TelegramUpdateStage.ProviderRead));
        }

        /// <summary>
        /// Creates a HooshPay invoice.
        /// </summary>
        /// <param name="amountToman">Merchant amount in toman before buyer fee.</param>
        /// <param name="orderId">Local order id used to match IPN callbacks.</param>
        /// <param name="description">Invoice description visible in HooshPay.</param>
        /// <param name="callbackUrl">Optional IPN URL; configuration fallback is used when empty.</param>
        /// <param name="returnUrl">Optional Telegram return URL; configuration fallback is used when empty.</param>
        /// <param name="cancellationToken">Cancellation token for the HTTP call.</param>
        /// <returns>HooshPay invoice creation response containing uid, payment URL, fee, and status.</returns>
        /// <exception cref="ArgumentOutOfRangeException">
        /// Thrown before request construction when <paramref name="amountToman"/> is outside HooshPay's inclusive
        /// 50,000 through 1,000,000 toman provider range.
        /// </exception>
        public Task<HooshPayCreateInvoiceResponse> CreateInvoiceAsync(
            long amountToman,
            string orderId,
            string description,
            string callbackUrl = null,
            string returnUrl = null,
            CancellationToken cancellationToken = default)
            => _client.CreateInvoiceAsync(amountToman, orderId, description, callbackUrl, returnUrl, cancellationToken);

        /// <summary>
        /// Reads the latest invoice state from HooshPay.
        /// </summary>
        /// <param name="invoiceUid">HooshPay invoice uid.</param>
        /// <param name="cancellationToken">Cancellation token for the HTTP call.</param>
        /// <returns>Invoice response with the current gateway data.</returns>
        public Task<HooshPayInvoiceResponse> GetInvoiceAsync(
            string invoiceUid,
            CancellationToken cancellationToken = default)
            => _client.GetInvoiceAsync(invoiceUid, cancellationToken);

        /// <summary>
        /// Verifies an invoice and asks HooshPay whether the payment is paid.
        /// </summary>
        /// <param name="invoiceUid">HooshPay invoice uid.</param>
        /// <param name="cancellationToken">Cancellation token for the HTTP call.</param>
        /// <returns>Verification response including the boolean paid flag and invoice data.</returns>
        public Task<HooshPayVerifyResponse> VerifyInvoiceAsync(
            string invoiceUid,
            CancellationToken cancellationToken = default)
            => _client.VerifyInvoiceAsync(invoiceUid, cancellationToken);
    }
}
