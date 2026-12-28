using System.Globalization;

namespace Adminbot.Domain.Payments;

/// <summary>Identifies the explicit monetary unit enforced by a payment gateway contract.</summary>
public enum PaymentCurrencyUnit
{
    /// <summary>Iranian toman (IRT), major local currency unit used by rial gateways and local wallets.</summary>
    Toman,

    /// <summary>Iranian rial (IRR), equal to one tenth of a toman; converted explicitly and never guessed by magnitude.</summary>
    Rial,

    /// <summary>Cryptocurrency quote unit such as USDT computed from a canonical IRT exchange rate.</summary>
    CryptoQuote
}

/// <summary>Classifies the immutable financial target of a persisted payment invoice.</summary>
/// <remarks>
/// Direct storefront orders and wallet top-ups share provider tables, so every settlement boundary must check
/// this classification before touching balances or provisioning accounts.
/// </remarks>
public enum PaymentPurposeKind
{
    /// <summary>Unrecognized or invalid purpose; fail closed and refuse settlement.</summary>
    Unknown,

    /// <summary>Global Telegram wallet credit (owned or tenant-origin top-up), never direct order fulfillment.</summary>
    WalletCharge,

    /// <summary>Direct tenant storefront purchase or renewal order, never convertible into a wallet charge.</summary>
    TenantDirectOrder
}

/// <summary>Represents the pure outcome of validating provider payment evidence against a saved local invoice.</summary>
/// <param name="IsVerified">True only when every provider identity, amount, currency, fee, and paid check passed.</param>
/// <param name="ErrorCode">Stable, secret-free rejection code when <paramref name="IsVerified"/> is false; otherwise null.</param>
/// <param name="RequiresManualReview">True when provider evidence indicates a paid/flagged order needing manual delivery review.</param>
public readonly record struct PaymentVerificationResult(bool IsVerified, string? ErrorCode, bool RequiresManualReview = false)
{
    /// <summary>Successful verification outcome with no error or manual-review hold.</summary>
    public static PaymentVerificationResult Verified => new(true, null, false);

    /// <summary>Creates a failed verification result carrying only a stable non-sensitive reason code.</summary>
    /// <param name="errorCode">Fixed machine-readable rejection reason; never a raw provider body or credential.</param>
    /// <param name="requiresManualReview">True when the provider requires operator delivery review instead of automatic settlement.</param>
    /// <returns>A fail-closed verification result that blocks automatic settlement.</returns>
    public static PaymentVerificationResult Rejected(string errorCode, bool requiresManualReview = false) =>
        new(false, errorCode, requiresManualReview);
}

/// <summary>Enforces strict isolation between wallet top-ups and direct tenant storefront orders.</summary>
/// <remarks>
/// Direct order payments must never be converted into customer wallet credits, and wallet charges must never
/// trigger storefront account fulfillment. Legacy pre-tenant rows without a purpose string are treated as wallet
/// charges only when the caller explicitly allows historical compatibility.
/// </remarks>
public static class PaymentPurposePolicy
{
    /// <summary>Canonical stored purpose marker for global wallet top-ups.</summary>
    public const string WalletChargePurpose = "wallet_charge";

    /// <summary>Canonical stored purpose marker for direct tenant storefront purchase or renewal orders.</summary>
    public const string TenantOrderPurpose = "tenant_order";

    /// <summary>Classifies a persisted payment purpose string without inferring from provider or bot fields.</summary>
    /// <param name="paymentPurpose">Stored purpose column from users.db; may be null on pre-tenant rows.</param>
    /// <param name="treatBlankAsLegacyWalletCharge">True to preserve historical wallet-charge compatibility for blank values.</param>
    /// <returns>The classified purpose, or <see cref="PaymentPurposeKind.Unknown"/> for any unrecognized token.</returns>
    /// <example><code>var kind = PaymentPurposePolicy.Classify(payment.PaymentPurpose);</code></example>
    public static PaymentPurposeKind Classify(string? paymentPurpose, bool treatBlankAsLegacyWalletCharge = true)
    {
        if (string.IsNullOrWhiteSpace(paymentPurpose))
            return treatBlankAsLegacyWalletCharge ? PaymentPurposeKind.WalletCharge : PaymentPurposeKind.Unknown;

        var trimmed = paymentPurpose.Trim();
        if (string.Equals(trimmed, WalletChargePurpose, StringComparison.OrdinalIgnoreCase))
            return PaymentPurposeKind.WalletCharge;
        if (string.Equals(trimmed, TenantOrderPurpose, StringComparison.OrdinalIgnoreCase))
            return PaymentPurposeKind.TenantDirectOrder;
        return PaymentPurposeKind.Unknown;
    }

    /// <summary>Determines whether a persisted payment may enter wallet-charge settlement (official, provisional, or partial).</summary>
    /// <param name="paymentPurpose">Stored payment purpose from the local provider row.</param>
    /// <param name="allowBlankLegacy">True when pre-tenant null/empty rows remain eligible for wallet credit.</param>
    /// <returns><c>true</c> only for wallet charges; always <c>false</c> for direct tenant orders and unknown purposes.</returns>
    /// <example><code>if (!PaymentPurposePolicy.CanSettleAsWalletCharge(payment.PaymentPurpose)) return;</code></example>
    public static bool CanSettleAsWalletCharge(string? paymentPurpose, bool allowBlankLegacy = true) =>
        Classify(paymentPurpose, allowBlankLegacy) == PaymentPurposeKind.WalletCharge;

    /// <summary>Determines whether a persisted payment may enter direct tenant-order fulfillment.</summary>
    /// <param name="paymentPurpose">Stored payment purpose from the local provider row.</param>
    /// <returns><c>true</c> strictly for <c>tenant_order</c>; wallet charges and blank values return <c>false</c>.</returns>
    /// <example><code>if (!PaymentPurposePolicy.CanFulfillAsTenantDirectOrder(payment.PaymentPurpose)) return;</code></example>
    public static bool CanFulfillAsTenantDirectOrder(string? paymentPurpose) =>
        Classify(paymentPurpose, treatBlankAsLegacyWalletCharge: false) == PaymentPurposeKind.TenantDirectOrder;
}

