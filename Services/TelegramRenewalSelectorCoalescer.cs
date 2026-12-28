using Adminbot.Domain.Conversations;
using Adminbot.Telegram.Routing;

/// <summary>Recognizes queued repeat clicks on an already completed account-renewal selector.</summary>
/// <remarks>
/// Compatibility adapter delegating burst coalescing to <see cref="RenewalSelectorCoalescer"/> in
/// <c>Adminbot.Telegram</c>. Only <c>x3:aren</c> and <c>x3:asren</c> are eligible; neither admits money nor mutates XUI.
/// </remarks>
internal sealed class TelegramRenewalSelectorCoalescer
{
    private readonly RenewalSelectorCoalescer _inner;

    /// <summary>Creates an isolated bounded selector tracker.</summary>
    /// <param name="clock">Optional test clock; null uses the system UTC clock.</param>
    /// <remarks>The scheduler owns one instance. No database, network, wallet, or financial authorization is accessed.</remarks>
    public TelegramRenewalSelectorCoalescer(TimeProvider clock = null) =>
        _inner = new RenewalSelectorCoalescer(clock);

    /// <summary>Checks a claimed update and invalidates old selector metadata on a different or later action.</summary>
    /// <param name="item">Claimed durable update containing its exact bot/user lane and UTC acceptance time.</param>
    /// <returns>True only for the same selector accepted before its preceding successful execution finished.</returns>
    /// <remarks>The caller acknowledges true results without entering account/state handlers. A false result must run normally.</remarks>
    /// <example><code>if (coalescer.ShouldCoalesce(item)) await executor.AcknowledgeRenewalSelectorAsync(item, token);</code></example>
    public bool ShouldCoalesce(TelegramUpdateWorkItem item) =>
        _inner.ShouldCoalesce(ToQueuedUpdate(item));

    /// <summary>Remembers a successful selector immediately before releasing its durable FIFO claim.</summary>
    /// <param name="item">Successfully executed original update, scoped by bot id and Telegram sender id.</param>
    /// <remarks>
    /// Failures and coalesced acknowledgements must not be recorded. Publish before terminal persistence wakes the
    /// next lane head; if persistence fails the running head still blocks that lane. No authorization is granted here.
    /// </remarks>
    /// <example><code>if (failure == null) coalescer.RecordSuccess(item);</code></example>
    public void RecordSuccess(TelegramUpdateWorkItem item) =>
        _inner.RecordSuccess(ToQueuedUpdate(item));

    /// <summary>Projects one inbox entry into the renewal selector coalescer.</summary>
    /// <param name="item">Required admitted Telegram work item with its original bot ID, sender, update and UTC admission time.</param>
    /// <returns>A transient view that retains the queue sequence and exact conversation key.</returns>
    /// <remarks>The same sender in another bot is a different queue. This projection does not acknowledge callbacks.</remarks>
    /// <example><code>var candidate = ToQueuedUpdate(item);</code></example>
    private static QueuedRenewalUpdate ToQueuedUpdate(TelegramUpdateWorkItem item) =>
        new(item.Sequence, new ConversationKey(item.Key.BotId, item.Key.TelegramUserId), item.Update, item.AcceptedAtUtc);
}
