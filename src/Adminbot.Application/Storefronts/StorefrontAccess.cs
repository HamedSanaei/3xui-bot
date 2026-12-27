using Adminbot.Domain.Access;
using Adminbot.Domain.Identity;
using Adminbot.Domain.Storefronts;

namespace Adminbot.Application.Storefronts;

/// <summary>Short-lived authorization snapshot from one exact tenant row, never a cache keyed by owner.</summary>
/// <param name="Store">Internal store key and current numeric Telegram bindings.</param>
/// <param name="StoreNumber">Optional one-based store number scoped to this merchant, not a global store id.</param>
/// <param name="RevisionTicks">Persisted UTC modification or creation ticks used by the existing owner callback.</param>
/// <param name="Enabled">Manual activation of this storefront only.</param>
/// <param name="WalletGrant">Optional identity from a documented super-admin grant on this row.</param>
/// <param name="OwnerOptedIn">Independent owner preference for exposing the global customer wallet here.</param>
/// <remarks>Default denies all. Reload at the action boundary. This snapshot never authorizes settlement or modifies evidence.</remarks>
public readonly record struct StorefrontAccess(
    StorefrontIdentity Store, int? StoreNumber, long RevisionTicks, bool Enabled,
    StorefrontIdentity? WalletGrant, bool OwnerOptedIn)
{
    /// <summary>Whether a platform grant still binds this store's current numeric bot and merchant.</summary>
    public bool HasValidGrant => WalletGrant is { } approval && Store.MatchesBinding(approval);

    /// <summary>Whether this active tenant has both consents for new customer wallet operations.</summary>
    public bool WalletAvailable => Enabled && OwnerOptedIn && HasValidGrant;

    /// <summary>Verifies that a fresh owner funding read would still apply to the requested storefront.</summary>
    /// <param name="requested">Original internal tenant id, owner and optional numeric bot from this request.</param>
    /// <returns>True for an enabled, owned store whose identity is unchanged; this does not approve the customer wallet.</returns>
    /// <remarks>Legacy stores with no numeric bot on either snapshot retain ordinary gateway access, never wallet trust.</remarks>
    /// <example><code>if (!live.CanReadFundingFor(requested)) return null;</code></example>
    public bool CanReadFundingFor(StorefrontIdentity requested) => Enabled && Store.HasOwner && Store == requested;

    /// <summary>Checks entry to an owner panel or a subsequent action against the reloaded store.</summary>
    /// <param name="actor">Authenticated sender with the current global colleague role from credentials.</param>
    /// <param name="selectedStoreId">Optional current selection from this sender's owned-bot conversation.</param>
    /// <param name="openingPanel">True exclusively for the explicit panel selector; edits cannot switch stores.</param>
    /// <param name="number">Positive owner-scoped store number decoded from the callback.</param>
    /// <param name="revisionTicks">Exact UTC revision ticks decoded from the same callback.</param>
    /// <returns>True only for the right colleague, store number, selection and current revision.</returns>
    /// <remarks>Disabled or unconfigured stores can still be managed. Writers retain their own concurrency checks.</remarks>
    /// <example><code>if (!access.CanUsePanel(actor, selection, action == "panel", number, revision)) Reject();</code></example>
    public bool CanUsePanel(TelegramActor actor, string? selectedStoreId, bool openingPanel, int number, long revisionTicks) =>
        actor.CanOpenStoreList && Store.HasOwner &&
        (openingPanel || Store.BotId == selectedStoreId) &&
        TelegramAccessPolicy.IsStorefrontOwnerCallbackAuthorized(actor.TelegramUserId, Store.OwnerTelegramUserId,
            StoreNumber, number, RevisionTicks, revisionTicks, requireExactRevision: true);

    /// <summary>Revalidates the store and original merchant before a new customer wallet order or first spend.</summary>
    /// <param name="order">Customer, store and original merchant from the proposed or reloaded order, never a chat as payer.</param>
    /// <returns>True only for a positive payer and the same approved, enabled store under the same owner.</returns>
    /// <remarks>Not a debit. Check committed receipts first; revocation must never hide money already taken.</remarks>
    /// <example><code>if (!access.CanAdmitWalletOrder(parties)) RejectAdmission();</code></example>
    public bool CanAdmitWalletOrder(StorefrontOrderParties order) =>
        WalletAvailable && order.Payer.IsUserConversation && order.Payer.BotId == Store.BotId &&
        order.StoreOwnerTelegramUserId == Store.OwnerTelegramUserId;
}
