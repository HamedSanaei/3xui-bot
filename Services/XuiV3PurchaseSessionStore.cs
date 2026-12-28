using System.Collections.Concurrent;
using Adminbot.Application.Conversations;
using Adminbot.Domain;
using Adminbot.Domain.Conversations;

/// <summary>
/// Disposable in-memory cache of active XUI v3 purchase selections keyed by <see cref="ConversationKey"/>.
/// </summary>
/// <remarks>
/// Implements <see cref="IPurchaseSessionResetPort"/> so <see cref="ConversationResetCoordinator"/> can clear a single
/// bot/user selection without ambient state. Persisted <c>BotUserState</c> and durable order/operation tables remain
/// authoritative across restarts (ADR-008).
/// </remarks>
public class XuiV3PurchaseSessionStore : IPurchaseSessionResetPort
{
    private readonly ConcurrentDictionary<string, XuiV3PurchaseSelection> _selections = new(StringComparer.Ordinal);

    /// <summary>Gets or initializes the transient purchase selection for the active bot and Telegram user.</summary>
    /// <param name="telegramUserId">Numeric Telegram user id of the customer.</param>
    /// <returns>The bot-scoped transient <see cref="XuiV3PurchaseSelection"/>.</returns>
    public XuiV3PurchaseSelection GetOrCreate(long telegramUserId)
    {
        return _selections.GetOrAdd(BuildKey(telegramUserId), _ => new XuiV3PurchaseSelection());
    }

    /// <summary>Attempts to read an existing transient purchase selection for the active bot and Telegram user.</summary>
    /// <param name="telegramUserId">Numeric Telegram user id of the customer.</param>
    /// <param name="selection">Receives the cached selection when present.</param>
    /// <returns><c>true</c> when a cached selection exists; otherwise <c>false</c>.</returns>
    public bool TryGet(long telegramUserId, out XuiV3PurchaseSelection selection)
    {
        return _selections.TryGetValue(BuildKey(telegramUserId), out selection);
    }

    /// <summary>Stores a transient purchase selection for the active bot and Telegram user.</summary>
    /// <param name="telegramUserId">Numeric Telegram user id of the customer.</param>
    /// <param name="selection">Selection to cache; null stores a fresh empty selection.</param>
    public void Set(long telegramUserId, XuiV3PurchaseSelection selection)
    {
        _selections[BuildKey(telegramUserId)] = selection ?? new XuiV3PurchaseSelection();
    }

    /// <summary>Clears the cached purchase selection for the active bot and Telegram user.</summary>
    /// <param name="telegramUserId">Numeric Telegram user id of the customer.</param>
    public void Clear(long telegramUserId)
    {
        _selections.TryRemove(BuildKey(telegramUserId), out _);
    }

    /// <summary>
    /// Clears the cached purchase selection for an explicitly addressed <see cref="ConversationKey"/>.
    /// </summary>
    /// <param name="key">Exact bot id and Telegram user id scope.</param>
    public void Clear(ConversationKey key)
    {
        _selections.TryRemove(key.ToStorageKey(), out _);
    }

    /// <summary>Selects the in-memory purchase session for the current bot and sender.</summary>
    /// <param name="telegramUserId">Telegram user ID of the sender in the active bot, not a tenant owner or group chat ID.</param>
    /// <returns>A stable internal conversation key; do not expose it in callbacks.</returns>
    /// <remarks>Resolve the bot runtime scope first so another storefront cannot reuse this session.</remarks>
    /// <example><code>var sessionKey = BuildKey(senderId);</code></example>
    private static string BuildKey(long telegramUserId)
    {
        return new ConversationKey(BotContextAccessor.CurrentBotId, telegramUserId).ToStorageKey();
    }
}
