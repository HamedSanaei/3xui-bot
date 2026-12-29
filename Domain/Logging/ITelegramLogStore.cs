namespace Adminbot.Domain.Logging;

/// <summary>Durable audit delivery and backup generations, independent of business settlement.</summary>
/// <remarks>One leased host owns delivery. Never log stored text, tokens or destinations, or infer payment
/// success from a notification. All calls own short units of work; no Telegram I/O under database locks.</remarks>
internal interface ITelegramLogStore : IAsyncDisposable
{
    /// <summary>Appends one audit envelope and, for payments, advances backup intent in the same transaction.</summary>
    /// <param name="item">Required private producer snapshot with its exact internal bot and original destinations.</param>
    /// <returns>Committed local log id, not a provider or payment identifier.</returns>
    /// <remarks>No wallet mutation. A delivery retry never repeats this append.</remarks>
    /// <example><code>var id = await store.EnqueueAsync(item);</code></example>
    Task<long> EnqueueAsync(TelegramLogOutboxItem item);

    /// <summary>Requests a global backup without manufacturing a payment event.</summary>
    /// <param name="botId">Internal fallback sender key; empty when unconfigured.</param>
    /// <param name="backupChannelId">Fallback private backup destination, possibly empty, never logged.</param>
    /// <returns>Completes after incrementing the durable generation.</returns>
    /// <remarks>Never advances coverage before upload.</remarks>
    Task RequestBackupAsync(string botId, string backupChannelId);

    /// <summary>Releases in-flight work only after exclusive host admission at startup.</summary>
    /// <param name="nowUtc">Current UTC retry instant.</param>
    /// <returns>Count of recovered leases, possibly zero.</returns>
    Task<int> ResetAllSendingAsync(DateTime nowUtc);

    /// <summary>Expires stale leases and lists a bounded page by priority and original id.</summary>
    /// <param name="nowUtc">Current UTC due cutoff.</param>
    /// <param name="limit">Positive page size in messages.</param>
    /// <returns>Detached private candidates, possibly empty; claim each before sending.</returns>
    Task<IReadOnlyList<TelegramLogOutboxItem>> LoadCandidatesAsync(DateTime nowUtc, int limit = 96);

    /// <summary>Reserves one due audit row before any Telegram call.</summary>
    /// <param name="id">Positive outbox id.</param>
    /// <param name="attempt">One-based attempt number from the dispatcher.</param>
    /// <param name="leaseUntilUtc">Future UTC lease deadline.</param>
    /// <param name="nowUtc">Current UTC due cutoff.</param>
    /// <returns>True only when this caller acquired the pending row.</returns>
    Task<bool> ClaimAsync(long id, int attempt, DateTime leaseUntilUtc, DateTime nowUtc);

    /// <summary>Removes only the delivered audit record; backup intent is independent.</summary>
    /// <param name="id">Delivered log id under the single active dispatcher.</param>
    /// <returns>Completes after deletion or an already absent record.</returns>
    Task AcknowledgeAsync(long id);

    /// <summary>Schedules a delivery retry or a terminal failure without replaying business actions.</summary>
    /// <param name="id">Claimed audit id.</param>
    /// <param name="nextAttemptUtc">Next eligible UTC time.</param>
    /// <param name="error">Bounded operational reason; never include a raw response.</param>
    /// <param name="nowUtc">Current UTC attempt instant.</param>
    /// <param name="deadLetter">True for terminal delivery failures.</param>
    /// <returns>Completes after the conditional update.</returns>
    Task FailAsync(long id, DateTime nextAttemptUtc, string error, DateTime nowUtc, bool deadLetter);

    /// <summary>Reads aggregate audit queue health without customer data.</summary>
    /// <returns>Pending and terminal counts across all routes.</returns>
    Task<(int Pending, int DeadLetter)> GetCountsAsync();

    /// <summary>Deletes expired terminal delivery evidence only.</summary>
    /// <param name="cutoffUtc">Exclusive UTC retention cutoff.</param>
    /// <returns>Number of purged terminal audit messages.</returns>
    Task<int> PurgeDeadLettersAsync(DateTime cutoffUtc);

    /// <summary>Performs only provider-supported local maintenance.</summary>
    /// <returns>Completes immediately for server-managed checkpoints.</returns>
    Task CheckpointAsync();

    /// <summary>Reads the singleton backup generation without claiming delivery.</summary>
    /// <returns>Requested and covered generations and private fallback routing.</returns>
    Task<(long Requested, long Covered, string BotId, string ChannelId)> ReadBackupAsync();

    /// <summary>Acknowledges a captured generation after the entire backup was delivered.</summary>
    /// <param name="generation">Previously observed positive generation, not a new read after upload.</param>
    /// <returns>Completes after the monotonic acknowledgement, preserving concurrent requests.</returns>
    Task CoverBackupAsync(long generation);
}
