using Adminbot.Domain.Background;

namespace Adminbot.Application.Background;

/// <summary>One detached cursor under a durable send barrier. A recovered barrier has no authority to send again.</summary>
/// <param name="Job">Private detached job snapshot. Never log its content or forward it to a different bot.</param>
/// <param name="ChatId">Exact recipient or admin Telegram chat id. Zero for recovery without any transport.</param>
/// <param name="Expired">True if an earlier host may already have attempted this position.</param>
public sealed record BroadcastTurn(BroadcastJob Job, long ChatId, bool Expired)
{
    /// <summary>True only after every recipient has a terminal outcome. Route to the status bot, not the tenant sender.</summary>
    public bool IsSummary => Job.Processed == Job.Total;
}

/// <summary>Storage port for a single committed broadcast audience and its monotonic, tenant-bound progress.</summary>
public interface IBroadcastOutbox
{
    /// <summary>Atomically stores the original audience, or returns the accepted job on duplicate confirmation.</summary>
    /// <param name="job">New job pinned to both real bot identities, management chat and positive confirmation message id.</param>
    /// <param name="chats">Preauthorized, distinct positive chat ids for this sender only, possibly empty.</param>
    /// <param name="token">Cancellation before the acceptance transaction commits.</param>
    /// <returns>Detached original job. Repeated submissions never replace the recipient list or message.</returns>
    /// <remarks>No external sends inside admission. The caller must not use the returned payload for logging.</remarks>
    /// <exception cref="ArgumentException">Identities, recipient count or addresses are invalid.</exception>
    /// <exception cref="InvalidOperationException">An existing confirmation belongs to another actor or bot.</exception>
    /// <example><code>var accepted = await outbox.AcceptAsync(job, recipients, token);</code></example>
    Task<BroadcastJob> AcceptAsync(BroadcastJob job, IReadOnlyCollection<long> chats, CancellationToken token);

    /// <summary>Reads a status snapshot without authorizing an edit or delivery.</summary>
    /// <param name="id">Opaque job id from a progress callback.</param>
    /// <param name="token">Caller cancellation for the store read.</param>
    /// <returns>Detached private snapshot or null. Verify bot, requester and admin chat before editing status.</returns>
    /// <remarks>Does not load audience pages or claim a turn.</remarks>
    /// <example><code>var snapshot = await outbox.FindAsync(jobId, token);</code></example>
    Task<BroadcastJob?> FindAsync(string id, CancellationToken token);

    /// <summary>Fences one due recipient or returns an expired attempt for local recovery only.</summary>
    /// <param name="token">Host cancellation for admission and snapshot reads.</param>
    /// <returns>One detached send authority, an expired fence, or null if all eligible work is already claimed or delayed.</returns>
    /// <remarks>Only this operation can grant authority. A transport must never be called on an expired turn.</remarks>
    /// <example><code>var turn = await outbox.ClaimAsync(token);</code></example>
    Task<BroadcastTurn?> ClaimAsync(CancellationToken token);

    /// <summary>Conditionally records the result of one fenced turn, ignoring a stale writer.</summary>
    /// <param name="turn">Exact cursor and revision returned by the claim operation.</param>
    /// <param name="result">Sanitized outcome; recovery always consumes as uncertain.</param>
    /// <param name="maxRetries">Non-negative recipient retry limit for proven deferrals.</param>
    /// <param name="spacing">Minimum delay between recipients on this campaign, at least 50 milliseconds.</param>
    /// <param name="token">Persistence token normally independent of shutdown following transport acknowledgement.</param>
    /// <returns>Completes after conditional progress and any completed payload cleanup. Never causes a send.</returns>
    /// <remarks>Save a proven reply even if shutdown was requested. Never advance a newer claim from an old turn.</remarks>
    /// <example><code>await outbox.FinishAsync(turn, result, 3, TimeSpan.FromMilliseconds(100), CancellationToken.None);</code></example>
    Task FinishAsync(BroadcastTurn turn, BroadcastResult result, int maxRetries, TimeSpan spacing, CancellationToken token);
}

/// <summary>Coordinates one broadcast turn, deliberately separating transport from durable writes.</summary>
public static class BroadcastDispatch
{
    /// <summary>Attempts at most one send, or consumes a stale claim without invoking the adapter.</summary>
    /// <param name="outbox">Required shared store with conditional revision writes.</param>
    /// <param name="send">Adapter for one bot-bound recipient or owner summary, including any explicit format rejection.</param>
    /// <param name="retryLimit">Configured non-negative maximum number of proven no-send retries.</param>
    /// <param name="spacing">Configured recipient spacing with the host minimum already applied.</param>
    /// <param name="token">Host shutdown token for claiming and performing a Telegram send.</param>
    /// <returns>True when a position was claimed or recovered; false when idle. This is not a delivery receipt.</returns>
    /// <remarks>If the process stops or persistence fails, the barrier remains. A later scan consumes it as uncertain.
    /// Delivery never executes within a transaction and cannot trigger payment settlement.</remarks>
    /// <example><code>await BroadcastDispatch.TryRunAsync(store, SendAsync, 3, delay, token);</code></example>
    public static async Task<bool> TryRunAsync(IBroadcastOutbox outbox, Func<BroadcastTurn, CancellationToken, Task<BroadcastResult>> send,
        int retryLimit, TimeSpan spacing, CancellationToken token)
    {
        var turn = await outbox.ClaimAsync(token);
        if (turn is null) return false;
        var result = turn.Expired ? default : await send(turn, token);
        await outbox.FinishAsync(turn, result, retryLimit, spacing, CancellationToken.None);
        return true;
    }
}
