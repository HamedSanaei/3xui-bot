namespace Adminbot.Domain.Storefronts;

/// <summary>Read-only funding and payment availability rules for new tenant business, not settlement.</summary>
/// <remarks>Funding is shared per owner; payment preferences are inputs from exactly one store. No balance changes.</remarks>
public static class StorefrontFundingPolicy
{
    /// <summary>Classifies an existing unblocked owner's observed funding without requiring both wallets.</summary>
    /// <param name="balanceToman">Signed shared bot wallet balance in whole toman; positive alone is sufficient.</param>
    /// <param name="usableSiteToman">Website wallet balance in whole toman, null when unusable or not read.</param>
    /// <param name="minimumSiteToman">Configured nonnegative inclusive website threshold in whole toman.</param>
    /// <returns>Funded or central-gateways-only. Neither result overrides a store's manual activation switch.</returns>
    /// <remarks>Host resolves missing or blocked owners first. This calculation never contacts or debits a wallet.</remarks>
    /// <example><code>var mode = StorefrontFundingPolicy.Classify(0, 200_000, 200_000);</code></example>
    public static TenantAccessDecision Classify(long balanceToman, long? usableSiteToman, long minimumSiteToman) =>
        balanceToman > 0 || usableSiteToman >= minimumSiteToman
            ? TenantAccessDecision.Allowed
            : TenantAccessDecision.InsufficientFunding;

    /// <summary>Combines global availability and the selected store's saved preference for a new central invoice.</summary>
    /// <param name="owner">Current reloaded store owner's funding or restriction decision.</param>
    /// <param name="platformEnabled">Current platform switch for the requested gateway.</param>
    /// <param name="storeEnabled">This specific store's saved gateway preference, not its activation switch.</param>
    /// <returns>True for an active provider permitted by the current mode; unknown decisions deny.</returns>
    /// <remarks>Insufficient funding temporarily bypasses store preferences without modifying them. Never gate inquiry here.</remarks>
    /// <example><code>var offer = StorefrontFundingPolicy.AllowsGateway(mode, platformEnabled, storePreference);</code></example>
    public static bool AllowsGateway(TenantAccessDecision owner, bool platformEnabled, bool storeEnabled) =>
        platformEnabled && (owner == TenantAccessDecision.InsufficientFunding ||
            (owner == TenantAccessDecision.Allowed && storeEnabled));

    /// <summary>Checks personal-card admission without accepting or persisting sensitive card data.</summary>
    /// <param name="owner">Current funding decision for the store owner.</param>
    /// <param name="enabled">Manual personal-card preference of this store only.</param>
    /// <param name="configured">True when the selected store has a nonblank destination card number.</param>
    /// <returns>True only for a funded store with a configured and enabled card.</returns>
    /// <remarks>This gate does not invalidate previously submitted receipt evidence.</remarks>
    /// <example><code>var offer = StorefrontFundingPolicy.AllowsPersonalCard(mode, enabled, hasNumber);</code></example>
    public static bool AllowsPersonalCard(TenantAccessDecision owner, bool enabled, bool configured) =>
        owner == TenantAccessDecision.Allowed && enabled && configured;
}
