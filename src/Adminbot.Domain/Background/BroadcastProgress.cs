namespace Adminbot.Domain.Background;

/// <summary>What the transport can actually prove about a single recipient or final owner summary.</summary>
public enum BroadcastOutcome
{
    /// <summary>Interrupted, timed out, server error or missing acknowledgement; never resend automatically.</summary>
    Uncertain,
    /// <summary>The original send has a positive Telegram message id.</summary>
    Sent,
    /// <summary>Telegram explicitly rejected markup, then acknowledged the plain-text send.</summary>
    SentPlain,
    /// <summary>Private delivery was explicitly blocked by the recipient.</summary>
    Blocked,
    /// <summary>A definite rejection cannot be repaired by retrying this payload.</summary>
    Rejected,
    /// <summary>A definite flood rejection or proven pre-dispatch route deferral; bounded retry is safe.</summary>
    Deferred
}

/// <summary>Sanitized Telegram outcome. Never contains payload, raw exception, source URI or credentials.</summary>
/// <param name="Outcome">Proven outcome of this position. The default struct means unknown, not success.</param>
/// <param name="Code">Telegram error code or zero for local failures or success.</param>
/// <param name="WaitSeconds">Minimum wait in seconds for a safe retry, normally from Telegram's RetryAfter field.</param>
public readonly record struct BroadcastResult(BroadcastOutcome Outcome, int Code = 0, int WaitSeconds = 0);

/// <summary>Pure cursor transitions used for both normal completion and recovery after a lost send acknowledgement.</summary>
public static class BroadcastProgress
{
    /// <summary>Finishes one claimed position, or reschedules just that position after a proven rejection.</summary>
    /// <param name="job">Required private working copy of the claimed job, before advancing its revision.</param>
    /// <param name="result">Sanitized result from the pinned sender or a default uncertain result from recovery.</param>
    /// <param name="now">Current UTC time from the storage clock.</param>
    /// <param name="maxRetries">Non-negative configured recipient retry budget. The final summary permits one flood retry.</param>
    /// <param name="spacing">Non-negative minimum inter-message delay from the broadcast configuration.</param>
    /// <remarks>The caller must commit under the claimed revision. No Telegram, database or financial work is done here.
    /// The cursor never rewinds. Even on exhaustion a rate limit delays the next recipient. The final summary is
    /// separate from recipient counts; an ambiguous summary never sends another one or reopens the campaign.</remarks>
    /// <exception cref="InvalidOperationException">The snapshot is not a live send attempt.</exception>
    /// <example><code>BroadcastProgress.Finish(job, result, now, 3, TimeSpan.FromMilliseconds(100));</code></example>
    public static void Finish(BroadcastJob job, BroadcastResult result, DateTime now, int maxRetries, TimeSpan spacing)
    {
        if (job.SendStartedAtUtc is null || job.CompletedAtUtc.HasValue || job.Processed > job.Total)
            throw new InvalidOperationException("Broadcast is not awaiting a result.");

        job.SendStartedAtUtc = null;
        job.UpdatedAtUtc = now;
        job.NotBeforeUtc = now.Add(spacing);
        var summary = job.Processed == job.Total;
        if (result.Outcome == BroadcastOutcome.Deferred)
        {
            var deadline = now.AddSeconds(Math.Max(0, result.WaitSeconds) + 1L);
            if (job.NotBeforeUtc < deadline) job.NotBeforeUtc = deadline;
            if (job.PositionRetries < (summary ? 1 : maxRetries))
            {
                job.PositionRetries++;
                if (!summary) job.RetryAttempts++;
                return;
            }
        }

        job.PositionRetries = 0;
        if (summary)
        {
            job.CompletedAtUtc = now;
            job.SummaryUncertain = result.Outcome == BroadcastOutcome.Uncertain;
            job.SourceChat = job.Text = null;
            return;
        }

        job.Processed++;
        switch (result.Outcome)
        {
            case BroadcastOutcome.SentPlain:
                job.MarkdownFallbackSent++;
                job.Sent++;
                return;
            case BroadcastOutcome.Sent:
                job.Sent++;
                return;
            case BroadcastOutcome.Blocked:
                job.Blocked++;
                break;
            case BroadcastOutcome.Uncertain:
                job.Uncertain++;
                break;
            default:
                job.Failed++;
                break;
        }

        job.LastErrorCode = result.Code;
        job.LastError = result.Outcome.ToString();
    }
}
