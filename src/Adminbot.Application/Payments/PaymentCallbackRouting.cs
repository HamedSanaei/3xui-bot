using Adminbot.Domain.Payments;

namespace Adminbot.Application.Payments;

/// <summary>Identifies which settlement workflow may process a verified paid gateway invoice.</summary>
public enum PaymentSettlementTarget
{
    /// <summary>Invalid or inconsistent purpose/order linkage; fail closed with zero financial mutation.</summary>
    Rejected,

    /// <summary>Route strictly to the global wallet-credit settlement workflow.</summary>
    WalletCharge,

    /// <summary>Route strictly to the direct tenant storefront order fulfillment workflow.</summary>
    TenantDirectOrder
}

/// <summary>Resolves the single authorized settlement route for a verified gateway invoice.</summary>
/// <remarks>
/// Prevents direct tenant storefront orders from ever being credited as wallet top-ups and prevents
/// wallet-charge rows with stray order links from silently crossing into storefront fulfillment.
/// </remarks>
public static class PaymentRoutingPolicy
{
    /// <summary>Determines the settlement target from immutable stored purpose and order-linkage evidence.</summary>
    /// <param name="paymentPurpose">Stored payment purpose from the local provider row.</param>
    /// <param name="hasTenantOrderLink">True when <c>TenantBotOrderId</c> is populated on the provider row.</param>
    /// <param name="allowBlankLegacyWalletCharge">True when historical rows without a purpose remain wallet charges.</param>
    /// <returns>The single allowed target workflow, or <see cref="PaymentSettlementTarget.Rejected"/> on mismatch.</returns>
    /// <example><code>var target = PaymentRoutingPolicy.ResolveSettlementTarget(payment.PaymentPurpose, payment.TenantBotOrderId.HasValue);</code></example>
    public static PaymentSettlementTarget ResolveSettlementTarget(
        string? paymentPurpose,
        bool hasTenantOrderLink,
        bool allowBlankLegacyWalletCharge = true)
    {
        return PaymentPurposePolicy.Classify(paymentPurpose, allowBlankLegacyWalletCharge) switch
        {
            PaymentPurposeKind.TenantDirectOrder => PaymentSettlementTarget.TenantDirectOrder,
            PaymentPurposeKind.WalletCharge when !hasTenantOrderLink => PaymentSettlementTarget.WalletCharge,
            _ => PaymentSettlementTarget.Rejected
        };
    }
}

/// <summary>Builds and resolves unsigned Tetraminator callback lookup hints safely.</summary>
/// <remarks>
/// Callback query strings locate a saved row only and never prove payment. Accepting legacy <c>orderId</c>
/// alongside canonical <c>order_id</c> preserves in-flight tenant wallet invoices without weakening inquiry verification.
/// </remarks>
public static class TetraminatorCallbackLookup
{
    /// <summary>Appends the canonical <c>order_id</c> query parameter to the configured callback URL.</summary>
    /// <param name="baseCallbackUrl">Configured absolute HTTP/HTTPS callback endpoint.</param>
    /// <param name="orderId">Unique non-secret local order identifier.</param>
    /// <returns>Absolute callback URL preserving any existing query parameters.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="baseCallbackUrl"/> or <paramref name="orderId"/> is blank.</exception>
    /// <example><code>var url = TetraminatorCallbackLookup.BuildCallbackUrl(cfg.TetraminatorCallbackUrl, order.OrderId);</code></example>
    public static string BuildCallbackUrl(string baseCallbackUrl, string orderId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseCallbackUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(orderId);

        var builder = new UriBuilder(baseCallbackUrl);
        var prefix = string.IsNullOrWhiteSpace(builder.Query) ? string.Empty : builder.Query.TrimStart('?') + "&";
        builder.Query = prefix + "order_id=" + Uri.EscapeDataString(orderId.Trim());
        return builder.Uri.AbsoluteUri;
    }

    /// <summary>Extracts a single unambiguous order-id lookup hint from canonical or legacy query parameters.</summary>
    /// <param name="orderId">Canonical <c>order_id</c> query parameter.</param>
    /// <param name="legacyOrderId">Optional legacy <c>orderId</c> query parameter used by in-flight tenant wallet charges.</param>
    /// <param name="resolvedOrderId">Trimmed non-empty order id when valid; otherwise null.</param>
    /// <param name="errorCode">Stable failure code (<c>missing_order_id</c> or <c>conflicting_order_id</c>) when invalid.</param>
    /// <returns><c>true</c> when exactly one consistent order-id lookup hint is present; otherwise <c>false</c>.</returns>
    public static bool TryResolveOrderId(
        string? orderId,
        string? legacyOrderId,
        out string? resolvedOrderId,
        out string? errorCode)
    {
        var primary = string.IsNullOrWhiteSpace(orderId) ? null : orderId.Trim();
        var legacy = string.IsNullOrWhiteSpace(legacyOrderId) ? null : legacyOrderId.Trim();
        if (primary != null && legacy != null && !string.Equals(primary, legacy, StringComparison.Ordinal))
        {
            resolvedOrderId = null;
            errorCode = "conflicting_order_id";
            return false;
        }

        resolvedOrderId = primary ?? legacy;
        if (resolvedOrderId == null)
        {
            errorCode = "missing_order_id";
            return false;
        }

        errorCode = null;
        return true;
    }
}

