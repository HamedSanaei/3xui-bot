using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Globalization;
using System.Linq;
using System.Net.Http;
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
    /// <summary>Existing users.db NOWPayments row retaining its historical Swapino name and original payment purpose.</summary>
    public class SwapinoPaymentInfo
    {
        [Key]
        public int Id { get; set; }
        public string OrderId { get; set; }
        public string ParentOrderId { get; set; }
        public string RootOrderId { get; set; }
        public int AttemptNo { get; set; } = 1;
        public string Result { get; set; }
        public string RawRequestJson { get; set; }
        public string RawResponseJson { get; set; }
        public string RawIpnJson { get; set; }
        public string IpnCallbackUrl { get; set; }
        public string SuccessUrl { get; set; }
        public string CancelUrl { get; set; }
        public long AmountToman { get; set; }
        public string BaseCurrency { get; set; } = "usdtbsc";
        public decimal BaseAmount { get; set; }
        public string PayCurrency { get; set; }
        public string InvoiceId { get; set; }
        public string InvoiceUrl { get; set; }
        public string PaymentId { get; set; }
        public string ParentPaymentId { get; set; }
        public string PaymentStatus { get; set; }
        public string PayAddress { get; set; }
        public string PayinHash { get; set; }
        public string PayoutHash { get; set; }
        public string OutcomeCurrency { get; set; }
        public decimal OutcomeAmount { get; set; }
        public decimal ActuallyPaid { get; set; }
        public decimal ActuallyPaidAtFiat { get; set; }
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAtUtc { get; set; }
        public DateTime? PaidAtUtc { get; set; }
        public DateTime? SettledAtUtc { get; set; }
        public bool IsAddedToBalance { get; set; }
        public long? BalanceBefore { get; set; }
        public long? BalanceAfter { get; set; }
        public long ChatId { get; set; }
        public long? TelMsgId { get; set; }
        public string ErrorCode { get; set; }
        public string ErrorMessage { get; set; }
        /// <summary>Immutable wallet-charge origin type; historical rows default to owned. Tenant origin never grants owned referral rewards.</summary>
        public string WalletOriginBotType { get; set; } = BotInstanceTypes.Owned;
        /// <summary>Immutable numeric BotFather identity of a tenant-origin wallet invoice; null for legacy or owned rows.</summary>
        public long? WalletOriginTelegramBotId { get; set; }
        public string BotId { get; set; } = BotContextAccessor.DefaultBotId;
        public string BotUsername { get; set; } = BotContextAccessor.DefaultBotId;
        public string PaymentPurpose { get; set; } = TenantBotPaymentPurposes.WalletCharge;
        public int? TenantBotOrderId { get; set; }
        public long? TenantOwnerTelegramUserId { get; set; }

        [NotMapped]
        public string Payment_Id
        {
            get => OrderId;
            set => OrderId = value;
        }

        [NotMapped]
        public string CallbackUrl
        {
            get => IpnCallbackUrl;
            set => IpnCallbackUrl = value;
        }

        [NotMapped]
        public long RialAmount
        {
            get => AmountToman;
            set => AmountToman = value;
        }

        [NotMapped]
        public double TronAmount
        {
            get => (double)OutcomeAmount;
            set => OutcomeAmount = Convert.ToDecimal(value);
        }

        [NotMapped]
        public double UsdtAmount
        {
            get => (double)BaseAmount;
            set => BaseAmount = Convert.ToDecimal(value);
        }

        [NotMapped]
        public bool IsAddedToBallance
        {
            get => IsAddedToBalance;
            set => IsAddedToBalance = value;
        }

        public long TelegramUserId { get; set; }

        [NotMapped]
        public string PayCurrencyDisplay => PayCurrency;

        public static SwapinoPaymentInfo CreateCryptoCharge(
            long telegramUserId,
            long tomanAmount,
            string callbackUrl,
            long? chatId = null,
            string baseCurrency = null,
            string parentOrderId = null,
            int attemptNo = 1)
        {
            var orderId = CreateTelBotOrderId(telegramUserId, attemptNo);
            return new SwapinoPaymentInfo
            {
                OrderId = orderId,
                ParentOrderId = parentOrderId,
                RootOrderId = parentOrderId ?? orderId,
                AttemptNo = attemptNo < 1 ? 1 : attemptNo,
                IpnCallbackUrl = callbackUrl,
                AmountToman = tomanAmount,
                BaseCurrency = string.IsNullOrWhiteSpace(baseCurrency) ? "usdtbsc" : baseCurrency,
                TelegramUserId = telegramUserId,
                ChatId = chatId ?? 0,
                BotId = BotContextAccessor.CurrentBotId,
                BotUsername = BotContextAccessor.CurrentBotUsername,
                CreatedAtUtc = DateTime.UtcNow,
                Result = new NowPaymentsPaymentRecordData().ToJson()
            };
        }

        public static string CreateTelBotOrderId(long telegramUserId, int attemptNo = 1)
        {
            var suffix = Guid.NewGuid().ToString("N")[..8];
            return $"TelBot-{DateTime.UtcNow:yyyyMMddHHmmss}-{telegramUserId}-{attemptNo}-{suffix}";
        }

        /// <summary>Projects the persisted partial crypto transfer for both Telegram display and settlement.</summary>
        /// <param name="data">Saved provider detail belonging to this exact wallet invoice.</param>
        /// <returns>Expected and received crypto units plus the conservative whole-toman offer, possibly zero.</returns>
        /// <remarks>Retains the original provider field precedence and fiat fallback. The returned amount
        /// is informational until rechecked on a fresh partially paid wallet invoice under its lease.</remarks>
        /// <example><code>var offer = payment.PartialQuote(payment.GetNowPaymentsData());</code></example>
        internal (decimal Expected, decimal Received, long Toman) PartialQuote(NowPaymentsPaymentRecordData data)
        {
            var expected = data.PayAmount > 0 ? data.PayAmount : Math.Max(0, OutcomeAmount);
            var received = data.ActuallyPaid > 0 ? data.ActuallyPaid :
                data.AmountReceived > 0 ? data.AmountReceived : Math.Max(0, ActuallyPaid);
            return (expected, received, NowPaymentsRateRules.PartialCreditToman(AmountToman, expected, received,
                BaseAmount == 0 ? data.PriceAmount : BaseAmount,
                ActuallyPaidAtFiat == 0 ? data.ActuallyPaidAtFiat : ActuallyPaidAtFiat));
        }

        /// <summary>Validates a NOWPayments detail lookup against the original local identifiers and crypto quote.</summary>
        /// <param name="data">Saved invoice metadata from this row before applying any remote response.</param>
        /// <param name="remote">Fresh, untrusted provider payment details, never a list item or cached success flag.</param>
        /// <returns>Verified for a full matching paid observation. Only <c>provider_not_paid</c> permits a
        /// matched pending or partial display. Other results must not be applied to the row.</returns>
        /// <remarks>Compares the original price in the quoted currency, not the toman principal or today's rate.
        /// A legacy wallet lookup by saved payment id may omit optional parent references. Tenant orders
        /// always require both order and invoice ids and a full transfer. This check has no side effects.</remarks>
        /// <example><code>var proof = payment.VerifyInquiry(payment.GetNowPaymentsData(), status);</code></example>
        public PaymentVerificationResult VerifyInquiry(NowPaymentsPaymentRecordData data, NowPaymentsPaymentStatusResult remote)
        {
            var direct = PaymentPurposePolicy.CanFulfillAsTenantDirectOrder(PaymentPurpose);
            if (data == null || remote == null || string.IsNullOrWhiteSpace(remote.payment_status) ||
                string.IsNullOrWhiteSpace(remote.payment_id) || string.IsNullOrWhiteSpace(OrderId) ||
                remote.price_amount <= 0 || string.IsNullOrWhiteSpace(remote.price_currency))
                return PaymentVerificationResult.Rejected("provider_response_invalid");

            var invoiceId = InvoiceId ?? data.InvoiceId;
            var paymentId = PaymentId ?? data.PaymentId;
            var price = BaseAmount > 0 ? BaseAmount : data.PriceAmount;
            var currency = BaseAmount > 0 ? BaseCurrency : data.PriceCurrency;
            if (price <= 0 || string.IsNullOrWhiteSpace(currency) ||
                (data.OrderId != null && data.OrderId != OrderId) ||
                (data.InvoiceId != null && data.InvoiceId != invoiceId) ||
                (data.PaymentId != null && data.PaymentId != paymentId) ||
                (data.PriceAmount > 0 && data.PriceAmount != price) ||
                (data.PriceCurrency != null && !string.Equals(data.PriceCurrency, currency, StringComparison.OrdinalIgnoreCase)))
                return PaymentVerificationResult.Rejected("stored_invoice_mismatch");

            // Before a payment id has been attached, only the full merchant/invoice pair can bind it.
            if ((direct || string.IsNullOrWhiteSpace(paymentId)) &&
                (string.IsNullOrWhiteSpace(invoiceId) || string.IsNullOrWhiteSpace(remote.order_id) ||
                 string.IsNullOrWhiteSpace(remote.invoice_id)))
                return PaymentVerificationResult.Rejected("provider_response_invalid");

            var result = NowPaymentsVerificationPolicy.VerifyEvidence(
                OrderId, invoiceId, paymentId, price, currency, remote.order_id, remote.invoice_id,
                remote.payment_id, remote.price_amount, remote.price_currency, remote.payment_status,
                remote.pay_amount, remote.actually_paid, requireFullCryptoTransfer: direct);
            // Do not import a "finished" label when the tenant transfer itself is insufficient.
            return !result.IsVerified && result.ErrorCode == "provider_not_paid" && NowPaymentsStatuses.IsPaid(remote.payment_status)
                ? PaymentVerificationResult.Rejected("provider_transfer_incomplete")
                : result;
        }

        /// <summary>Evaluates a signed NOWPayments notification with exactly the same contract as an inquiry.</summary>
        /// <param name="ipn">Provider payload after host verification of its signature; may still be incomplete.</param>
        /// <returns>A proof for this invoice only. A pending or rejected event never authorizes delivery.</returns>
        /// <remarks>Requires the original quote and, for direct orders, a full transfer in crypto units.
        /// Wallet partial settlement remains a separate explicit decision. Never applies the payload here.</remarks>
        /// <example><code>var result = payment.VerifyNotification(authenticatedIpn);</code></example>
        public PaymentVerificationResult VerifyNotification(NowPaymentsIpn ipn) =>
            VerifyInquiry(GetNowPaymentsData(), ipn == null ? null : new NowPaymentsPaymentStatusResult
            {
                order_id = ipn.order_id, invoice_id = ipn.invoice_id, payment_id = ipn.payment_id,
                price_amount = ipn.price_amount, price_currency = ipn.price_currency,
                payment_status = ipn.payment_status, pay_amount = ipn.pay_amount, actually_paid = ipn.actually_paid
            });

        /// <summary>Reads detached provider detail for the historical Swapino column layout.</summary>
        /// <returns>A mutable snapshot, empty when the JSON is missing or invalid. Never log its raw values.</returns>
        /// <remarks>Reading legacy metadata does not authorize a payment or modify the invoice.</remarks>
        /// <example><code>var data = payment.GetNowPaymentsData();</code></example>
        public NowPaymentsPaymentRecordData GetNowPaymentsData()
        {
            return NowPaymentsPaymentRecordData.FromJson(Result);
        }

        /// <summary>Projects matching NOWPayments data into the provider snapshot and queryable columns.</summary>
        /// <param name="data">Required local issue result or validated detail for this invoice and buyer.</param>
        /// <remarks>This mutates the row only. Preserve optional issued references before calling and save
        /// under the payment lease. Toman principal and wallet credit flags are not modified.</remarks>
        /// <example><code>payment.SetNowPaymentsData(matchedDetail);</code></example>
        public void SetNowPaymentsData(NowPaymentsPaymentRecordData data)
        {
            Result = data.ToJson();
            InvoiceId = data.InvoiceId;
            InvoiceUrl = data.InvoiceUrl;
            PaymentId = data.PaymentId;
            ParentPaymentId = data.ParentPaymentId;
            PaymentStatus = data.PaymentStatus;
            PayAddress = data.PayAddress;
            PayCurrency = data.PayCurrency;
            BaseCurrency = data.PriceCurrency ?? BaseCurrency;
            BaseAmount = data.PriceAmount == 0 ? BaseAmount : data.PriceAmount;
            OutcomeCurrency = data.OutcomeCurrency;
            OutcomeAmount = data.OutcomeAmount == 0 ? OutcomeAmount : data.OutcomeAmount;
            ActuallyPaid = data.ActuallyPaid == 0 ? ActuallyPaid : data.ActuallyPaid;
            ActuallyPaidAtFiat = data.ActuallyPaidAtFiat == 0 ? ActuallyPaidAtFiat : data.ActuallyPaidAtFiat;
            PayinHash = data.PayinHash;
            PayoutHash = data.PayoutHash;
            UpdatedAtUtc = DateTime.UtcNow;
        }

        public bool HasManualConfirmation()
        {
            if (string.IsNullOrWhiteSpace(RawResponseJson))
                return false;

            try
            {
                var token = JToken.Parse(RawResponseJson);
                return token["manual_confirmation"]?.Value<bool>() == true;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>Host facade binding NOWPayments configuration, quote provider, and telemetry to <see cref="NowPaymentsGatewayClient"/>.</summary>
    public class NowPayments
    {
        private readonly NowPaymentsGatewayClient _client;

        /// <summary>Creates a NOWPayments host client with a non-redirecting transport and default live quote helper.</summary>
        /// <param name="configuration">Host configuration containing NOWPayments credentials and fallback rate settings.</param>
        public NowPayments(IConfiguration configuration)
            : this(configuration, null, new DollarPriceHelper())
        {
        }

        /// <summary>Creates a NOWPayments host client with an injected HTTP client and default quote helper.</summary>
        /// <param name="configuration">Host configuration containing NOWPayments settings.</param>
        /// <param name="httpClient">Optional HTTP client whose ownership remains with the caller.</param>
        public NowPayments(IConfiguration configuration, HttpClient httpClient)
            : this(configuration, httpClient, new DollarPriceHelper())
        {
        }

        /// <summary>Binds the host settings, exchange-rate source and optional transport to one invoice client.</summary>
        /// <param name="configuration">Required application settings including provider credentials; do not log this object.</param>
        /// <param name="httpClient">Optional injected transport owned by the caller. Supply no automatic POST retry handler.</param>
        /// <param name="dollarPriceQuoteProvider">Required source of current USDT quotes normalized to toman.</param>
        /// <remarks>Construction reads configuration only. Rate queries and payment requests happen later.</remarks>
        /// <exception cref="ArgumentNullException">The rate provider is missing.</exception>
        /// <example><code>var gateway = new NowPayments(settings, transport, fixedRates);</code></example>
        internal NowPayments(
            IConfiguration configuration,
            HttpClient httpClient,
            IDollarPriceQuoteProvider dollarPriceQuoteProvider)
        {
            var appConfig = configuration.Get<AppConfig>() ?? new AppConfig();
            if (dollarPriceQuoteProvider == null)
                throw new ArgumentNullException(nameof(dollarPriceQuoteProvider));

            var options = new NowPaymentsGatewayOptions(
                appConfig.NowPaymentApiKey,
                appConfig.NowPaymentJwtToken,
                appConfig.NowPaymentEmail,
                appConfig.NowPaymentPassword,
                appConfig.NowpaymentIpnUrl,
                appConfig.NowpaymentSuccessUrl,
                appConfig.NowpaymentCancelUrl,
                appConfig.NowpaymentPriceCurrency,
                appConfig.NowpaymentPayCurrency,
                appConfig.NowpaymentUsdIrtFallbackPrice,
                appConfig.NowpaymentUsdIrtFallbackPriceUnit);

            _client = new NowPaymentsGatewayClient(
                options,
                async ct =>
                {
                    var quote = await dollarPriceQuoteProvider.NobitexUSDTIRTQuote(ct);
                    return quote == null
                        ? null
                        : new NowPaymentsRateQuote(quote.Price, quote.Source, quote.SourceUnit, quote.NormalizedUnit);
                },
                httpClient,
                () => TelegramUpdateLatencyScope.Current?.Measure(TelegramUpdateStage.ProviderRead));
        }

        /// <summary>Creates a unique order identifier for NOWPayments requests.</summary>
        /// <returns>Non-secret unique local order id.</returns>
        public static string CreateOrderId() => SwapinoPaymentInfo.CreateTelBotOrderId(0);

        /// <summary>Checks NOWPayments API health.</summary>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Provider status result.</returns>
        public Task<NowPaymentsStatusResult> GetApiStatusAsync(CancellationToken cancellationToken = default)
            => _client.GetApiStatusAsync(cancellationToken);

        /// <summary>Lists enabled NOWPayments currencies.</summary>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Available currency list.</returns>
        public Task<NowPaymentsCurrenciesResult> GetAvailableCurrenciesAsync(CancellationToken cancellationToken = default)
            => _client.GetAvailableCurrenciesAsync(cancellationToken);

        /// <summary>Reads the provider minimum amount between two currencies.</summary>
        /// <param name="currencyFrom">Source currency code.</param>
        /// <param name="currencyTo">Target currency code.</param>
        /// <param name="fiatEquivalent">Fiat equivalent currency code.</param>
        /// <param name="isFixedRate">Whether fixed-rate minimums should be queried.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Minimum amount response.</returns>
        public Task<NowPaymentsMinAmountResult> GetMinimumAmountAsync(
            string currencyFrom,
            string currencyTo,
            string fiatEquivalent = "usd",
            bool isFixedRate = true,
            CancellationToken cancellationToken = default)
            => _client.GetMinimumAmountAsync(currencyFrom, currencyTo, fiatEquivalent, isFixedRate, cancellationToken);

        /// <summary>Reads the normalized numeric minimum price amount for a currency pair.</summary>
        /// <param name="currencyFrom">Source currency code.</param>
        /// <param name="currencyTo">Target currency code.</param>
        /// <param name="fiatEquivalent">Fiat equivalent currency code.</param>
        /// <param name="isFixedRate">Whether fixed-rate minimums should be queried.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Minimum amount reported by NOWPayments.</returns>
        public Task<decimal> GetMinimumPriceAmountAsync(
            string currencyFrom,
            string currencyTo,
            string fiatEquivalent = "usd",
            bool isFixedRate = false,
            CancellationToken cancellationToken = default)
            => _client.GetMinimumPriceAmountAsync(currencyFrom, currencyTo, fiatEquivalent, isFixedRate, cancellationToken);

        /// <summary>Requests a conversion estimate between two currencies.</summary>
        /// <param name="amount">Positive source amount.</param>
        /// <param name="currencyFrom">Source currency code.</param>
        /// <param name="currencyTo">Target currency code.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Estimated output amount.</returns>
        public Task<NowPaymentsEstimateResult> GetEstimateAsync(
            decimal amount,
            string currencyFrom,
            string currencyTo,
            CancellationToken cancellationToken = default)
            => _client.GetEstimateAsync(amount, currencyFrom, currencyTo, cancellationToken);

        /// <summary>Creates one NOWPayments hosted invoice without automatic retry.</summary>
        /// <param name="tomanAmount">Positive amount in Iranian toman.</param>
        /// <param name="orderId">Unique persisted local order id.</param>
        /// <param name="orderDescription">Non-sensitive order description.</param>
        /// <param name="payCurrency">Optional crypto pay currency.</param>
        /// <param name="priceCurrency">Optional pricing currency.</param>
        /// <param name="successUrl">Optional success return URL.</param>
        /// <param name="cancelUrl">Optional cancel return URL.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Invoice response annotated with canonical local conversion metadata.</returns>
        public Task<NowPaymentsInvoiceResponse> CreateInvoiceAsync(
            long tomanAmount,
            string orderId,
            string orderDescription,
            string payCurrency = null,
            string priceCurrency = null,
            string successUrl = null,
            string cancelUrl = null,
            CancellationToken cancellationToken = default)
            => _client.CreateInvoiceAsync(tomanAmount, orderId, orderDescription, payCurrency, priceCurrency, successUrl, cancelUrl, cancellationToken);

        /// <summary>Creates one NOWPayments direct payment without automatic retry.</summary>
        /// <param name="tomanAmount">Positive amount in Iranian toman.</param>
        /// <param name="orderId">Unique persisted local order id.</param>
        /// <param name="orderDescription">Non-sensitive order description.</param>
        /// <param name="payCurrency">Optional crypto pay currency.</param>
        /// <param name="priceCurrency">Optional pricing currency.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Direct payment response annotated with canonical local conversion metadata.</returns>
        public Task<NowPaymentsPaymentResponse> CreatePaymentAsync(
            long tomanAmount,
            string orderId,
            string orderDescription,
            string payCurrency = null,
            string priceCurrency = null,
            CancellationToken cancellationToken = default)
            => _client.CreatePaymentAsync(tomanAmount, orderId, orderDescription, payCurrency, priceCurrency, cancellationToken);

        /// <summary>Reads the authoritative status of one NOWPayments payment id.</summary>
        /// <param name="paymentId">Provider payment id.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Current payment status.</returns>
        public Task<NowPaymentsPaymentStatusResult> GetPaymentStatusAsync(
            string paymentId,
            CancellationToken cancellationToken = default)
            => _client.GetPaymentStatusAsync(paymentId, cancellationToken);

        /// <summary>Searches recent merchant payments by saved invoice or order id.</summary>
        /// <param name="invoiceId">Optional persisted invoice id.</param>
        /// <param name="orderId">Optional persisted order id.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Authoritative payment status when found; otherwise null.</returns>
        public Task<NowPaymentsPaymentStatusResult> FindPaymentStatusByInvoiceOrOrderAsync(
            string invoiceId,
            string orderId,
            CancellationToken cancellationToken = default)
            => _client.FindPaymentStatusByInvoiceOrOrderAsync(invoiceId, orderId, cancellationToken);

        /// <summary>Quotes a wallet principal using a canonical toman rate without opening an invoice.</summary>
        /// <param name="tomanAmount">Positive wallet principal in whole Iranian toman.</param>
        /// <param name="priceTomanPerUsdt">Positive whole toman for one USDT; convert rial first.</param>
        /// <returns>The quoted USDT rounded to six decimals, with a minimum of 0.000001.</returns>
        /// <remarks>Midpoints round away from zero. No network lookup or wallet change occurs.</remarks>
        /// <exception cref="ArgumentException">The principal is not positive.</exception>
        /// <exception cref="NowPaymentsRateUnavailableException">No positive conversion rate was supplied.</exception>
        /// <example><code>var quote = NowPayments.ConvertTomanUsingCanonicalIrtPrice(200_000, 100_000);</code></example>
        internal static decimal ConvertTomanUsingCanonicalIrtPrice(long tomanAmount, long priceTomanPerUsdt)
        {
            if (tomanAmount <= 0)
                throw new ArgumentException("Amount must be greater than zero.", nameof(tomanAmount));
            if (priceTomanPerUsdt <= 0)
                throw new NowPaymentsRateUnavailableException();
            return NowPaymentsRateRules.ConvertTomanUsingCanonicalIrtPrice(tomanAmount, priceTomanPerUsdt);
        }

        /// <summary>Converts the optional fallback exchange rate to the same units as a live quote.</summary>
        /// <param name="configuredPrice">Configured whole currency units per USDT, or zero when disabled.</param>
        /// <param name="configuredUnit">Configured source unit interpreted by the domain policy; never inferred from magnitude.</param>
        /// <returns>Whole toman per USDT, or zero when no usable fallback exists.</returns>
        /// <remarks>Normalizes configuration only; a zero result must not be used as a divisor.</remarks>
        /// <example><code>var price = NowPayments.NormalizeConfiguredFallbackPriceIrt(1_000_000, "rial");</code></example>
        internal static long NormalizeConfiguredFallbackPriceIrt(long configuredPrice, string configuredUnit)
            => NowPaymentsRateRules.NormalizeConfiguredFallbackPriceIrt(configuredPrice, configuredUnit);
    }

    public class NowPaymentsSettlementResult
    {
        public NowPaymentsSettlementStatus Status { get; set; }
        public long BeforeBalance { get; set; }
        public long AfterBalance { get; set; }

        public static NowPaymentsSettlementResult Applied(long beforeBalance, long afterBalance)
        {
            return new NowPaymentsSettlementResult
            {
                Status = NowPaymentsSettlementStatus.Applied,
                BeforeBalance = beforeBalance,
                AfterBalance = afterBalance
            };
        }

        public static NowPaymentsSettlementResult AlreadyAdded(long balance)
        {
            return new NowPaymentsSettlementResult
            {
                Status = NowPaymentsSettlementStatus.AlreadyAdded,
                BeforeBalance = balance,
                AfterBalance = balance
            };
        }

        public static NowPaymentsSettlementResult NotFound()
        {
            return new NowPaymentsSettlementResult { Status = NowPaymentsSettlementStatus.PaymentNotFound };
        }

        public static NowPaymentsSettlementResult UserNotFound()
        {
            return new NowPaymentsSettlementResult { Status = NowPaymentsSettlementStatus.UserNotFound };
        }

        public static NowPaymentsSettlementResult InvalidAmount()
        {
            return new NowPaymentsSettlementResult { Status = NowPaymentsSettlementStatus.InvalidAmount };
        }

        /// <summary>
        /// Creates a result for a provider lookup that did not return a paid NOWPayments status.
        /// </summary>
        /// <returns>
        /// Settlement result indicating that no wallet credit or tenant fulfillment was applied because the provider
        /// status is still incomplete, failed, wrong-asset, or unavailable.
        /// </returns>
        public static NowPaymentsSettlementResult ProviderNotPaid()
        {
            return new NowPaymentsSettlementResult { Status = NowPaymentsSettlementStatus.ProviderNotPaid };
        }
    }

    /// <summary>
    /// Outcome categories returned by local NOWPayments settlement attempts.
    /// </summary>
    public enum NowPaymentsSettlementStatus
    {
        /// <summary>
        /// The payment was applied and the related wallet/order side effects were persisted.
        /// </summary>
        Applied,
        /// <summary>
        /// The payment had already been applied earlier and no duplicate side effects were created.
        /// </summary>
        AlreadyAdded,
        /// <summary>
        /// The requested payment row or tenant order could not be found.
        /// </summary>
        PaymentNotFound,
        /// <summary>
        /// The target credentials user could not be found.
        /// </summary>
        UserNotFound,
        /// <summary>
        /// The amount or local settlement request was invalid.
        /// </summary>
        InvalidAmount,
        /// <summary>
        /// NOWPayments did not report a paid status, so local settlement was intentionally skipped.
        /// </summary>
        ProviderNotPaid
    }
}