/// <summary>Pure Tetraminator amount bounds in Iranian toman.</summary>
public static class TetraminatorAmountRules
{
    /// <summary>Documented provider minimum invoice amount in Iranian toman.</summary>
    public const long ProviderMinimumToman = 50_000;

    /// <summary>Checks whether a requested invoice amount satisfies both provider and configured lower bounds.</summary>
    /// <param name="amountToman">Gross invoice amount in Iranian toman.</param>
    /// <param name="configuredMinimumToman">Configured floor in toman; values below the provider minimum are raised to 50,000.</param>
    /// <returns><c>true</c> when <paramref name="amountToman"/> meets the effective minimum.</returns>
    public static bool IsValid(long amountToman, long configuredMinimumToman = ProviderMinimumToman) =>
        amountToman >= Math.Max(ProviderMinimumToman, configuredMinimumToman);

    /// <summary>Validates a Tetraminator invoice amount before any outbound HTTP call is built.</summary>
    /// <param name="amountToman">Gross invoice amount in Iranian toman.</param>
    /// <param name="configuredMinimumToman">Optional configured lower bound in toman.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the amount is below the effective minimum.</exception>
    public static void EnsureValid(long amountToman, long configuredMinimumToman = ProviderMinimumToman)
    {
        var effectiveMin = Math.Max(ProviderMinimumToman, configuredMinimumToman);
        if (amountToman < effectiveMin)
        {
            throw new ArgumentOutOfRangeException(
                nameof(amountToman),
                amountToman,
                $"Tetraminator invoice amount must be at least {effectiveMin.ToString(CultureInfo.InvariantCulture)} toman.");
        }
    }
}

/// <summary>Pure HooshPay invoice amount bounds in Iranian toman.</summary>
public static class HooshPayAmountRules
{
    /// <summary>Smallest HooshPay invoice amount accepted by the provider, in Iranian toman.</summary>
    public const long MinimumAmountToman = 50_000;

    /// <summary>Largest HooshPay invoice amount accepted by the provider, in Iranian toman.</summary>
    public const long MaximumAmountToman = 1_000_000;

    /// <summary>Determines whether a base amount in Iranian toman lies within HooshPay's inclusive limits.</summary>
    /// <param name="amountToman">Base invoice amount in Iranian toman before the buyer-paid fee.</param>
    /// <returns><c>true</c> for 50,000 through 1,000,000 toman inclusive; otherwise <c>false</c>.</returns>
    public static bool IsValid(long amountToman) =>
        amountToman is >= MinimumAmountToman and <= MaximumAmountToman;

    /// <summary>Rejects an unsupported HooshPay amount before invoice creation reaches the network.</summary>
    /// <param name="amountToman">Base invoice amount in Iranian toman before buyer fee.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when outside 50,000..1,000,000 toman inclusive.</exception>
    public static void EnsureValid(long amountToman)
    {
        if (!IsValid(amountToman))
        {
            throw new ArgumentOutOfRangeException(
                nameof(amountToman),
                amountToman,
                $"HooshPay invoice amount must be between {MinimumAmountToman.ToString(CultureInfo.InvariantCulture)} and {MaximumAmountToman.ToString(CultureInfo.InvariantCulture)} toman inclusive.");
        }
    }
}

/// <summary>Pure UniquePay invoice amount bounds in Iranian toman.</summary>
public static class UniquePayAmountRules
{
    /// <summary>Exclusive UniquePay lower boundary in Iranian toman; amounts must be strictly greater.</summary>
    public const long ExclusiveMinimumAmountToman = 50_000;

    /// <summary>Determines whether a base amount in Iranian toman is strictly above UniquePay's exclusive minimum.</summary>
    /// <param name="amountToman">Base invoice amount in Iranian toman before gateway fees.</param>
    /// <returns><c>true</c> only when greater than 50,000 toman.</returns>
    public static bool IsValid(long amountToman) =>
        amountToman > ExclusiveMinimumAmountToman;

    /// <summary>Rejects an unsupported UniquePay amount before invoice creation reaches the network.</summary>
    /// <param name="amountToman">Base invoice amount in Iranian toman before gateway fees.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when 50,000 toman or less.</exception>
    public static void EnsureValid(long amountToman)
    {
        if (!IsValid(amountToman))
        {
            throw new ArgumentOutOfRangeException(
                nameof(amountToman),
                amountToman,
                $"UniquePay invoice amount must be greater than {ExclusiveMinimumAmountToman.ToString(CultureInfo.InvariantCulture)} toman.");
        }
    }
}

/// <summary>Pure AtlasPay base-amount bounds in Iranian toman.</summary>
public static class AtlasPayAmountRules
{
    /// <summary>Smallest supported AtlasPay order base amount in Iranian toman.</summary>
    public const long MinimumBaseAmountToman = 50_000;

    /// <summary>Largest supported AtlasPay order base amount in Iranian toman.</summary>
    public const long MaximumBaseAmountToman = 2_000_000;

    /// <summary>Determines whether a base amount in Iranian toman lies within AtlasPay's inclusive limits.</summary>
    /// <param name="amountToman">Order base amount in Iranian toman before provider unique/fee adjustments.</param>
    /// <returns><c>true</c> for 50,000 through 2,000,000 toman inclusive; otherwise <c>false</c>.</returns>
    public static bool IsValid(long amountToman) =>
        amountToman is >= MinimumBaseAmountToman and <= MaximumBaseAmountToman;
}

