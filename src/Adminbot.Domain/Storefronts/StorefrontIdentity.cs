using Adminbot.Domain.Conversations;

namespace Adminbot.Domain.Storefronts;

/// <summary>One internal tenant store and its current owner and BotFather bindings. Contains no credentials.</summary>
/// <param name="BotId">Exact internal store key from the persisted tenant row, not a username.</param>
/// <param name="OwnerTelegramUserId">Positive global Telegram user id of the store owner, null if unassigned.</param>
/// <param name="TelegramBotId">Numeric bot identity from Telegram, null before token setup.</param>
/// <remarks>A store can be configured before activation. Wallet trust requires both numeric bindings.</remarks>
public readonly record struct StorefrontIdentity(string BotId, long? OwnerTelegramUserId, long? TelegramBotId)
{
    /// <summary>Whether the store has a usable internal id and a known owner, independently of activation.</summary>
    public bool HasOwner => !string.IsNullOrWhiteSpace(BotId) && OwnerTelegramUserId > 0;

    /// <summary>Checks that a prior approval or confirmation still identifies this exact bot and owner.</summary>
    /// <param name="expected">Store key and both positive numeric ids from a trusted previous binding.</param>
    /// <returns>True for a complete, unchanged binding; missing ids never match even another missing id.</returns>
    /// <remarks>Ordinal record equality includes the internal key, so siblings cannot share a grant.</remarks>
    /// <example><code>if (!current.MatchesBinding(approved)) return;</code></example>
    public bool MatchesBinding(StorefrontIdentity expected) => HasOwner && TelegramBotId > 0 && this == expected;
}

/// <summary>Parties to a tenant order, independent of the XUI account owner and the administrator processing it.</summary>
/// <param name="Payer">Exact internal store id plus positive Telegram id of the paying customer.</param>
/// <param name="StoreOwnerTelegramUserId">Positive Telegram id of the merchant at order admission.</param>
/// <param name="DeliveryChatId">Telegram chat destination for the order; not an identity or a source of authority.</param>
/// <remarks>The numeric Telegram bot is not stored on historical orders. Never synthesize it from the owner id.</remarks>
public readonly record struct StorefrontOrderParties(ConversationKey Payer, long StoreOwnerTelegramUserId, long DeliveryChatId)
{
    /// <summary>Checks the same payment parties without treating the notification destination as an actor.</summary>
    /// <param name="other">Trusted persisted order or admission request for the same operation key.</param>
    /// <returns>True only for the same valid store, payer and merchant. Quote callers must also bind the chat.</returns>
    /// <remarks>This check does not verify the amount, selection, receipt, or ability to spend.</remarks>
    /// <example><code>if (!requested.SameParticipants(saved)) RejectAdmission();</code></example>
    public bool SameParticipants(StorefrontOrderParties other) =>
        Payer.IsUserConversation && StoreOwnerTelegramUserId > 0 &&
        Payer == other.Payer && StoreOwnerTelegramUserId == other.StoreOwnerTelegramUserId;
}
