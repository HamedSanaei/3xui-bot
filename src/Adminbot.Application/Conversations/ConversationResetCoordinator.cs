using Adminbot.Domain.Access;
using Adminbot.Domain.Conversations;
using Adminbot.Application.Routing;

namespace Adminbot.Application.Conversations;

/// <summary>
/// Outbound capability port that clears only transient conversation fields for one <see cref="ConversationKey"/>.
/// </summary>
/// <remarks>
/// Implementations must preserve wallets, orders, receipts, trial cooldowns, long-lived counters,
/// <c>PendingReceiptOrderDbId</c>, and every other bot's conversation state (ADR-008).
/// </remarks>
public interface IConversationTransientResetPort
{
    /// <summary>
    /// Clears persisted transient conversation fields for <paramref name="key"/> without touching durable financial or
    /// sibling-bot records.
    /// </summary>
    /// <param name="key">Exact bot and Telegram user conversation scope.</param>
    /// <param name="cancellationToken">Cancellation token checked before database persistence.</param>
    /// <returns>A task completing after the bot-scoped transient clear commits.</returns>
    Task ClearTransientAsync(ConversationKey key, CancellationToken cancellationToken);
}

/// <summary>
/// Outbound capability port for clearing the disposable in-memory purchase selection cache of one conversation.
/// </summary>
public interface IPurchaseSessionResetPort
{
    /// <summary>
    /// Removes any cached transient XUI purchase selection for <paramref name="key"/>.
    /// </summary>
    /// <param name="key">Exact bot and Telegram user conversation scope.</param>
    void Clear(ConversationKey key);
}

/// <summary>
/// Outbound capability port for cancelling unpublished public-channel composition drafts without recalling admitted
/// publication jobs.
/// </summary>
public interface IPublicChannelDraftResetPort
{
    /// <summary>
    /// Cancels only an unpublished composition draft owned by <paramref name="key"/>.
    /// </summary>
    /// <param name="key">Exact bot and Telegram user conversation scope.</param>
    void CancelDraft(ConversationKey key);
}

/// <summary>
/// Result of evaluating pre-access-check navigation commands on an incoming Telegram message.
/// </summary>
/// <param name="HasNavigationCommand"><c>true</c> when an addressed <c>/start</c> or allowed owned <c>/refresh</c> was parsed.</param>
/// <param name="Command">Parsed navigation command when <paramref name="HasNavigationCommand"/> is <c>true</c>.</param>
/// <param name="IsOwnedPaymentReturn"><c>true</c> when an owned-bot payment-return command was parsed.</param>
/// <param name="ShouldResetConversation">
/// <c>true</c> when the bot-scoped transient conversation must be cleared before menu access checks run.
/// </param>
public readonly record struct ConversationPreAccessDecision(
    bool HasNavigationCommand,
    TelegramNavigationCommand Command,
    bool IsOwnedPaymentReturn,
    bool ShouldResetConversation);

/// <summary>
/// Coordinates ADR-008 pre-access navigation parsing and strictly scoped conversation resets across bots.
/// </summary>
/// <remarks>
/// Guarantees that <c>/start</c> on owned and tenant bots and <c>/refresh</c> on owned bots only clear transient
/// conversation state, disposable session caches, and unpublished channel drafts for that exact
/// <see cref="ConversationKey"/> before blocking and mandatory-join checks run, while leaving durable orders,
/// receipts, claims, wallets, and sibling bots untouched.
/// </remarks>
public static class ConversationResetCoordinator
{
    /// <summary>
    /// Evaluates whether an incoming message triggers a pre-access conversation reset for the receiving bot family.
    /// </summary>
    /// <param name="botKind">Ownership kind of the bot handling the update.</param>
    /// <param name="messageText">Raw Telegram message text.</param>
    /// <param name="currentBotUsername">Username of the receiving bot used to validate <c>@mention</c> suffixes.</param>
    /// <returns>
    /// A <see cref="ConversationPreAccessDecision"/> distinguishing owned vs tenant <c>/refresh</c> rules and owned
    /// payment-return handling.
    /// </returns>
    /// <remarks>
    /// Tenant bots deliberately pass <c>allowRefresh: false</c> so <c>/refresh</c> never resets tenant conversations.
    /// Foreign <c>@OtherBot</c> mentions return <see cref="ConversationPreAccessDecision.ShouldResetConversation"/> as
    /// <c>false</c>.
    /// </remarks>
    /// <example>
    /// <code>
    /// var decision = ConversationResetCoordinator.EvaluatePreAccessReset(BotOwnershipKind.Tenant, "/refresh", "ShopBot");
    /// // decision.ShouldResetConversation == false
    /// </code>
    /// </example>
    public static ConversationPreAccessDecision EvaluatePreAccessReset(
        BotOwnershipKind botKind,
        string? messageText,
        string? currentBotUsername)
    {
        var isOwned = botKind == BotOwnershipKind.Owned;
        var hasNavigationCommand = TelegramNavigationCommandParser.TryParse(
            messageText,
            currentBotUsername,
            allowRefresh: isOwned,
            out var command);
        var isOwnedPaymentReturn = isOwned &&
            TelegramNavigationCommandParser.TryParsePaymentReturn(messageText, currentBotUsername, out _);

        return new ConversationPreAccessDecision(
            hasNavigationCommand,
            command,
            isOwnedPaymentReturn,
            hasNavigationCommand || isOwnedPaymentReturn);
    }

    /// <summary>
    /// Clears transient conversation state, disposable purchase session cache, and unpublished channel drafts for one
    /// validated <see cref="ConversationKey"/>.
    /// </summary>
    /// <param name="key">Exact bot and positive Telegram user id scope.</param>
    /// <param name="stateReset">Persisted transient state reset port.</param>
    /// <param name="sessionReset">Disposable in-memory purchase session reset port.</param>
    /// <param name="draftReset">Optional unpublished public-channel draft cancellation port.</param>
    /// <param name="cancellationToken">Cancellation token checked before any write begins.</param>
    /// <returns>A task completing after the scoped reset finishes.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="key"/> does not identify a positive Telegram user conversation.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="stateReset"/> or <paramref name="sessionReset"/> is <c>null</c>.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when <paramref name="cancellationToken"/> is already cancelled before state mutation begins.
    /// </exception>
    /// <example>
    /// <code>
    /// await ConversationResetCoordinator.ResetConversationAsync(key, statePort, sessionPort, draftPort, ct);
    /// </code>
    /// </example>
    public static async Task ResetConversationAsync(
        ConversationKey key,
        IConversationTransientResetPort stateReset,
        IPurchaseSessionResetPort sessionReset,
        IPublicChannelDraftResetPort? draftReset,
        CancellationToken cancellationToken)
    {
        if (key.TelegramUserId <= 0)
            throw new ArgumentOutOfRangeException(nameof(key), "A positive Telegram user id is required.");

        ArgumentNullException.ThrowIfNull(stateReset);
        ArgumentNullException.ThrowIfNull(sessionReset);

        cancellationToken.ThrowIfCancellationRequested();
        draftReset?.CancelDraft(key);
        await stateReset.ClearTransientAsync(key, cancellationToken);
        sessionReset.Clear(key);
    }
}