/// <summary>Pure canonical IRT-to-crypto conversion and explicit fallback-unit rules for NOWPayments.</summary>
/// <remarks>
/// Never infers rial versus toman from numeric magnitude. Every live quote must already declare canonical
/// <c>IRT</c>, and fallback configuration values are normalized strictly from their explicit unit token.
/// </remarks>
public static class NowPaymentsRateRules
{
    /// <summary>Calculates the existing proportional wallet offer from one verified NOWPayments observation.</summary>
    /// <param name="principalToman">Original wallet charge in positive whole toman, before conversion.</param>
    /// <param name="requested">Positive expected amount in the provider's transfer currency, or zero if unavailable.</param>
    /// <param name="transferred">Actual amount received in that same currency, or zero if unavailable.</param>
    /// <param name="quoted">Invoice price in its original quote currency; used only as a fallback pair.</param>
    /// <param name="receivedAtQuote">Received amount in the quote currency, not an exchange rate or percentage.</param>
    /// <returns>Whole toman rounded down and capped at principal, or zero without a positive pair.</returns>
    /// <remarks>This pure conversion is not authorization. Never combine a crypto numerator with a fiat
    /// denominator. The caller must prove a partial wallet state under the payment lease before credit.</remarks>
    /// <example><code>var offered = NowPaymentsRateRules.PartialCreditToman(100_000, 2, 1, 0, 0);</code></example>
    public static long PartialCreditToman(long principalToman, decimal requested, decimal transferred,
        decimal quoted, decimal receivedAtQuote)
    {
        if (principalToman <= 0) return 0;
        if (requested <= 0 || transferred <= 0)
            (requested, transferred) = (quoted, receivedAtQuote);
        if (requested <= 0 || transferred <= 0) return 0;
        if (transferred >= requested) return principalToman;
        return (long)decimal.Floor(principalToman * (transferred / requested));
    }

    /// <summary>Converts a positive Iranian toman amount using a canonical IRT-per-USDT exchange rate.</summary>
    /// <param name="tomanAmount">Positive local payment amount in Iranian toman.</param>
    /// <param name="priceTomanPerUsdt">Positive canonical exchange rate in Iranian toman per one USDT.</param>
    /// <returns>Quote amount rounded to six decimals away from zero, floored at <c>0.000001</c>.</returns>
    /// <remarks>Use the original major unit; do not pass rial or a tenant's markup as a conversion rate.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="tomanAmount"/> or <paramref name="priceTomanPerUsdt"/> is non-positive.</exception>
    /// <example><code>var usdt = NowPaymentsRateRules.ConvertTomanUsingCanonicalIrtPrice(1_000_000, 187_944);</code></example>
    public static decimal ConvertTomanUsingCanonicalIrtPrice(long tomanAmount, long priceTomanPerUsdt)
    {
        if (tomanAmount <= 0)
            throw new ArgumentOutOfRangeException(nameof(tomanAmount), "Amount must be greater than zero.");
        if (priceTomanPerUsdt <= 0)
            throw new ArgumentOutOfRangeException(nameof(priceTomanPerUsdt), "Canonical USDT/IRT price must be greater than zero.");

        var amount = Math.Round(
            tomanAmount / (decimal)priceTomanPerUsdt,
            6,
            MidpointRounding.AwayFromZero);
        return amount < 0.000001m ? 0.000001m : amount;
    }

    /// <summary>Normalizes a configured fallback USDT price into canonical Iranian toman using its explicit unit.</summary>
    /// <param name="configuredPrice">Configured positive numeric rate, or non-positive when disabled.</param>
    /// <param name="configuredUnit">Explicit unit name (<c>rial</c>/<c>irr</c>/<c>rls</c> or <c>irt</c>/<c>toman</c>); null defaults to legacy rial.</param>
    /// <returns>Normalized IRT rate per one USDT, or zero when disabled or when the unit is unknown.</returns>
    public static long NormalizeConfiguredFallbackPriceIrt(long configuredPrice, string? configuredUnit)
    {
        if (configuredPrice <= 0)
            return 0;

        return NormalizeFallbackUnitName(configuredUnit) switch
        {
            "rial" => decimal.ToInt64(decimal.Round(configuredPrice / 10m, 0, MidpointRounding.AwayFromZero)),
            "irt" => configuredPrice,
            _ => 0
        };
    }

    /// <summary>Canonicalizes the fallback unit label without guessing from numeric scale.</summary>
    /// <param name="configuredUnit">Configured unit string; blank preserves the historical rial default.</param>
    /// <returns><c>"rial"</c>, <c>"irt"</c>, or <c>"invalid"</c>.</returns>
    public static string NormalizeFallbackUnitName(string? configuredUnit)
    {
        if (string.IsNullOrWhiteSpace(configuredUnit))
            return "rial";

        return configuredUnit.Trim().ToLowerInvariant() switch
        {
            "rial" or "irr" or "rls" => "rial",
            "irt" or "toman" or "toman/irt" => "irt",
            _ => "invalid"
        };
    }
}

/// <summary>Pure Tetraminator inquiry verification against a persisted invoice.</summary>
public static class TetraminatorVerificationPolicy
{
    /// <summary>Checks whether a raw Tetraminator status represents the only documented paid outcome.</summary>
    /// <param name="status">Provider status string; null and unknown values return false.</param>
    /// <returns><c>true</c> only for exact case-insensitive <c>paid</c>.</returns>
    public static bool IsPaidStatus(string? status) =>
        string.Equals(status?.Trim(), "paid", StringComparison.OrdinalIgnoreCase);

