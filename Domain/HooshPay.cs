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

        /// <summary>Checks a HooshPay Verify response against this invoice before recording a paid or pending status.</summary>
        /// <param name="verify">Official response for the saved provider UID. Missing or contradictory proof is rejected.</param>
        /// <param name="invoice">Optional separate GET response for older wallet flows. Its terms must agree too.</param>
        /// <returns>Verified for exact paid evidence only. Only <c>provider_not_paid</c> may describe a valid pending invoice.</returns>
        /// <remarks>The order, UID, whole-toman amount and buyer fee contract remain immutable. Updates the
        /// in-memory row only. Save accepted observations in users.db before invoking the original purpose's
        /// idempotent wallet or tenant workflow. A rejected result never authorizes credit, delivery or retry.</remarks>
        /// <example><code>var proof = payment.ObserveVerification(verify, invoice);</code></example>
        public PaymentVerificationResult ObserveVerification(HooshPayVerifyResponse verify, HooshPayInvoiceResponse invoice = null)
        {
            if (verify?.success != true || string.IsNullOrWhiteSpace(InvoiceUid) ||
                (invoice != null && (!invoice.success || invoice.data == null)))
                return PaymentVerificationResult.Rejected("provider_response_invalid");

            if (invoice != null)
            {
                // Never use the GET response to change the UID subsequently sent to Verify.
                var original = CheckInvoiceTerms(invoice.data, invoice.data.status, null);
                if (!original.IsVerified && original.ErrorCode != "provider_not_paid")
                    return original;
            }
            var data = verify.data ?? invoice?.data;
            var status = string.IsNullOrWhiteSpace(verify.status) ? data?.status : verify.status;
            if (data == null || string.IsNullOrWhiteSpace(status) ||
                HooshPayStatuses.IsPaid(status) != verify.paid ||
                (!string.IsNullOrWhiteSpace(verify.data?.status) && HooshPayStatuses.IsPaid(verify.data.status) != verify.paid))
                return PaymentVerificationResult.Rejected("provider_response_invalid");

            var result = CheckInvoiceTerms(data, status, verify.paid);
            if (result.IsVerified)
            {
                PaymentStatus = HooshPayStatuses.Paid;
                TrackingCode = data.tracking_code ?? TrackingCode;
                PaidAtUtc ??= data.paid_at ?? DateTime.UtcNow;
            }
            else if (result.ErrorCode == "provider_not_paid" && !PaidAtUtc.HasValue && !HooshPayStatuses.IsPaid(PaymentStatus))
                PaymentStatus = status;
            else
                return result;

            UpdatedAtUtc = DateTime.UtcNow;
            return result;
        }

        /// <summary>Validates a specific provider payload against the original invoice, not another provider response.</summary>
        /// <param name="data">Required untrusted data with UID and amounts in toman.</param>
        /// <param name="status">Provider payment status for this observation; absence cannot prove payment.</param>
        /// <param name="paid">Explicit Verify flag, or null for an informational GET.</param>
        /// <returns>Side-effect-free evidence for this row. A GET alone is never a settlement instruction.</returns>
        /// <remarks>Older invoices may omit the merchant order id, but never the saved UID or amount.</remarks>
        /// <example><code>var proof = CheckInvoiceTerms(invoice.data, invoice.data.status, null);</code></example>
        private PaymentVerificationResult CheckInvoiceTerms(HooshPayInvoiceData data, string status, bool? paid) =>
            HooshPayVerificationPolicy.VerifyEvidence(
                OrderId, InvoiceUid, AmountToman, FeeMode, PayableAmountToman, MerchantCreditToman,
                FeeAmountToman, FeePercent, providerSuccess: true,
                actualOrderId: data.order_id, actualInvoiceUid: data.uid, actualAmountToman: data.amount,
                actualFeeMode: data.fee_mode, actualPayableAmountToman: data.payable_amount,
                actualMerchantCreditToman: data.merchant_credit, actualFeeAmountToman: data.fee_amount,
                actualFeePercent: data.fee_percent, actualStatus: status,
                explicitPaidFlag: paid, requireStrictStoredFeeContract: true);

        /// <summary>
        /// Initializes the row from an issued invoice. Never use an unverified inquiry to replace its terms.
        /// </summary>
        /// <param name="data">Invoice data returned from HooshPay.</param>
        /// <remarks>Call only for the create response. Subsequent reads must compare against this issued
        /// contract before they can affect wallet or tenant fulfillment. The caller persists the initial row.</remarks>
        /// <example><code>payment.Apply(created.data);</code></example>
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
        /// <remarks>The host first checks the signature, invoice identity, original toman principal and fee
        /// contract. This mutates only the loaded invoice; save it under the payment lease before settlement.</remarks>
        /// <example><code>if (proof.IsVerified) payment.Apply(ipn);</code></example>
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
        /// <remarks>Pass only the saved invoice UID. A successful HTTP response alone cannot authorize a
        /// credit; compare it with the issued contract before settlement. Does not retry the provider POST.</remarks>
        /// <example><code>var verify = await gateway.VerifyInvoiceAsync(payment.InvoiceUid, token);</code></example>
        /// <exception cref="HooshPayApiException">The provider call failed or did not return readable evidence.</exception>
        /// <exception cref="OperationCanceledException">The caller cancelled verification.</exception>
        public Task<HooshPayVerifyResponse> VerifyInvoiceAsync(
            string invoiceUid,
            CancellationToken cancellationToken = default)
            => _client.VerifyInvoiceAsync(invoiceUid, cancellationToken);

        /// <summary>Checks an existing HooshPay invoice for wallet or operator flows without adopting untrusted terms.</summary>
        /// <param name="payment">Required local payment loaded after checking the operator or the original payer and bot.</param>
        /// <param name="cancellationToken">Cancels the detail GET and Verify call for this same saved UID.</param>
        /// <returns>Verified only for an exact paid observation. A mismatch, missing payload or transport failure never authorizes settlement.</returns>
        /// <remarks>Both calls use the stored uid. The caller saves the tracked row on an accepted observation
        /// before entering the original wallet or order gate. This helper cannot create an invoice or issue money.</remarks>
        /// <example><code>var proof = await hooshPay.CheckIssuedInvoiceAsync(payment, token);</code></example>
        /// <exception cref="OperationCanceledException">The caller cancelled a provider lookup.</exception>
        public async Task<PaymentVerificationResult> CheckIssuedInvoiceAsync(
            HooshPayPaymentInfo payment, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(payment?.InvoiceUid))
                return PaymentVerificationResult.Rejected("provider_invoice_uid_missing");
            var uid = payment.InvoiceUid;
            try
            {
                var invoice = await GetInvoiceAsync(uid, cancellationToken);
                if (invoice?.success != true || invoice.data == null ||
                    !string.Equals(invoice.data.uid, uid, StringComparison.Ordinal) || invoice.data.amount != payment.AmountToman)
                    return PaymentVerificationResult.Rejected("provider_invoice_mismatch");

                var verify = await VerifyInvoiceAsync(uid, cancellationToken);
                var proof = payment.ObserveVerification(verify, invoice);
                if (proof.IsVerified || proof.ErrorCode == "provider_not_paid")
                    payment.RawResponseJson = JsonConvert.SerializeObject(new { invoice, verify });
                return proof;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HooshPayApiException or HttpRequestException or OperationCanceledException)
            {
                // Transport errors may contain provider bodies or private URLs. Return only a fixed reason.
                return PaymentVerificationResult.Rejected("provider_inquiry_failed");
            }
        }
    }
}
