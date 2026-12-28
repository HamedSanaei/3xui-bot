namespace Adminbot.Domain.Routing;

/// <summary>
/// Canonical durable status strings persisted in <c>TelegramUpdateInbox</c>.
/// </summary>
/// <remarks>
/// Only <see cref="Queued"/> and <see cref="Running"/> participate in per-bot/per-user FIFO blocking. Terminal
/// review and error receipts preserve deduplication and operator audit trails without stalling later customer updates.
/// </remarks>
public static class TelegramInboxStatuses
{
    /// <summary>Durably accepted update waiting for its bot/user lane head to be claimed.</summary>
    public const string Queued = "queued";

    /// <summary>Update currently claimed by the scheduler and executing in its bot/user lane.</summary>
    public const string Running = "running";

    /// <summary>Update executed cleanly; private payload has been erased.</summary>
    public const string Completed = "completed";

    /// <summary>
    /// Terminal receipt indicating handler interruption, cancellation, or unresolved business creation requiring
    /// operator review without replaying the original update.
    /// </summary>
    public const string CompletedWithReview = "completed_with_review";

    /// <summary>Terminal receipt indicating a non-reviewable handler error; private payload has been erased.</summary>
    public const string CompletedWithError = "completed_with_error";

    /// <summary>Legacy pre-finalization uncertain state converted to <see cref="CompletedWithReview"/> on recovery.</summary>
    public const string Uncertain = "uncertain";
}

/// <summary>
/// Validated bounded execution limits for the durable Telegram update scheduler.
/// </summary>
/// <param name="MaxConcurrency">Maximum concurrent active update handlers across all lanes (1 to 256).</param>
/// <param name="QueueCapacity">Maximum unfinished queued/running durable updates admitted before backpressure (1 to 100,000).</param>
/// <param name="ShutdownDrainSeconds">Graceful shutdown drain deadline in seconds (1 to 600).</param>
public readonly record struct TelegramQueueLimits(int MaxConcurrency, int QueueCapacity, int ShutdownDrainSeconds)
{
    /// <summary>Minimum allowed concurrent handlers.</summary>
    public const int MinConcurrency = 1;

    /// <summary>Maximum allowed concurrent handlers.</summary>
    public const int MaxAllowedConcurrency = 256;

    /// <summary>Minimum allowed durable admission capacity.</summary>
    public const int MinQueueCapacity = 1;

    /// <summary>Maximum allowed durable admission capacity.</summary>
    public const int MaxAllowedQueueCapacity = 100000;

    /// <summary>Minimum allowed shutdown drain deadline in seconds.</summary>
    public const int MinShutdownDrainSeconds = 1;

    /// <summary>Maximum allowed shutdown drain deadline in seconds.</summary>
    public const int MaxAllowedShutdownDrainSeconds = 600;

    /// <summary>
    /// Validates all three bounded scheduler limits and throws when any value falls outside supported bounds.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown with the matching property name when concurrency, queue capacity, or shutdown drain seconds is out of
    /// range.
    /// </exception>
    /// <remarks>
    /// Prevents misconfiguration from creating unbounded task fan-out, zero-capacity deadlocks, or infinite shutdown
    /// hangs.
    /// </remarks>
    /// <example>
    /// <code>
    /// new TelegramQueueLimits(16, 1000, 15).Validate();
    /// </code>
    /// </example>
    public void Validate()
    {
        if (MaxConcurrency is < MinConcurrency or > MaxAllowedConcurrency)
            throw new ArgumentOutOfRangeException("TelegramUpdateMaxConcurrency");

        if (QueueCapacity is < MinQueueCapacity or > MaxAllowedQueueCapacity)
            throw new ArgumentOutOfRangeException("TelegramUpdateQueueCapacity");

        if (ShutdownDrainSeconds is < MinShutdownDrainSeconds or > MaxAllowedShutdownDrainSeconds)
            throw new ArgumentOutOfRangeException("TelegramUpdateShutdownDrainSeconds");
    }
}

/// <summary>
/// Classifies handler completion outcomes into durable inbox terminal statuses.
/// </summary>
public static class TelegramInboxTerminalPolicy
{
    /// <summary>Coarse failure code emitted when an update leaves an unresolved XUI creation claim.</summary>
    public const string CreationRequiresReview = "creation_requires_review";

    /// <summary>Coarse failure code emitted when startup recovery converts an interrupted running claim.</summary>
    public const string ProcessInterrupted = "process_interrupted";

    /// <summary>Coarse failure code emitted when shutdown drain cancels an active handler.</summary>
    public const string ExecutionCancelled = "execution_cancelled";

    /// <summary>
    /// Determines the durable terminal inbox status for a completed handler claim.
    /// </summary>
    /// <param name="failureCode">
    /// <c>null</c> when the handler succeeded cleanly; otherwise a coarse non-secret failure classification code.
    /// </param>
    /// <returns>
    /// <see cref="TelegramInboxStatuses.Completed"/> when <paramref name="failureCode"/> is <c>null</c>;
    /// <see cref="TelegramInboxStatuses.CompletedWithReview"/> for reviewable interruption/cancellation/creation
    /// uncertainty; otherwise <see cref="TelegramInboxStatuses.CompletedWithError"/>.
    /// </returns>
    /// <remarks>
    /// Every returned status is terminal so subsequent updates for the same bot/user lane are never permanently blocked.
    /// </remarks>
    /// <example>
    /// <code>
    /// var status = TelegramInboxTerminalPolicy.ClassifyStatus("creation_requires_review");
    /// // status == "completed_with_review"
    /// </code>
    /// </example>
    public static string ClassifyStatus(string? failureCode) =>
        failureCode == null
            ? TelegramInboxStatuses.Completed
            : failureCode is CreationRequiresReview or ProcessInterrupted or ExecutionCancelled
                ? TelegramInboxStatuses.CompletedWithReview
                : TelegramInboxStatuses.CompletedWithError;
}