    /// <summary>Verifies Tetraminator inquiry success, pay-id binding, exact toman amount, and paid status.</summary>
    /// <param name="expectedPayId">Provider pay id persisted during invoice creation.</param>
    /// <param name="expectedAmountToman">Local source-of-truth invoice amount in Iranian toman.</param>
    /// <param name="providerSuccess">Whether the provider envelope reported <c>status = true</c>.</param>
    /// <param name="actualPayId">Pay id echoed by the provider inquiry.</param>
    /// <param name="actualAmountToman">Amount in Iranian toman echoed by the provider inquiry.</param>
    /// <param name="actualStatus">Payment status returned by the provider inquiry.</param>
    /// <returns>Verified only when all checks match; otherwise a stable non-sensitive error code.</returns>
    public static PaymentVerificationResult VerifyInquiry(
        string? expectedPayId,
        long expectedAmountToman,
        bool providerSuccess,
        string? actualPayId,
        long actualAmountToman,
        string? actualStatus)
    {
        if (!providerSuccess || string.IsNullOrWhiteSpace(expectedPayId) || expectedAmountToman <= 0)
            return PaymentVerificationResult.Rejected("provider_inquiry_unsuccessful");

        if (!string.Equals(expectedPayId.Trim(), actualPayId?.Trim(), StringComparison.Ordinal))
            return PaymentVerificationResult.Rejected("provider_pay_id_mismatch");

        if (expectedAmountToman != actualAmountToman)
            return PaymentVerificationResult.Rejected("provider_amount_mismatch");

        if (!IsPaidStatus(actualStatus))
            return PaymentVerificationResult.Rejected("provider_not_paid");

        return PaymentVerificationResult.Verified;
    }
}

/// <summary>Pure HooshPay status and invoice/IPN evidence verification against a persisted invoice.</summary>
public static class HooshPayVerificationPolicy
{
    /// <summary>Checks whether a HooshPay status string equals <c>paid</c>.</summary>
    /// <param name="status">Provider status value.</param>
    /// <returns><c>true</c> only for case-insensitive <c>paid</c>.</returns>
    public static bool IsPaidStatus(string? status) =>
        string.Equals(status?.Trim(), "paid", StringComparison.OrdinalIgnoreCase);

    /// <summary>Checks whether a HooshPay status is a terminal non-paid failure.</summary>
    /// <param name="status">Provider status value.</param>
    /// <returns><c>true</c> for <c>expired</c>, <c>cancelled</c>, or <c>failed</c>.</returns>
    public static bool IsFinalFailureStatus(string? status) =>
        string.Equals(status?.Trim(), "expired", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status?.Trim(), "cancelled", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status?.Trim(), "failed", StringComparison.OrdinalIgnoreCase);

