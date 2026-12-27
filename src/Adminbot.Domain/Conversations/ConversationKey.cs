using System.Globalization;

namespace Adminbot.Domain.Conversations;

/// <summary>
/// Canonical composite key isolating one Telegram user's queue lane and conversation state inside one configured bot.
/// </summary>
/// <param name="BotId">
/// Exact internal runtime bot identifier (for example <c>vpnetiranbot</c> or <c>tenant-123</c>). Never a bot token,
/// Telegram bot numeric id, or chat id.
/// </param>
/// <param name="TelegramUserId">
/// Numeric Telegram actor id. Positive values identify a user conversation; zero denotes the bot-scoped fallback lane
/// used for actorless updates such as anonymous channel posts.
/// </param>
/// <remarks>
/// Enforces ADR-007 and ADR-008: the same Telegram user interacting with two owned bots or two colleague tenant
/// storefronts always resolves to two distinct <see cref="ConversationKey"/> values, preventing cross-bot state leaks,
/// cross-bot resets, and cross-bot queue serialization.
/// </remarks>
public readonly record struct ConversationKey(string BotId, long TelegramUserId)
{
    /// <summary>
    /// Gets whether this key identifies a real Telegram user conversation rather than the bot-scoped fallback lane.
    /// </summary>
    public bool IsUserConversation => !string.IsNullOrWhiteSpace(BotId) && TelegramUserId > 0;

    /// <summary>
    /// Creates a validated composite key, applying a fallback bot id only when explicitly provided by legacy callers.
    /// </summary>
    /// <param name="botId">Internal runtime bot id; trimmed before storage.</param>
    /// <param name="telegramUserId">Non-negative Telegram user id (zero is permitted for fallback queue lanes).</param>
    /// <param name="fallbackBotId">
    /// Optional fallback bot id used only when <paramref name="botId"/> is null or whitespace. Omit or pass null to
    /// require an explicit non-empty bot id.
    /// </param>
    /// <returns>A normalized <see cref="ConversationKey"/>.</returns>
    /// <exception cref="ArgumentException">
    /// Thrown when both <paramref name="botId"/> and <paramref name="fallbackBotId"/> are blank.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="telegramUserId"/> is negative.
    /// </exception>
    /// <example>
    /// <code>
    /// var key = ConversationKey.Create("tenant-42", 123456789L);
    /// </code>
    /// </example>
    public static ConversationKey Create(string? botId, long telegramUserId, string? fallbackBotId = null)
    {
        var resolvedBotId = string.IsNullOrWhiteSpace(botId) ? fallbackBotId?.Trim() : botId.Trim();
        if (string.IsNullOrWhiteSpace(resolvedBotId))
            throw new ArgumentException("A non-empty internal bot id is required.", nameof(botId));

        if (telegramUserId < 0)
            throw new ArgumentOutOfRangeException(nameof(telegramUserId), telegramUserId, "Telegram user id cannot be negative.");

        return new ConversationKey(resolvedBotId, telegramUserId);
    }

    /// <summary>
    /// Formats the canonical process-local dictionary key matching legacy <c>{BotId}:{TelegramUserId}</c> session maps.
    /// </summary>
    /// <returns>Ordinal composite key string safe for concurrent in-memory stores.</returns>
    /// <remarks>
    /// Never includes secrets, tokens, usernames, or customer payloads.
    /// </remarks>
    /// <example>
    /// <code>
    /// var sessionKey = new ConversationKey("vpnetiranbot", 42).ToStorageKey(); // "vpnetiranbot:42"
    /// </code>
    /// </example>
    public string ToStorageKey() =>
        string.Concat(BotId, ":", TelegramUserId.ToString(CultureInfo.InvariantCulture));
}
