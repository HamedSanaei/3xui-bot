using Adminbot.Domain;
using Adminbot.Domain.Storefronts;

/// <summary>
/// Single source of truth for whether a platform payment gateway may be offered or invoked by a tenant storefront.
/// </summary>
/// <remarks>
/// New invoice creation requires a live global gateway. Funded storefronts also require their saved provider
/// preference; underfunded storefronts use exactly the central gateway set and cannot use a personal card.
/// Missing, blocked, or unobserved owner funding fails closed. This policy never changes persisted preferences.
/// Previously created invoices remain eligible for inquiry and settlement after later disablement or funding changes.
/// </remarks>
public static class TenantPaymentGatewayPolicy
{
    /// <summary>Determines new central-gateway admission from one exact-owner funding snapshot.</summary>
    /// <param name="tenant">Required storefront whose saved provider preferences apply only in funded mode.</param>
    /// <param name="gateway">Central provider being offered or newly invoked, never an existing invoice inquiry.</param>
    /// <param name="global">Required current central gateway switches shared with owned bots.</param>
    /// <param name="funding">Required exact stored owner's read-only financial classification; null fails closed.</param>
    /// <returns>True only for a live global provider and an accessible owner, ignoring tenant opt-outs only during insufficient funding.</returns>
    /// <remarks>Only the selected tenant's preference is passed to the domain policy. Re-evaluate before first creation; no payment or config writes.</remarks>
    /// <example><code>TenantPaymentGatewayPolicy.IsEnabled(store, gateway, global, funding);</code></example>
    public static bool IsEnabled(
        BotInstance tenant,
        PaymentGateway gateway,
        PaymentGatewayAvailabilitySnapshot global,
        TenantAccessEvaluation funding)
    {
        if (tenant == null || global == null || funding == null) return false;
        var preference = gateway switch
        {
            PaymentGateway.HooshPay => tenant.TenantHooshPayEnabled,
            PaymentGateway.Tetraminator => tenant.TenantTetraminatorEnabled,
            PaymentGateway.UniquePay => tenant.TenantUniquePayEnabled,
            PaymentGateway.AtlasPay => tenant.TenantAtlasPayEnabled,
            PaymentGateway.NowPayments => tenant.TenantNowPaymentsEnabled,
            _ => false
        };
        return StorefrontFundingPolicy.AllowsGateway(funding.Decision, global.IsEnabled(gateway), preference);
    }

    /// <summary>Determines whether new personal-card payment admission is configured and financially eligible.</summary>
    /// <param name="tenant">Required storefront with its saved personal-card preference and card number.</param>
    /// <param name="funding">Required exact stored owner's funding classification; null, blocked, missing, or insufficient funding denies admission.</param>
    /// <returns>True only in funded Allowed mode with the owner's personal card enabled and configured.</returns>
    /// <remarks>Only card presence is projected. Never gate settlement of submitted receipts or modify preferences here.</remarks>
    /// <example><code>if (TenantPaymentGatewayPolicy.IsPersonalCardEnabled(store, funding)) { /* Offer personal card. */ }</code></example>
    public static bool IsPersonalCardEnabled(BotInstance tenant, TenantAccessEvaluation funding)
        => tenant != null && funding != null && StorefrontFundingPolicy.AllowsPersonalCard(
            funding.Decision, tenant.TenantCardPaymentEnabled, !string.IsNullOrWhiteSpace(tenant.TenantCardNumber));
}
