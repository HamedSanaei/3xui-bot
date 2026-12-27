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

        public NowPaymentsPaymentRecordData GetNowPaymentsData()
        {
            return NowPaymentsPaymentRecordData.FromJson(Result);
        }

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

        internal static decimal ConvertTomanUsingCanonicalIrtPrice(long tomanAmount, long priceTomanPerUsdt)
        {
            if (tomanAmount <= 0)
                throw new ArgumentException("Amount must be greater than zero.", nameof(tomanAmount));
            if (priceTomanPerUsdt <= 0)
                throw new NowPaymentsRateUnavailableException();
            return NowPaymentsRateRules.ConvertTomanUsingCanonicalIrtPrice(tomanAmount, priceTomanPerUsdt);
        }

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
