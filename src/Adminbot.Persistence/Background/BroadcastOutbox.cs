using Adminbot.Application.Background;
using Adminbot.Domain.Background;
using Microsoft.EntityFrameworkCore;

namespace Adminbot.Persistence.Background;

/// <summary>EF-backed acceptance, send fencing and cursor updates using short independent users.db contexts.</summary>
/// <remarks>Private payloads never enter application logs. No method holds a transaction while invoking Telegram.</remarks>
public sealed class BroadcastOutbox : IBroadcastOutbox
{
    /// <summary>Bounded lifetime of an unacknowledged send. Expiry consumes the position rather than resending.</summary>
    private static readonly TimeSpan SendLease = TimeSpan.FromMinutes(2);
    private readonly Func<DbContext> _open;
    private readonly TimeProvider _clock;

    /// <summary>Creates a process-safe outbox without retaining a mutable EF context.</summary>
    /// <param name="open">Required users database context factory; each invocation transfers disposal to this store.</param>
    /// <param name="clock">Optional UTC source for leases and flood deadlines, defaulting to the host clock.</param>
    /// <remarks>Store instances share only database evidence, never cached recipient lists.</remarks>
    /// <example><code>var store = new BroadcastOutbox(factory.CreateDbContext);</code></example>
    public BroadcastOutbox(Func<DbContext> open, TimeProvider? clock = null)
    {
        _open = open;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>Accepts exactly one audience for each originating management bot, chat and confirmation message.</summary>
    /// <param name="job">New detached job with both numeric bot identities and exact internal bot keys.</param>
    /// <param name="chats">Distinct positive private chat ids validated against the selected audience, in send order.</param>
    /// <param name="token">Cancellation before committing the acceptance transaction.</param>
    /// <returns>Detached original job including on a concurrent duplicate; contents are private, not for logs.</returns>
    /// <remarks>One transaction inserts all pages and the cursor. Use the same UTC source for acceptance and lease deadlines.
    /// A duplicate cannot replace the sender or shift the original start time.</remarks>
    /// <exception cref="ArgumentException">The audience or management identity is invalid.</exception>
    /// <exception cref="InvalidOperationException">Another actor or sender already owns this confirmation.</exception>
    /// <example><code>var accepted = await outbox.AcceptAsync(job, recipients, token);</code></example>
    public async Task<BroadcastJob> AcceptAsync(BroadcastJob job, IReadOnlyCollection<long> chats, CancellationToken token)
    {
        if (job.OriginMessageId <= 0 || job.AdminChatId == 0 || job.StatusMessageId <= 0 ||
            job.StatusIdentity <= 0 || job.SenderIdentity <= 0 || job.RequestedByTelegramUserId <= 0 ||
            job.Total != chats.Count || chats.Any(id => id <= 0) || chats.Distinct().Count() != chats.Count)
            throw new ArgumentException("Invalid broadcast admission.");

        var prior = await FindOriginalAsync(job, token);
        if (prior is not null) return prior;

        await using var db = _open();
        job.CreatedAtUtc = job.UpdatedAtUtc = job.NotBeforeUtc = _clock.GetUtcNow().UtcDateTime;
        db.Add(job);
        var index = 0;
        foreach (var page in chats.Chunk(BroadcastPage.Width))
            db.Add(new BroadcastPage { JobId = job.Id, Page = index++, Addresses = page });
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateException)
        {
            // Only a proven duplicate is recoverable. Schema, I/O and identity failures must surface.
            prior = await FindOriginalAsync(job, token);
            if (prior is not null) return prior;
            throw;
        }
        return job;
    }

