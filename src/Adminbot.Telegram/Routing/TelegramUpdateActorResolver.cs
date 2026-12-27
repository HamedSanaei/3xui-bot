using Telegram.Bot.Types;

namespace Adminbot.Telegram.Routing;

/// <summary>
/// Resolves stable Telegram actor identities for durable FIFO lane keying and foreground UX diagnostics.
/// </summary>
/// <remarks>
/// Lane identity uses Telegram's authenticated sender (<c>From.Id</c>), never a group chat id, username, or bot author
/// of a callback message. Anonymous or channel-authored messages (<c>SenderChat != null</c>) deliberately fall back to
/// lane <c>0</c> so Telegram's placeholder anonymous sender id never collides with a real customer lane.
/// </remarks>
public static class TelegramUpdateActorResolver
{
    /// <summary>
    /// Resolves the numeric Telegram actor id used to key one bot's durable FIFO queue lane.
    /// </summary>
    /// <param name="update">Required incoming Telegram SDK update.</param>
    /// <returns>
    /// Positive numeric Telegram sender id when a reliable actor exists; otherwise <c>0</c> for the bot-scoped fallback
    /// lane.
    /// </returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="update"/> is <c>null</c>.</exception>
    /// <remarks>
    /// Preserves exact parity with durable <c>TelegramUpdateInbox</c> lane assignment across all supported update
    /// shapes. Never inspects message text or callback payloads.
    /// </remarks>
    /// <example>
    /// <code>
    /// var laneUserId = TelegramUpdateActorResolver.ResolveInboxLaneUserId(update);
    /// </code>
    /// </example>
    public static long ResolveInboxLaneUserId(Update update)
    {
        ArgumentNullException.ThrowIfNull(update);

        return update.CallbackQuery?.From?.Id
            ?? update.InlineQuery?.From?.Id
            ?? update.ChosenInlineResult?.From?.Id
            ?? update.ShippingQuery?.From?.Id
            ?? update.PreCheckoutQuery?.From?.Id
            ?? update.PollAnswer?.User?.Id
            ?? update.MyChatMember?.From?.Id
            ?? update.ChatMember?.From?.Id
            ?? update.ChatJoinRequest?.From?.Id
            ?? ResolveMessageActor(update.Message)
            ?? ResolveMessageActor(update.EditedMessage)
            ?? 0;
    }

    /// <summary>
    /// Resolves the Telegram user id of the actor that produced one update for UX telemetry attribution only.
    /// </summary>
    /// <param name="update">Nullable claimed Telegram update.</param>
    /// <returns>
    /// Numeric Telegram sender id from the first actor-bearing update shape, or <c>null</c> when no actor exists.
    /// </returns>
    /// <remarks>
    /// Diagnostics-only attribution; never grants permissions or changes lane ordering.
    /// </remarks>
    /// <example>
    /// <code>
    /// var actor = TelegramUpdateActorResolver.ResolveInteractionActorId(item.Update);
    /// </code>
    /// </example>
    public static long? ResolveInteractionActorId(Update? update)
    {
        if (update == null)
            return null;

        return update.CallbackQuery?.From?.Id
            ?? update.Message?.From?.Id
            ?? update.EditedMessage?.From?.Id
            ?? update.InlineQuery?.From?.Id
            ?? update.ChosenInlineResult?.From?.Id
            ?? update.PreCheckoutQuery?.From?.Id
            ?? update.ShippingQuery?.From?.Id
            ?? update.PollAnswer?.User?.Id
            ?? update.MyChatMember?.From?.Id
            ?? update.ChatMember?.From?.Id;
    }

    /// <summary>
    /// Rejects Telegram's placeholder sender id for anonymous or channel-authored messages.
    /// </summary>
    /// <param name="message">Nullable incoming or edited message.</param>
    /// <returns>The sender's Telegram user id, or <c>null</c> when <c>SenderChat</c> is present.</returns>
    private static long? ResolveMessageActor(Message? message) =>
        message?.SenderChat == null ? message?.From?.Id : null;
}
