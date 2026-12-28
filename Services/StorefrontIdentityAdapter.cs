using Adminbot.Application.Storefronts;
using Adminbot.Domain;
using Adminbot.Domain.Conversations;
using Adminbot.Domain.Identity;
using Adminbot.Domain.Storefronts;

/// <summary>Projects host records into credential-free, single-action identity inputs without caching or querying.</summary>
internal static class StorefrontIdentityAdapter
{
    /// <summary>Binds the global colleague flag only to the authenticated Telegram sender.</summary>
    /// <param name="senderId">Required positive numeric Telegram From.Id, never the chat or callback target.</param>
    /// <param name="profile">Current global credentials row; absent or mismatched profiles convey no role.</param>
    /// <returns>Sender and verified colleague status, not a grant for any particular store.</returns>
    /// <remarks>Called after global update admission. Usernames, owner records and payment status confer no role.</remarks>
    /// <example><code>var actor = StorefrontIdentityAdapter.Actor(message.From.Id, profile);</code></example>
    internal static TelegramActor Actor(long senderId, CredUser profile) =>
        new(senderId, profile?.TelegramUserId == senderId && profile.IsColleague);

    /// <summary>Maps current tenant settings and row-local approval into a single immutable decision input.</summary>
    /// <param name="row">Nullable live users.db tenant, tracked or detached. Other bot types are denied.</param>
    /// <returns>Value snapshot without credentials or a deny-all default when not a tenant.</returns>
    /// <remarks>Never combine approvals from another row, even for the same merchant. No database or wallet effects.</remarks>
    /// <example><code>var access = StorefrontIdentityAdapter.Access(reloadedStore);</code></example>
    internal static StorefrontAccess Access(BotInstance row)
    {
        if (row?.Type != BotInstanceTypes.Tenant) return default;
        var identity = new StorefrontIdentity(row.Id, row.OwnerTelegramUserId, row.TelegramBotId);
        // A timestamp and approver distinguish positive evidence from defaults on legacy rows.
        StorefrontIdentity? grant = row.TenantCustomerWalletEnabled && row.TenantCustomerWalletApprovedAtUtc.HasValue &&
            row.TenantCustomerWalletApprovedByTelegramUserId > 0
            ? new(row.Id, row.TenantCustomerWalletApprovedOwnerId, row.TenantCustomerWalletApprovedBotId)
            : null;
        return new(identity, row.TenantStoreNumber, (row.UpdatedAtUtc ?? row.CreatedAtUtc).Ticks,
            row.Enabled, grant, row.TenantCustomerWalletOwnerEnabled);
    }

    /// <summary>Extracts tenant order parties without inferring XUI ownership from the payer.</summary>
    /// <param name="order">Required proposed or persisted tenant order with its original customer and merchant ids.</param>
    /// <returns>Detached identifiers for comparison only, not evidence of payment.</returns>
    /// <remarks>Uses the order's internal tenant key, never an ambient or default bot. No monetary values are copied.</remarks>
    /// <example><code>var parties = StorefrontIdentityAdapter.Parties(order);</code></example>
    internal static StorefrontOrderParties Parties(TenantBotOrder order) =>
        new(new ConversationKey(order.TenantBotId, order.CustomerTelegramUserId), order.OwnerTelegramUserId, order.CustomerChatId);
}