/// <summary>
/// Metadata-only representation of one eligible FIFO lane head considered by the fair scheduler.
/// </summary>
/// <param name="Sequence">Durable monotonic users.db inbox acceptance sequence.</param>
/// <param name="BotId">Exact canonical internal runtime bot id owning the lane.</param>
/// <param name="TelegramUserId">Numeric Telegram actor id (or zero for the bot-scoped fallback lane).</param>
public readonly record struct TelegramLaneHead(long Sequence, string BotId, long TelegramUserId);

/// <summary>
/// Pure two-level round-robin selection policy ensuring fairness across bots and across users within each bot without
/// violating per-bot/per-user FIFO order.
/// </summary>
/// <remarks>
/// The durable inbox query supplies at most one oldest queued head per <c>(BotId, TelegramUserId)</c> lane. This
/// selector chooses which eligible lane head starts next: first advancing lexicographically past
/// <c>lastBotId</c> (wrapping around), then advancing numerically past that bot's last scheduled user id (wrapping
/// around). A single noisy bot or user therefore cannot starve sibling bots or sibling customers.
/// </remarks>
public static class TelegramLaneFairScheduler
{
    /// <summary>
    /// Removes user cursors for bots that currently have no ready lane heads so the cursor map stays bounded.
    /// </summary>
    /// <param name="ready">Current ready snapshot across all bots.</param>
    /// <param name="userCursors">Mutable per-bot last-scheduled Telegram user id map owned by the coordinator loop.</param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="ready"/> or <paramref name="userCursors"/> is <c>null</c>.
    /// </exception>
    /// <remarks>
    /// Pruning idle bots prevents stale bot ids from accumulating in memory over long process lifetimes.
    /// </remarks>
    /// <example>
    /// <code>
    /// TelegramLaneFairScheduler.PruneIdleCursors(readyHeads, userCursors);
    /// </code>
    /// </example>
    public static void PruneIdleCursors(
        IReadOnlyCollection<TelegramLaneHead> ready,
        IDictionary<string, long> userCursors)
    {
        ArgumentNullException.ThrowIfNull(ready);
        ArgumentNullException.ThrowIfNull(userCursors);

        var activeBots = new HashSet<string>(ready.Select(x => x.BotId), StringComparer.Ordinal);
        foreach (var idleBot in userCursors.Keys.Where(bot => !activeBots.Contains(bot)).ToArray())
            userCursors.Remove(idleBot);
    }

    /// <summary>
    /// Selects the next eligible lane head using round-robin bot order and per-bot user-id cursor rotation.
    /// </summary>
    /// <param name="eligible">
    /// Non-empty collection of currently eligible lane heads (already filtered for availability and active slots).
    /// </param>
    /// <param name="lastBotId">
    /// Internal bot id selected on the immediately preceding dispatch turn, or <c>null</c> on startup. Updated by
    /// callers to the returned head's <see cref="TelegramLaneHead.BotId"/>.
    /// </param>
    /// <param name="userCursors">
    /// Per-bot last-scheduled user id map; updated in place with the chosen head's
    /// <see cref="TelegramLaneHead.TelegramUserId"/>.
    /// </param>
    /// <returns>The next fair <see cref="TelegramLaneHead"/> to claim and execute.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="eligible"/> or <paramref name="userCursors"/> is <c>null</c>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when <paramref name="eligible"/> is empty.
    /// </exception>
    /// <remarks>
    /// Because callers pass at most one ready head per <c>(BotId, TelegramUserId)</c> lane, rotating across bots and
    /// users can never reorder two queued updates belonging to the same user in the same bot.
    /// </remarks>
    /// <example>
    /// <code>
    /// var next = TelegramLaneFairScheduler.SelectNext(eligible, lastBot, userCursors);
    /// lastBot = next.BotId;
    /// </code>
    /// </example>
    public static TelegramLaneHead SelectNext(
        IReadOnlyList<TelegramLaneHead> eligible,
        string? lastBotId,
        IDictionary<string, long> userCursors)
    {
        ArgumentNullException.ThrowIfNull(eligible);
        ArgumentNullException.ThrowIfNull(userCursors);
        if (eligible.Count == 0)
            throw new InvalidOperationException("At least one eligible lane head is required.");

        var bots = eligible
            .Select(x => x.BotId)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        var nextIndex = bots.FindIndex(x => string.CompareOrdinal(x, lastBotId) > 0);
        var selectedBot = bots[nextIndex < 0 ? 0 : nextIndex];

        var heads = eligible
            .Where(x => string.Equals(x.BotId, selectedBot, StringComparison.Ordinal))
            .OrderBy(x => x.TelegramUserId)
            .ToList();

        var lastUser = userCursors.TryGetValue(selectedBot, out var cursor) ? cursor : -1L;
        var selectedIndex = heads.FindIndex(x => x.TelegramUserId > lastUser);
        var selected = heads[selectedIndex < 0 ? 0 : selectedIndex];

        userCursors[selectedBot] = selected.TelegramUserId;
        return selected;
    }
}
