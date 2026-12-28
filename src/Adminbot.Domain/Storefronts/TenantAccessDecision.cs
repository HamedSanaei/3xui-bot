namespace Adminbot.Domain;

/// <summary>Classifies the exact stored owner's access restrictions and shared-wallet financial mode.</summary>
/// <remarks>
/// Funding eligibility is a positive shared bot wallet OR a usable Gozargah wallet at the configured minimum.
/// Insufficient funding changes new payment admission, not customer access; owner restrictions still deny access.
/// The tenant's manual Enabled switch is enforced separately by the storefront handler.
/// </remarks>
public enum TenantAccessDecision
{
    /// <summary>The owner is present, unblocked, and meets either side of the existing OR funding rule.</summary>
    Allowed,
    /// <summary>The shared owner is blocked; customers must not access any of that owner's storefronts.</summary>
    OwnerBlocked,
    /// <summary>The exact stored owner's credentials are missing; customer access fails closed.</summary>
    OwnerMissing,
    /// <summary>
    /// The unblocked owner meets neither funding condition. Customer access remains available, but new payments
    /// require the live central owned-bot gateways and must not use the tenant's personal card.
    /// </summary>
    InsufficientFunding
}