    /// <summary>Resolves an original confirmation without trusting a replacement audience.</summary>
    /// <param name="job">Attempted management identity, origin and requested sender.</param>
    /// <param name="token">Cancellation for the independent read.</param>
    /// <returns>The detached original campaign, or null for a new confirmation.</returns>
    /// <exception cref="InvalidOperationException">The same origin was presented by a different actor or bot.</exception>
    /// <remarks>Used before acceptance and after a write race. Credentials, payloads and audiences are never compared or logged.</remarks>
    /// <example><code>var existing = await FindOriginalAsync(submission, token);</code></example>
    private async Task<BroadcastJob?> FindOriginalAsync(BroadcastJob job, CancellationToken token)
    {
        await using var db = _open();
        var prior = await db.Set<BroadcastJob>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.StatusIdentity == job.StatusIdentity && x.AdminChatId == job.AdminChatId &&
            x.OriginMessageId == job.OriginMessageId, token);
        if (prior is not null && (prior.SenderIdentity != job.SenderIdentity || prior.SenderBotId != job.SenderBotId ||
            prior.StatusBotId != job.StatusBotId || prior.RequestedByTelegramUserId != job.RequestedByTelegramUserId))
            throw new InvalidOperationException("Broadcast confirmation identity differs.");
        return prior;
    }

    /// <summary>Reads current progress by opaque id without acquiring send authority.</summary>
    /// <param name="id">Nonempty opaque callback identifier, never a chat id.</param>
    /// <param name="token">Caller cancellation for the independent read.</param>
    /// <returns>A detached job or null. Verify actor and route before use; never log its payload.</returns>
    /// <remarks>Refresh cannot enqueue, claim or advance any position.</remarks>
    /// <example><code>var snapshot = await outbox.FindAsync(id, token);</code></example>
    public async Task<BroadcastJob?> FindAsync(string id, CancellationToken token)
    {
        await using var db = _open();
        return await db.Set<BroadcastJob>().AsNoTracking().SingleOrDefaultAsync(j => j.Id == id, token);
    }

    /// <summary>Claims the next due position of a sender's oldest campaign, or returns an abandoned barrier for recovery.</summary>
    /// <param name="token">Host cancellation for preparation, not sent to Telegram by this store.</param>
    /// <returns>One detached, committed turn, or null if nothing is due or a concurrent writer won. Expired turns must not send.</returns>
    /// <remarks>Only one bounded page is materialized. Different senders can progress around a delayed campaign.
    /// The conditional revision write precedes the network call; shutdown between those steps cannot authorize a replay.</remarks>
    /// <example><code>var turn = await store.ClaimAsync(stoppingToken);</code></example>
    public async Task<BroadcastTurn?> ClaimAsync(CancellationToken token)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        await using var db = _open();
        var open = db.Set<BroadcastJob>().Where(j => j.CompletedAtUtc == null);
        var job = await open.Where(j => j.NotBeforeUtc <= now &&
                !open.Any(older => older.SenderIdentity == j.SenderIdentity &&
                    (older.CreatedAtUtc < j.CreatedAtUtc || (older.CreatedAtUtc == j.CreatedAtUtc && string.Compare(older.Id, j.Id) < 0))))
            .OrderBy(j => j.NotBeforeUtc).ThenBy(j => j.Id).FirstOrDefaultAsync(token);
        if (job is null) return null;
        if (job.SendStartedAtUtc.HasValue)
            return new BroadcastTurn(job, 0, Expired: true);

        long chat = job.AdminChatId;
        if (job.Processed < job.Total)
        {
            var pageNumber = job.Processed / BroadcastPage.Width;
            var page = await db.Set<BroadcastPage>().AsNoTracking()
                .SingleAsync(p => p.JobId == job.Id && p.Page == pageNumber, token);
            chat = page.Addresses[job.Processed % BroadcastPage.Width];
        }

        job.Revision++;
        job.UpdatedAtUtc = now;
        job.SendStartedAtUtc = now;
        job.NotBeforeUtc = now.Add(SendLease);
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateConcurrencyException) { return null; }
        return new BroadcastTurn(job, chat, Expired: false);
    }

    /// <summary>Consumes only the current revision and erases private recipient pages once the summary is terminal.</summary>
    /// <param name="turn">Committed claim, or abandoned attempt eligible only for uncertainty accounting.</param>
    /// <param name="result">Sanitized transport result. Ignored for abandoned attempts.</param>
    /// <param name="maxRetries">Non-negative recipient deferral budget from broadcast settings.</param>
    /// <param name="spacing">Configured delay between consecutive sends, at least 50 milliseconds.</param>
    /// <param name="token">Storage cancellation, independent of the original network call when a result is known.</param>
    /// <returns>Completes after a conditional save or a harmless lost race; no further action by the caller.</returns>
    /// <remarks>Revision and page cleanup participate in one transaction. A late acknowledgement cannot rewind a
    /// recovered cursor or change a later recipient. Completed status remains refreshable until retention cleanup.</remarks>
    /// <example><code>await store.FinishAsync(turn, result, 3, spacing, CancellationToken.None);</code></example>
    public async Task FinishAsync(BroadcastTurn turn, BroadcastResult result, int maxRetries, TimeSpan spacing, CancellationToken token)
    {
        await using var db = _open();
        var job = await db.Set<BroadcastJob>().SingleOrDefaultAsync(j => j.Id == turn.Job.Id &&
            j.Revision == turn.Job.Revision && j.SendStartedAtUtc != null, token);
        if (job is null) return;
        BroadcastProgress.Finish(job, turn.Expired ? default : result, _clock.GetUtcNow().UtcDateTime, maxRetries, spacing);
        job.Revision++;
        try
        {
            if (job.CompletedAtUtc.HasValue)
            {
                await using var tx = await db.Database.BeginTransactionAsync(token);
                await db.SaveChangesAsync(token);
                await db.Set<BroadcastPage>().Where(p => p.JobId == job.Id).ExecuteDeleteAsync(token);
                await tx.CommitAsync(token);
            }
            else await db.SaveChangesAsync(token);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another host resolved the same revision. Its progress is authoritative.
        }
    }
}
