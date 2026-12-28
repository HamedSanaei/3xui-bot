using Adminbot.Domain.Access;
using Adminbot.Domain.Conversations;
using Adminbot.Domain.Identity;

namespace Adminbot.Domain.Accounts;

/// <summary>Management rights for one authenticated customer in one storefront, independent of renewal or payment.</summary>
/// <param name="Conversation">Required runtime bot id and positive Telegram sender id, never a payer supplied by a callback.</param>
/// <param name="Kind">Actual bot family resolved by the host, not by the user.</param>
/// <remarks>Use the same scope for discovery and execution. No colleague or administrator elevation exists here.</remarks>
public readonly record struct AccountAccess(ConversationKey Conversation, BotOwnershipKind Kind)
{
    /// <summary>Checks live ownership before presenting or acting on a customer account.</summary>
    /// <param name="owner">Panel and structured original-owner evidence. Either positive id suffices unless the other contradicts it.</param>
    /// <returns>True only for an unambiguous owner in an allowed bot; never authorizes a specific mutation by itself.</returns>
    /// <remarks>Owned bots share the customer; tenants also require a matching origin when known. Historical unscoped accounts remain usable.</remarks>
    /// <example><code>if (access.CanManage(owner)) ShowCustomerCard();</code></example>
    public bool CanManage(AccountOwnership owner)
    {
        if (!Conversation.IsUserConversation ||
            (owner.PanelUserId > 0 && owner.MetadataUserId is > 0 && owner.PanelUserId != owner.MetadataUserId))
            return false;

        return Kind switch
        {
            BotOwnershipKind.Owned => owner.MatchesUser(Conversation.TelegramUserId),
            BotOwnershipKind.Tenant => owner.MatchesStoreCustomer(Conversation.TelegramUserId, Conversation.BotId),
            _ => false
        };
    }
}
