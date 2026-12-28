namespace Adminbot.Domain.Identity;

/// <summary>Authenticated sender and current global colleague role, independent of the bot and any store owned.</summary>
/// <param name="TelegramUserId">Positive numeric Telegram sender id, never the chat, username or callback payload.</param>
/// <param name="IsColleague">Current role from the global credentials row for this sender only.</param>
/// <remarks>Global blocking and super-admin allow-list checks stay separate. A colleague does not own every store.</remarks>
public readonly record struct TelegramActor(long TelegramUserId, bool IsColleague)
{
    /// <summary>Whether the sender can enter colleague management, before selecting a specific store.</summary>
    public bool CanOpenStoreList => TelegramUserId > 0 && IsColleague;
}

/// <summary>Account ownership evidence, not the payer or the most recent renewal actor.</summary>
/// <param name="PanelUserId">Numeric XUI Telegram owner id; zero means unknown.</param>
/// <param name="MetadataUserId">Optional original Telegram user id from the structured account comment.</param>
/// <param name="OriginBotId">Optional internal creator bot id; legacy accounts may have no origin.</param>
/// <remarks>Read-only comparison only. Finding a renewal target never grants management rights or changes ownership.</remarks>
public readonly record struct AccountOwnership(long PanelUserId, long? MetadataUserId, string? OriginBotId)
{
    /// <summary>Checks either existing ownership source for an authenticated user across platform-owned bots.</summary>
    /// <param name="telegramUserId">Positive numeric sender id, not the delivery chat, payer of record or store owner.</param>
    /// <returns>True on either positive id match; unknown ids cannot establish ownership.</returns>
    /// <remarks>Tenant callers must also constrain the origin using <see cref="MatchesStoreCustomer"/>.</remarks>
    /// <example><code>if (ownership.MatchesUser(senderId)) ShowOwnedActions();</code></example>
    public bool MatchesUser(long telegramUserId) =>
        telegramUserId > 0 && (PanelUserId == telegramUserId || MetadataUserId == telegramUserId);

    /// <summary>Requires a matching customer and, when recorded, the account's original storefront.</summary>
    /// <param name="telegramUserId">Authenticated numeric Telegram customer id; must be positive.</param>
    /// <param name="storeId">Required internal id of the active tenant, not its owner or BotFather number.</param>
    /// <returns>True only for an owner in this store or an owner of an unscoped legacy account.</returns>
    /// <remarks>Only historical account metadata uses case-insensitive origin matching. Store keys elsewhere are ordinal.</remarks>
    /// <example><code>var own = ownership.MatchesStoreCustomer(senderId, currentStoreId);</code></example>
    public bool MatchesStoreCustomer(long telegramUserId, string? storeId) =>
        !string.IsNullOrWhiteSpace(storeId) && MatchesUser(telegramUserId) &&
        (string.IsNullOrWhiteSpace(OriginBotId) || string.Equals(OriginBotId, storeId, StringComparison.OrdinalIgnoreCase));
}