    /// <summary>Verifies signed HooshPay IPN or official verify/get evidence against a saved local invoice.</summary>
    /// <param name="expectedOrderId">Local order id saved on the invoice row.</param>
    /// <param name="expectedInvoiceUid">HooshPay invoice uid saved at creation, if already persisted.</param>
    /// <param name="expectedAmountToman">Local immutable base amount in Iranian toman.</param>
    /// <param name="expectedFeeMode">Saved fee mode (normally <c>buyer</c>).</param>
    /// <param name="expectedPayableAmountToman">Saved buyer payable amount in toman, or zero if not recorded yet.</param>
    /// <param name="expectedMerchantCreditToman">Saved merchant credit in toman, or zero if not recorded yet.</param>
    /// <param name="expectedFeeAmountToman">Saved gateway fee in toman, or zero if not recorded yet.</param>
    /// <param name="expectedFeePercent">Saved gateway fee percent, or zero if not recorded yet.</param>
    /// <param name="providerSuccess">True for verified signed IPN or provider <c>success = true</c> response.</param>
    /// <param name="actualOrderId">Order id reported by the provider payload, if present.</param>
    /// <param name="actualInvoiceUid">Invoice uid reported by the provider payload, if present.</param>
    /// <param name="actualAmountToman">Required positive base amount in whole toman, including on signed IPNs.</param>
    /// <param name="actualFeeMode">Fee mode reported by the provider payload.</param>
    /// <param name="actualPayableAmountToman">Buyer payable amount reported by the provider payload.</param>
    /// <param name="actualMerchantCreditToman">Merchant credit reported by the provider payload.</param>
    /// <param name="actualFeeAmountToman">Fee amount reported by the provider payload.</param>
    /// <param name="actualFeePercent">Fee percent reported by the provider payload (zero for IPN payloads that omit it).</param>
    /// <param name="actualStatus">Provider invoice status.</param>
    /// <param name="explicitPaidFlag">Optional boolean <c>paid</c> flag from <c>/verify</c>; null for IPN or <c>GET</c>.</param>
    /// <param name="requireStrictStoredFeeContract">True for authoritative <c>/verify</c> checks where all fee fields must match exactly.</param>
    /// <returns>Verified only when identity, amount, fee contract, and paid state all agree.</returns>
    /// <remarks>Authentication is a prerequisite, not confirmation of an omitted amount. At least one
    /// issued reference must match; all supplied original references must agree. Older signed callbacks
    /// can omit optional fee details but never substitute negative amounts or alter recorded fees.</remarks>
    /// <example><code>var result = HooshPayVerificationPolicy.VerifyEvidence("order", "uid", 100_000,
    /// "buyer", 102_000, 100_000, 2_000, 2m, true, "order", "uid", 100_000, "buyer",
    /// 102_000, 100_000, 2_000, 2m, "paid");</code></example>
    public static PaymentVerificationResult VerifyEvidence(
        string? expectedOrderId,
        string? expectedInvoiceUid,
        long expectedAmountToman,
        string? expectedFeeMode,
        long expectedPayableAmountToman,
        long expectedMerchantCreditToman,
        long expectedFeeAmountToman,
        decimal expectedFeePercent,
        bool providerSuccess,
        string? actualOrderId,
        string? actualInvoiceUid,
        long actualAmountToman,
        string? actualFeeMode,
        long actualPayableAmountToman,
        long actualMerchantCreditToman,
        long actualFeeAmountToman,
        decimal actualFeePercent,
        string? actualStatus,
        bool? explicitPaidFlag = null,
        bool requireStrictStoredFeeContract = false)
    {
        if (!providerSuccess || expectedAmountToman <= 0)
            return PaymentVerificationResult.Rejected("provider_response_invalid");

        if (!string.IsNullOrWhiteSpace(expectedOrderId) &&
            !string.IsNullOrWhiteSpace(actualOrderId) &&
            !string.Equals(expectedOrderId.Trim(), actualOrderId.Trim(), StringComparison.Ordinal))
        {
            return PaymentVerificationResult.Rejected("provider_order_id_mismatch");
        }

        if (!string.IsNullOrWhiteSpace(expectedInvoiceUid) &&
            (requireStrictStoredFeeContract
                ? !string.Equals(expectedInvoiceUid.Trim(), actualInvoiceUid?.Trim(), StringComparison.Ordinal)
                : !string.IsNullOrWhiteSpace(actualInvoiceUid) &&
                  !string.Equals(expectedInvoiceUid.Trim(), actualInvoiceUid.Trim(), StringComparison.Ordinal)))
        {
            return PaymentVerificationResult.Rejected("provider_invoice_uid_mismatch");
        }

        // Matching optional echoes are useful only when at least one identifier actually bound the event.
        if ((string.IsNullOrWhiteSpace(expectedOrderId) || string.IsNullOrWhiteSpace(actualOrderId)) &&
            (string.IsNullOrWhiteSpace(expectedInvoiceUid) || string.IsNullOrWhiteSpace(actualInvoiceUid)))
            return PaymentVerificationResult.Rejected("provider_response_invalid");
        if (actualAmountToman != expectedAmountToman)
            return PaymentVerificationResult.Rejected("provider_amount_mismatch");
        if (actualPayableAmountToman < 0 || actualMerchantCreditToman < 0 || actualFeeAmountToman < 0 || actualFeePercent < 0)
            return PaymentVerificationResult.Rejected("provider_fee_mismatch");

        if (!string.IsNullOrWhiteSpace(expectedFeeMode) &&
            (requireStrictStoredFeeContract
                ? !string.Equals(expectedFeeMode.Trim(), actualFeeMode?.Trim(), StringComparison.OrdinalIgnoreCase)
                : !string.IsNullOrWhiteSpace(actualFeeMode) &&
                  !string.Equals(expectedFeeMode.Trim(), actualFeeMode.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            return PaymentVerificationResult.Rejected("provider_fee_mismatch");
        }

        if (requireStrictStoredFeeContract)
        {
            if (actualPayableAmountToman != expectedPayableAmountToman ||
                actualMerchantCreditToman != expectedMerchantCreditToman ||
                actualFeeAmountToman != expectedFeeAmountToman ||
                actualFeePercent != expectedFeePercent)
            {
                return PaymentVerificationResult.Rejected("provider_fee_mismatch");
            }
        }
        else
        {
            if ((expectedPayableAmountToman > 0 && actualPayableAmountToman > 0 && actualPayableAmountToman != expectedPayableAmountToman) ||
                (expectedMerchantCreditToman > 0 && actualMerchantCreditToman > 0 && actualMerchantCreditToman != expectedMerchantCreditToman) ||
                (expectedFeeAmountToman > 0 && actualFeeAmountToman > 0 && actualFeeAmountToman != expectedFeeAmountToman))
            {
                return PaymentVerificationResult.Rejected("provider_fee_mismatch");
            }
        }

        if (!IsPaidStatus(actualStatus) || explicitPaidFlag == false)
            return PaymentVerificationResult.Rejected("provider_not_paid");

        return PaymentVerificationResult.Verified;
    }
}

/// <summary>Pure UniquePay inquiry verification covering identity, currency, fee-payer equation, and paid flag.</summary>
public static class UniquePayVerificationPolicy
{
    /// <summary>Checks whether a local UniquePay status is exact case-insensitive <c>paid</c>.</summary>
    /// <param name="status">Local payment status.</param>
    /// <returns><c>true</c> only for <c>paid</c>.</returns>
    public static bool IsPaidStatus(string? status) =>
        string.Equals(status?.Trim(), "paid", StringComparison.OrdinalIgnoreCase);

    /// <summary>Checks whether a local UniquePay status is terminal and must stop automatic polling.</summary>
    /// <param name="status">Local payment status.</param>
    /// <returns><c>true</c> for <c>failed</c>, <c>expired</c>, or <c>cancelled</c>.</returns>
    public static bool IsTerminalStatus(string? status) =>
        string.Equals(status?.Trim(), "failed", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status?.Trim(), "expired", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status?.Trim(), "cancelled", StringComparison.OrdinalIgnoreCase);

    /// <summary>Maps optional provider lifecycle flags/strings to a terminal non-paid local status.</summary>
    /// <param name="isPaid">Provider paid flag; paid invoices never map to a terminal failure.</param>
    /// <param name="isExpired">Optional provider expiry flag.</param>
    /// <param name="isCancelled">Optional British-spelling cancellation flag.</param>
    /// <param name="isCanceled">Optional American-spelling cancellation flag.</param>
    /// <param name="paymentStatus">Optional provider <c>paymentStatus</c> text.</param>
    /// <param name="providerStatus">Optional provider <c>status</c> text.</param>
    /// <returns><c>"expired"</c>, <c>"cancelled"</c>, <c>"failed"</c>, or null while pending.</returns>
    public static string? MapProviderTerminalStatus(
        bool isPaid,
        bool? isExpired,
        bool? isCancelled,
        bool? isCanceled,
        string? paymentStatus,
        string? providerStatus)
    {
        if (isPaid) return null;
        if (isExpired == true) return "expired";
        if (isCancelled == true || isCanceled == true) return "cancelled";

        var status = (paymentStatus ?? providerStatus)?.Trim();
        if (string.Equals(status, "expired", StringComparison.OrdinalIgnoreCase)) return "expired";
        if (string.Equals(status, "cancelled", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(status, "canceled", StringComparison.OrdinalIgnoreCase))
        {
            return "cancelled";
        }
        if (string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(status, "rejected", StringComparison.OrdinalIgnoreCase))
        {
            return "failed";
        }
        return null;
    }

    /// <summary>Verifies UniquePay inquiry identity, toman currency, fee rounding, payable equation, and paid flag.</summary>
    /// <param name="expectedHashId">Immutable merchant hash saved before invoice creation.</param>
    /// <param name="expectedRefId">Optional create-time provider reference persisted after creation.</param>
    /// <param name="expectedBaseAmountToman">Local source-of-truth base amount in Iranian toman.</param>
    /// <param name="expectedFeePercent">Snapshotted fee percentage (normally 12).</param>
    /// <param name="providerSuccess">Provider envelope <c>status</c>.</param>
    /// <param name="providerCode">Provider envelope <c>code</c>; must equal 200.</param>
    /// <param name="hasInvoice">Whether the response included an invoice object.</param>
    /// <param name="actualHashId">Merchant hash echo, optional when a provider reference was already saved.</param>
    /// <param name="actualRefId">Optional provider reference in the envelope; it cannot override a different invoice id.</param>
    /// <param name="actualInvoiceId">Invoice id, required when the root reference is absent.</param>
    /// <param name="actualCurrency">Provider currency token (<c>IRT</c> or <c>toman</c>).</param>
    /// <param name="actualFeePayer">Provider fee payer (<c>user</c>/<c>buyer</c> or <c>owner</c>).</param>
    /// <param name="actualAmountToman">Provider reported <c>amount</c> in toman.</param>
    /// <param name="actualFeeToman">Provider reported <c>fee</c> in toman.</param>
    /// <param name="actualPayableAmountToman">Optional live <c>payableAmount</c> in toman.</param>
    /// <param name="actualUniqueAmountToman">Optional live <c>uniqueAmount</c> in toman.</param>
    /// <param name="actualIsPaid">Authoritative <c>isPaid</c> boolean.</param>
    /// <returns>Verified only when every invariant matches; otherwise a stable non-sensitive error code.</returns>
    /// <remarks>Bind to saved evidence, never a reference copied out of this response. No state or balance changes.</remarks>
    /// <example><code>var check = UniquePayVerificationPolicy.VerifyInquiry("h1", "r1", 100000, 12m,
    ///     true, 200, true, null, null, "r1", "IRT", "user", 100000, 12000, 112500, 500, true);</code></example>
    public static PaymentVerificationResult VerifyInquiry(
        string? expectedHashId,
        string? expectedRefId,
        long expectedBaseAmountToman,
        decimal expectedFeePercent,
        bool providerSuccess,
        int providerCode,
        bool hasInvoice,
        string? actualHashId,
        string? actualRefId,
        string? actualInvoiceId,
        string? actualCurrency,
        string? actualFeePayer,
        long actualAmountToman,
        long actualFeeToman,
        long? actualPayableAmountToman,
        long? actualUniqueAmountToman,
        bool actualIsPaid)
    {
        if (!providerSuccess || providerCode != 200 || !hasInvoice || expectedBaseAmountToman <= 0)
            return PaymentVerificationResult.Rejected("provider_inquiry_unsuccessful");

        if (string.IsNullOrWhiteSpace(expectedHashId) ||
            (!string.IsNullOrWhiteSpace(actualHashId) &&
             !string.Equals(expectedHashId.Trim(), actualHashId.Trim(), StringComparison.Ordinal)))
        {
            return PaymentVerificationResult.Rejected("provider_hash_id_mismatch");
        }

        var rootId = actualRefId?.Trim();
        var nestedId = actualInvoiceId?.Trim();
        if (!string.IsNullOrEmpty(rootId) && !string.IsNullOrEmpty(nestedId) &&
            !string.Equals(rootId, nestedId, StringComparison.Ordinal))
            return PaymentVerificationResult.Rejected("provider_ref_id_mismatch");

        var invoiceId = !string.IsNullOrEmpty(nestedId) ? nestedId : rootId;
        if (string.IsNullOrEmpty(invoiceId) ||
            (string.IsNullOrWhiteSpace(expectedRefId) && string.IsNullOrWhiteSpace(actualHashId)))
            return PaymentVerificationResult.Rejected("provider_invoice_identity_missing");
        if (!string.IsNullOrWhiteSpace(expectedRefId) &&
            !string.Equals(expectedRefId.Trim(), invoiceId, StringComparison.Ordinal))
            return PaymentVerificationResult.Rejected("provider_ref_id_mismatch");

        var currency = actualCurrency?.Trim();
        if (!string.Equals(currency, "IRT", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(currency, "toman", StringComparison.OrdinalIgnoreCase))
        {
            return PaymentVerificationResult.Rejected("provider_currency_mismatch");
        }

        var feePayer = actualFeePayer?.Trim();
        var legacyBuyerPaysFee = string.Equals(feePayer, "buyer", StringComparison.OrdinalIgnoreCase);
        var userPaysFee = string.Equals(feePayer, "user", StringComparison.OrdinalIgnoreCase);
        var buyerPaysFee = legacyBuyerPaysFee || userPaysFee;
        var ownerPaysFee = string.Equals(feePayer, "owner", StringComparison.OrdinalIgnoreCase);
        if (!buyerPaysFee && !ownerPaysFee)
            return PaymentVerificationResult.Rejected("provider_fee_payer_mismatch");

        var expectedFee = decimal.Round(
            expectedBaseAmountToman * expectedFeePercent / 100m,
            decimals: 0,
            MidpointRounding.AwayFromZero);
        if (Math.Abs(actualFeeToman - expectedFee) > 1m)
            return PaymentVerificationResult.Rejected("provider_fee_mismatch");

        var hasPayableAmount = actualPayableAmountToman.HasValue;
        var hasUniqueAmount = actualUniqueAmountToman.HasValue;
        if (userPaysFee || hasPayableAmount || hasUniqueAmount)
        {
            if (actualAmountToman != expectedBaseAmountToman)
                return PaymentVerificationResult.Rejected("provider_base_amount_mismatch");
            if (!hasPayableAmount || !hasUniqueAmount || actualUniqueAmountToman!.Value < 0)
                return PaymentVerificationResult.Rejected("provider_payable_amount_mismatch");

            var expectedPayableAmount = (decimal)expectedBaseAmountToman +
                                        (buyerPaysFee ? actualFeeToman : 0L) +
                                        actualUniqueAmountToman.Value;
            if (actualPayableAmountToman!.Value != expectedPayableAmount)
                return PaymentVerificationResult.Rejected("provider_payable_amount_mismatch");
        }
        else
        {
            var providerBaseAmount = legacyBuyerPaysFee
                ? actualAmountToman - actualFeeToman
                : actualAmountToman;
            if (providerBaseAmount != expectedBaseAmountToman)
                return PaymentVerificationResult.Rejected("provider_base_amount_mismatch");
        }

        if (!actualIsPaid)
            return PaymentVerificationResult.Rejected("provider_not_paid");

        return PaymentVerificationResult.Verified;
    }
}

/// <summary>Pure AtlasPay status classification and automatic-settlement evidence verification.</summary>
public static class AtlasPayVerificationPolicy
{
    private static readonly HashSet<string> SuccessStatuses = new(StringComparer.OrdinalIgnoreCase) { "confirmed", "settled" };
    private static readonly HashSet<string> TerminalStatuses = new(StringComparer.OrdinalIgnoreCase) { "rejected", "expired", "cancelled" };
    private static readonly HashSet<string> PendingStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "awaiting_payment", "admin_review", "underpaid_review", "underpaid_awaiting_remainder"
    };

    /// <summary>Returns whether the provider status represents confirmed/settled payment.</summary>
    /// <param name="value">Provider status text.</param>
    /// <returns><c>true</c> for <c>confirmed</c> or <c>settled</c>.</returns>
    public static bool IsSuccessStatus(string? value) => !string.IsNullOrWhiteSpace(value) && SuccessStatuses.Contains(value);

    /// <summary>Returns whether the provider status represents a terminal non-paid state.</summary>
    /// <param name="value">Provider status text.</param>
    /// <returns><c>true</c> for <c>rejected</c>, <c>expired</c>, or <c>cancelled</c>.</returns>
    public static bool IsTerminalStatus(string? value) => !string.IsNullOrWhiteSpace(value) && TerminalStatuses.Contains(value);

    /// <summary>Returns whether the provider status represents a known in-progress state.</summary>
    /// <param name="value">Provider status text.</param>
    /// <returns><c>true</c> for known awaiting/review pending statuses.</returns>
    public static bool IsPendingStatus(string? value) => !string.IsNullOrWhiteSpace(value) && PendingStatuses.Contains(value);

    /// <summary>Returns whether the provider status belongs to the documented AtlasPay status vocabulary.</summary>
    /// <param name="value">Provider status text.</param>
    /// <returns><c>true</c> for known success, terminal, or pending values.</returns>
    public static bool IsKnownStatus(string? value) => IsSuccessStatus(value) || IsTerminalStatus(value) || IsPendingStatus(value);

    /// <summary>Verifies AtlasPay inquiry/verify fields before allowing automatic settlement.</summary>
    /// <param name="expectedProviderOrderId">Immutable provider order id saved after creation.</param>
    /// <param name="expectedMerchantOrderRef">Immutable merchant order reference generated before creation.</param>
    /// <param name="expectedTrackingCode">Optional tracking code persisted after creation.</param>
    /// <param name="expectedTotalAmountToman">Immutable total transfer amount in Iranian toman from creation.</param>
    /// <param name="providerSuccess">Provider response <c>success</c> flag.</param>
    /// <param name="actualOrderId">Provider order id returned by inquiry/verify.</param>
    /// <param name="actualMerchantOrderRef">Merchant reference returned by inquiry/verify.</param>
    /// <param name="actualTrackingCode">Tracking code returned by inquiry/verify.</param>
    /// <param name="actualTotalAmountToman">Total amount in Iranian toman returned by inquiry/verify.</param>
    /// <param name="actualStatus">Provider order status.</param>
    /// <param name="actualPaid">Optional boolean <c>paid</c> flag (required on verify responses).</param>
    /// <param name="requiresManualDelivery">Provider flag routing ambiguous/manual cases to operator review.</param>
    /// <returns>Verified only when safe for automatic settlement; flags <see cref="PaymentVerificationResult.RequiresManualReview"/> when required.</returns>
    public static PaymentVerificationResult VerifyAutomaticSettlement(
        int? expectedProviderOrderId,
        string? expectedMerchantOrderRef,
        string? expectedTrackingCode,
        long? expectedTotalAmountToman,
        bool providerSuccess,
        int actualOrderId,
        string? actualMerchantOrderRef,
        string? actualTrackingCode,
        long actualTotalAmountToman,
        string? actualStatus,
        bool? actualPaid,
        bool requiresManualDelivery)
    {
        if (!providerSuccess)
            return PaymentVerificationResult.Rejected("provider_response_invalid");
        if (!expectedProviderOrderId.HasValue || actualOrderId != expectedProviderOrderId.Value)
            return PaymentVerificationResult.Rejected("provider_order_id_mismatch");
        if (!string.Equals(actualMerchantOrderRef, expectedMerchantOrderRef, StringComparison.Ordinal))
            return PaymentVerificationResult.Rejected("merchant_order_ref_mismatch");
        if (!string.IsNullOrWhiteSpace(actualTrackingCode) &&
            !string.IsNullOrWhiteSpace(expectedTrackingCode) &&
            !string.Equals(actualTrackingCode, expectedTrackingCode, StringComparison.Ordinal))
        {
            return PaymentVerificationResult.Rejected("tracking_code_mismatch");
        }
        if (!expectedTotalAmountToman.HasValue || actualTotalAmountToman != expectedTotalAmountToman.Value)
            return PaymentVerificationResult.Rejected("total_amount_mismatch");
        if (!IsKnownStatus(actualStatus))
            return PaymentVerificationResult.Rejected("unknown_provider_status");

        var successful = IsSuccessStatus(actualStatus) && actualPaid != false;
        if (requiresManualDelivery && (successful || actualPaid == true))
            return PaymentVerificationResult.Rejected("requires_manual_delivery", requiresManualReview: true);
        if (!successful)
            return PaymentVerificationResult.Rejected("provider_not_paid");

        return PaymentVerificationResult.Verified;
    }
}

/// <summary>Pure NOWPayments status classification and IPN/inquiry identity and amount verification.</summary>
public static class NowPaymentsVerificationPolicy
{
    /// <summary>Checks whether a NOWPayments status permits full settlement (<c>finished</c>, <c>confirmed</c>, or <c>sending</c>).</summary>
    /// <param name="status">Raw provider payment status.</param>
    /// <returns><c>true</c> only for full paid statuses; <c>partially_paid</c> and pending/failed states return <c>false</c>.</returns>
    public static bool IsPaidStatus(string? status) =>
        string.Equals(status, "finished", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status, "confirmed", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status, "sending", StringComparison.OrdinalIgnoreCase);

    /// <summary>Checks whether a NOWPayments status equals <c>partially_paid</c>.</summary>
    /// <param name="status">Raw provider payment status.</param>
    /// <returns><c>true</c> only for <c>partially_paid</c>.</returns>
    public static bool IsPartiallyPaidStatus(string? status) =>
        string.Equals(status, "partially_paid", StringComparison.OrdinalIgnoreCase);

    /// <summary>Checks whether a NOWPayments status is a terminal non-paid failure.</summary>
    /// <param name="status">Raw provider payment status.</param>
    /// <returns><c>true</c> for <c>failed</c>, <c>refunded</c>, or <c>expired</c>.</returns>
    public static bool IsFinalFailureStatus(string? status) =>
        string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status, "refunded", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status, "expired", StringComparison.OrdinalIgnoreCase);

    /// <summary>Verifies NOWPayments IPN or status-API identity, quoted price/currency, and paid status.</summary>
    /// <param name="expectedOrderId">Local order id saved on the payment row.</param>
    /// <param name="expectedInvoiceId">Provider invoice id saved at creation, if present.</param>
    /// <param name="expectedPaymentId">Provider payment id if already bound on the payment row.</param>
    /// <param name="expectedPriceAmount">Immutable quoted price amount in <paramref name="expectedPriceCurrency"/>.</param>
    /// <param name="expectedPriceCurrency">Immutable quoted price currency (e.g. <c>usdtbsc</c>).</param>
    /// <param name="actualOrderId">Order id reported by the provider.</param>
    /// <param name="actualInvoiceId">Invoice id reported by the provider.</param>
    /// <param name="actualPaymentId">Payment id reported by the provider.</param>
    /// <param name="actualPriceAmount">Price amount reported by the provider.</param>
    /// <param name="actualPriceCurrency">Price currency reported by the provider.</param>
    /// <param name="actualStatus">Provider payment status.</param>
    /// <param name="actualPayAmount">Optional expected crypto pay amount for strict full-payment checks.</param>
    /// <param name="actuallyPaid">Optional actual crypto paid amount for strict full-payment checks.</param>
    /// <param name="requireFullCryptoTransfer">True when strict recovery requires <c>actually_paid &gt;= pay_amount</c>.</param>
    /// <returns>Verified only when identity, quote, and status agree; otherwise a stable non-sensitive error code.</returns>
    public static PaymentVerificationResult VerifyEvidence(
        string? expectedOrderId,
        string? expectedInvoiceId,
        string? expectedPaymentId,
        decimal expectedPriceAmount,
        string? expectedPriceCurrency,
        string? actualOrderId,
        string? actualInvoiceId,
        string? actualPaymentId,
        decimal actualPriceAmount,
        string? actualPriceCurrency,
        string? actualStatus,
        decimal actualPayAmount = 0m,
        decimal actuallyPaid = 0m,
        bool requireFullCryptoTransfer = false)
    {
        if (!string.IsNullOrWhiteSpace(expectedOrderId) &&
            !string.IsNullOrWhiteSpace(actualOrderId) &&
            !string.Equals(expectedOrderId.Trim(), actualOrderId.Trim(), StringComparison.Ordinal))
        {
            return PaymentVerificationResult.Rejected("provider_order_id_mismatch");
        }

        if (!string.IsNullOrWhiteSpace(expectedInvoiceId) &&
            !string.IsNullOrWhiteSpace(actualInvoiceId) &&
            !string.Equals(expectedInvoiceId.Trim(), actualInvoiceId.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return PaymentVerificationResult.Rejected("provider_invoice_id_mismatch");
        }

        if (!string.IsNullOrWhiteSpace(expectedPaymentId) &&
            !string.IsNullOrWhiteSpace(actualPaymentId) &&
            !string.Equals(expectedPaymentId.Trim(), actualPaymentId.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return PaymentVerificationResult.Rejected("provider_payment_id_mismatch");
        }

        if (!string.IsNullOrWhiteSpace(expectedPriceCurrency) &&
            !string.IsNullOrWhiteSpace(actualPriceCurrency) &&
            !string.Equals(expectedPriceCurrency.Trim(), actualPriceCurrency.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return PaymentVerificationResult.Rejected("provider_currency_mismatch");
        }

        if (expectedPriceAmount > 0m && actualPriceAmount > 0m && actualPriceAmount != expectedPriceAmount)
            return PaymentVerificationResult.Rejected("provider_amount_mismatch");

        if (!IsPaidStatus(actualStatus))
            return PaymentVerificationResult.Rejected("provider_not_paid");

        if (requireFullCryptoTransfer && (actualPayAmount <= 0m || actuallyPaid < actualPayAmount))
            return PaymentVerificationResult.Rejected("provider_not_paid");

        return PaymentVerificationResult.Verified;
    }
}
