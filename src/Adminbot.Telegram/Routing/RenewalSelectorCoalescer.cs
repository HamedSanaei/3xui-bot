using System.Globalization;
using Adminbot.Domain.Conversations;
using Telegram.Bot.Types;

namespace Adminbot.Telegram.Routing;

/// <summary>
/// Minimal metadata of one claimed durable update inspected by <see cref="RenewalSelectorCoalescer"/>.
/// </summary>
/// <param name="Sequence">Durable users.db inbox acceptance sequence.</param>
/// <param name="Key">Exact bot and Telegram user lane key.</param>
/// <param name="Update">Claimed private Telegram update; inspected in memory only and never logged.</param>
/// <param name="AcceptedAtUtc">UTC timestamp when the update was durably accepted into the inbox.</param>
public readonly record struct QueuedRenewalUpdate(
    long Sequence,
    ConversationKey Key,
    Update Update,
    DateTime AcceptedAtUtc);

/// <summary>
/// Recognizes queued burst repeats of already-completed read-only account-renewal selector clicks (<c>x3:aren</c> and
/// <c>x3:asren</c>) within the same bot, user, chat, message, target, and page.
/// </summary>
/// <remarks>
/// Only non-financial numeric account-card renewal selectors are eligible. Each update still keeps its durable FIFO
/// inbox claim and terminal receipt; coalescing only suppresses redundant panel reads when a duplicate tap arrived
/// while the original selector was already executing. Any intervening navigation, confirmation, financial callback,
/// failure, different target/message, or process restart clears suppression and executes normally (ADR-007).
/// </remarks>
public sealed class RenewalSelectorCoalescer
{
    /// <summary>Persian callback toast returned when a queued duplicate selector burst is acknowledged.</summary>
    public const string AcknowledgedMessage = "درخواست قبلی بررسی شد؛ نتیجه را در پیام ربات ببینید.";

    /// <summary>Maximum number of tracked bot/user lanes before evicting the oldest completion.</summary>
    public const int Capacity = 1024;

    /// <summary>Retention window from original selector completion (30 seconds).</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromSeconds(30);

    private readonly object _gate = new();
    private readonly Dictionary<ConversationKey, CompletedSelector> _completed = new();
    private readonly TimeProvider _clock;

    /// <summary>
    /// Creates an isolated, bounded renewal-selector coalescer.
    /// </summary>
    /// <param name="clock">Optional deterministic clock for testing; <c>null</c> uses <see cref="TimeProvider.System"/>.</param>
    public RenewalSelectorCoalescer(TimeProvider? clock = null) =>
        _clock = clock ?? TimeProvider.System;

    /// <summary>
    /// Checks whether a claimed update is an eligible queued repeat of a just-completed selector, and invalidates
    /// suppression on any other action.
    /// </summary>
    /// <param name="item">Claimed durable update metadata for the current bot/user lane.</param>
    /// <returns>
    /// <c>true</c> only when the exact same <c>x3:aren</c>/<c>x3:asren</c> target on the same chat message was accepted
    /// during the original successful execution and within <see cref="Retention"/>; otherwise <c>false</c>.
    /// </returns>
    /// <remarks>
    /// When <c>true</c>, callers send only the best-effort callback acknowledgement and skip invoking panel or state
    /// handlers. When <c>false</c>, callers must execute the full business handler normally.
    /// </remarks>
    /// <example>
    /// <code>
    /// if (coalescer.ShouldCoalesce(queuedUpdate)) { /* ACK only */ }
    /// </code>
    /// </example>
    public bool ShouldCoalesce(QueuedRenewalUpdate item)
    {
        lock (_gate)
        {
            if (TryParseSelector(item, out var selector) &&
                _completed.TryGetValue(item.Key, out var previous) &&
                selector == previous.Selector &&
                item.Sequence > previous.Sequence &&
                item.AcceptedAtUtc >= previous.AcceptedAtUtc &&
                item.AcceptedAtUtc <= previous.CompletedAtUtc &&
                _clock.GetUtcNow().UtcDateTime - previous.CompletedAtUtc < Retention)
            {
                return true;
            }

            // Intervening navigation, confirmations, or later deliberate clicks invalidate prior burst suppression.
            _completed.Remove(item.Key);
            return false;
        }
    }

    /// <summary>
    /// Records a successful original renewal selector immediately before releasing its durable FIFO claim.
    /// </summary>
    /// <param name="item">Successfully executed original selector update.</param>
    /// <remarks>
    /// Failures and coalesced acknowledgements must never call this method. No authorization or panel state is cached.
    /// </remarks>
    /// <example>
    /// <code>
    /// if (failure == null &amp;&amp; !coalesced) coalescer.RecordSuccess(queuedUpdate);
    /// </code>
    /// </example>
    public void RecordSuccess(QueuedRenewalUpdate item)
    {
        if (!TryParseSelector(item, out var selector))
            return;

        lock (_gate)
        {
            if (_completed.Count >= Capacity && !_completed.ContainsKey(item.Key))
                _completed.Remove(_completed.MinBy(pair => pair.Value.CompletedAtUtc).Key);

            _completed[item.Key] = new CompletedSelector(
                selector,
                item.Sequence,
                item.AcceptedAtUtc,
                _clock.GetUtcNow().UtcDateTime);
        }
    }

    /// <summary>
    /// Parses strictly the two read-only numeric account-card renewal selector callbacks (<c>x3:aren</c> and
    /// <c>x3:asren</c>).
    /// </summary>
    /// <param name="item">Private claimed update metadata.</param>
    /// <param name="selector">Parsed chat/message/client/page/origin tuple on success.</param>
    /// <returns><c>true</c> for an exact supported callback from the claimed lane's sender on a real chat message.</returns>
    private static bool TryParseSelector(QueuedRenewalUpdate item, out Selector selector)
    {
        selector = default;
        var callback = item.Update?.CallbackQuery;
        var message = callback?.Message;
        if (callback?.From?.Id != item.Key.TelegramUserId || message?.Chat == null || message.Id <= 0)
            return false;

        var parts = callback.Data?.Split(':');
        if (parts?.Length != 4 ||
            parts[0] != "x3" ||
            parts[1] is not ("aren" or "asren") ||
            !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var clientId) ||
            clientId <= 0 ||
            !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var page) ||
            page < 0)
        {
            return false;
        }

        selector = new Selector(message.Chat.Id, message.Id, clientId, page, parts[1]);
        return true;
    }

    /// <summary>Identifies a renewal menu tap within one bot and Telegram sender's queue.</summary>
    /// <param name="ChatId">Telegram chat ID from the callback message.</param>
    /// <param name="MessageId">Positive Telegram message ID within the chat.</param>
    /// <param name="ClientId">Positive numeric panel client ID from the selector, not proof of ownership.</param>
    /// <param name="Page">Nonnegative source list page.</param>
    /// <param name="Origin">Validated selector route: aren or asren.</param>
    private readonly record struct Selector(long ChatId, int MessageId, int ClientId, int Page, string Origin);

    /// <summary>Retains a recently completed selector solely to coalesce taps already queued during execution.</summary>
    /// <param name="Selector">Exact chat, message, client, page and route for this conversation.</param>
    /// <param name="Sequence">Original admission sequence; only later entries can be coalesced.</param>
    /// <param name="AcceptedAtUtc">UTC instant the first tap entered the durable inbox.</param>
    /// <param name="CompletedAtUtc">UTC completion instant; later user intent outside this interval remains independent.</param>
    private sealed record CompletedSelector(
        Selector Selector,
        long Sequence,
        DateTime AcceptedAtUtc,
        DateTime CompletedAtUtc);
}
