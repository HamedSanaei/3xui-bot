using Adminbot.Domain.Access;
using Adminbot.Domain.Payments;

namespace Adminbot.Domain;

/// <summary>Defines final owned wallet-charge eligibility, provider event identity and whole-toman reward rounding.</summary>
/// <remarks>Pure rules only: global referrals are not tenant profit, campaign credit, site-wallet funding or a direct order.</remarks>
public static class ReferralPolicy
{
    /// <summary>Real payment providers currently supported for final owned-wallet referral rewards.</summary>
    private static readonly HashSet<string> EligibleProviders = new(StringComparer.OrdinalIgnoreCase)
    {
        "nowpayments",
        "hooshpay",
        "tetraminator",
        "uniquepay",
        "atlaspay",
        "zibal"
    };

    /// <summary>
    /// Builds the stable idempotency key for a real provider payment.
    /// </summary>
    /// <param name="provider">Normalized payment provider name without secrets.</param>
    /// <param name="paymentType">Payment purpose such as <c>wallet_charge</c>.</param>
    /// <param name="providerPaymentId">Stable provider-owned payment, invoice, or track id.</param>
    /// <returns>
    /// A <c>provider:payment-type:provider-payment-id</c> key. Provider and payment type are lowercase, while the
    /// provider-owned identifier preserves its original casing so distinct external identifiers cannot collapse.
    /// </returns>
    /// <exception cref="ArgumentException">Thrown when any component is empty or contains a colon.</exception>
    /// <remarks>Use only provider-owned identity, never the referring bot or delivery channel, to deduplicate a source event.</remarks>
    /// <example><code>var key = ReferralPolicy.BuildSourcePaymentKey("atlaspay", "wallet_charge", "order-1");</code></example>
    public static string BuildSourcePaymentKey(string provider, string paymentType, string providerPaymentId)
    {
        var components = new[] { provider, paymentType, providerPaymentId };
        if (components.Any(string.IsNullOrWhiteSpace) || components.Any(x => x.Contains(':')))
            throw new ArgumentException("Referral source key components must be non-empty and cannot contain a colon.");

        return $"{provider.Trim().ToLowerInvariant()}:{paymentType.Trim().ToLowerInvariant()}:{providerPaymentId.Trim()}";
    }

    /// <summary>
    /// Calculates a reward percentage in Iranian toman using deterministic floor rounding.
    /// </summary>
    /// <param name="sourceAmountToman">Positive source payment amount in Iranian toman.</param>
    /// <param name="percent">Configured percentage in the inclusive range zero through one hundred.</param>
    /// <returns>The non-negative integer toman reward rounded down to avoid over-crediting.</returns>
    /// <remarks>Apply configured bounds separately. This calculation never changes a balance.</remarks>
    /// <example><code>var gift = ReferralPolicy.CalculatePercentageReward(125, 10m); // 12 toman</code></example>
    public static long CalculatePercentageReward(long sourceAmountToman, decimal percent)
    {
        if (sourceAmountToman <= 0 || percent <= 0)
            return 0;
        return checked((long)Math.Floor(sourceAmountToman * percent / 100m));
    }

    /// <summary>
    /// Determines whether a source represents a final eligible owned-bot wallet charge.
    /// </summary>
    /// <param name="options">Validated global referral settings for all owned bots; not a tenant markup.</param>
    /// <param name="source">Payment facts supplied by a provider settlement service.</param>
    /// <returns><c>true</c> only when every referral eligibility guard passes.</returns>
    /// <remarks>
    /// Both the declared bot type and the canonical <c>tenant-</c> id namespace are checked. This defense-in-depth
    /// rule prevents a legacy settlement caller with an incorrect bot type from rewarding a tenant payment.
    /// </remarks>
    /// <example><code>if (ReferralPolicy.IsEligibleSource(options, payment)) PlanRewards(payment);</code></example>
    public static bool IsEligibleSource(ReferralOptions options, ReferralPaymentSource? source)
    {
        return options.Enabled &&
               source != null &&
               source.TelegramUserId > 0 &&
               source.AmountToman >= options.MinimumEligiblePaymentAmountToman &&
               source.OriginalWalletCreditApplied &&
               source.IsProviderFinal &&
               !source.IsProvisional &&
               string.Equals(source.BotType, BotOwnershipKindParser.OwnedValue, StringComparison.OrdinalIgnoreCase) &&
               !(source.BotId ?? string.Empty).StartsWith("tenant-", StringComparison.OrdinalIgnoreCase) &&
               string.Equals(source.PaymentType, PaymentPurposePolicy.WalletChargePurpose, StringComparison.OrdinalIgnoreCase) &&
               EligibleProviders.Contains(source.Provider) &&
               !string.IsNullOrWhiteSpace(source.ProviderPaymentId);
    }
}