/// <summary>Pure AtlasPay webhook admission, polling schedule, and cooldown policy.</summary>
public static class AtlasPayWebhookPolicy
{
    /// <summary>Validates that a signed AtlasPay webhook carries the documented event shape.</summary>
    /// <param name="eventName">Documented webhook event name (<c>order.confirmed</c> or <c>order.rejected</c>).</param>
    /// <param name="orderId">Positive provider order id.</param>
    /// <param name="merchantOrderRef">Non-blank merchant order reference.</param>
    /// <param name="totalAmountToman">Positive expected total amount in Iranian toman.</param>
    /// <param name="status">Non-blank provider status string.</param>
    /// <param name="timestamp">Non-default provider event timestamp.</param>
    /// <returns><c>true</c> only when all structural invariants hold.</returns>
    public static bool IsStructurallyValid(
        string? eventName,
        int orderId,
        string? merchantOrderRef,
        long totalAmountToman,
        string? status,
        DateTimeOffset timestamp) =>
        (string.Equals(eventName, "order.confirmed", StringComparison.Ordinal) ||
         string.Equals(eventName, "order.rejected", StringComparison.Ordinal)) &&
        orderId > 0 &&
        !string.IsNullOrWhiteSpace(merchantOrderRef) &&
        totalAmountToman > 0 &&
        !string.IsNullOrWhiteSpace(status) &&
        timestamp != default;

    /// <summary>Checks immutable local identity against a structurally valid signed AtlasPay webhook.</summary>
    /// <param name="expectedProviderOrderId">Saved provider order id.</param>
    /// <param name="expectedMerchantOrderRef">Saved merchant order reference.</param>
    /// <param name="expectedTotalAmountToman">Saved total transfer amount in Iranian toman.</param>
    /// <param name="actualOrderId">Order id carried by the webhook.</param>
    /// <param name="actualMerchantOrderRef">Merchant reference carried by the webhook.</param>
    /// <param name="actualTotalAmountToman">Total transfer amount carried by the webhook.</param>
    /// <returns><c>true</c> only when all three immutable fields match exactly.</returns>
    public static bool MatchesSavedOrder(
        int? expectedProviderOrderId,
        string? expectedMerchantOrderRef,
        long? expectedTotalAmountToman,
        int actualOrderId,
        string? actualMerchantOrderRef,
        long actualTotalAmountToman) =>
        expectedProviderOrderId.HasValue &&
        expectedProviderOrderId.Value == actualOrderId &&
        string.Equals(expectedMerchantOrderRef, actualMerchantOrderRef, StringComparison.Ordinal) &&
        expectedTotalAmountToman.HasValue &&
        expectedTotalAmountToman.Value == actualTotalAmountToman;

    /// <summary>Computes the initial bounded fallback inquiry timestamp after AtlasPay invoice creation.</summary>
    /// <param name="intervalSeconds">Configured reconciliation interval in seconds; clamped to 10..3600.</param>
    /// <param name="nowUtc">Current UTC timestamp supplied by the caller.</param>
    /// <returns>Next fallback inquiry UTC time.</returns>
    public static DateTime GetInitialNextInquiryUtc(int intervalSeconds, DateTime nowUtc) =>
        nowUtc.AddSeconds(Math.Clamp(intervalSeconds, 10, 3600));

    /// <summary>Computes remaining customer-initiated manual check cooldown seconds without mutating state.</summary>
    /// <param name="lastInquiryAtUtc">Timestamp of the most recent provider inquiry, or null when never inquired.</param>
    /// <param name="minIntervalSeconds">Configured minimum spacing in seconds; clamped to 0..3600.</param>
    /// <param name="nowUtc">Current UTC timestamp supplied by the caller.</param>
    /// <returns>Zero when an immediate inquiry is allowed; otherwise remaining cooldown seconds rounded upward.</returns>
    public static int GetManualCheckRemainingSeconds(DateTime? lastInquiryAtUtc, int minIntervalSeconds, DateTime nowUtc)
    {
        var interval = Math.Clamp(minIntervalSeconds, 0, 3600);
        if (interval == 0 || !lastInquiryAtUtc.HasValue) return 0;

        var elapsed = nowUtc - lastInquiryAtUtc.Value;
        if (elapsed < TimeSpan.Zero) return interval;
        var remaining = TimeSpan.FromSeconds(interval) - elapsed;
        return remaining <= TimeSpan.Zero ? 0 : (int)Math.Ceiling(remaining.TotalSeconds);
    }
}

/// <summary>Pure AtlasPay HTTP and transport failure classification.</summary>
public static class AtlasPayFailureClassification
{
    /// <summary>Determines whether an HTTP status code is temporary and safe for read-only inquiry retries.</summary>
    /// <param name="statusCode">Numeric HTTP status returned by AtlasPay.</param>
    /// <returns><c>true</c> for 408, 429, and 5xx statuses; otherwise <c>false</c>.</returns>
    public static bool IsTransientHttpStatus(int statusCode) =>
        statusCode is 408 or 429 || statusCode >= 500;

    /// <summary>Determines whether an HTTP status on create definitively rejects the order without ambiguity.</summary>
    /// <param name="statusCode">Numeric HTTP status returned by <c>POST /orders</c>.</param>
    /// <returns><c>true</c> only for 400 or 401; timeouts, 429, and 5xx stay ambiguous.</returns>
    public static bool IsDefinitiveCreateHttpStatus(int statusCode) =>
        statusCode is 400 or 401;

    /// <summary>Maps an HTTP/transport failure into a stable secret-free reason code.</summary>
    /// <param name="statusCode">HTTP status code, or zero for transport/timeout/malformed failures.</param>
    /// <param name="isTransient">Whether the transport classified the failure as temporary.</param>
    /// <returns>A fixed non-sensitive code suitable for persistence and operator diagnostics.</returns>
    public static string ToReasonCode(int statusCode, bool isTransient) => statusCode switch
    {
        401 => "provider_auth_failed",
        404 => "provider_order_not_found",
        400 => "provider_input_rejected",
        _ when isTransient => "provider_unavailable",
        _ => "provider_check_failed"
    };
}
