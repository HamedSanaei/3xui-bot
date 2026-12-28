namespace Adminbot.Domain.Background;

/// <summary>Durable progress for one accepted broadcast with an immutable audience and at most one active send.</summary>
/// <remarks>The management bot and the delivery bot can differ. Processed is a zero-based cursor; the final
/// position belongs only to the admin summary, never to the recipients. No wallet or account effects are involved.</remarks>
public sealed class BroadcastJob
{
    /// <summary>Opaque random identifier carried by the existing progress callback. Not an authorization token.</summary>
    public required string Id { get; init; }

    /// <summary>Original confirmation message inside the status bot and admin chat; stable across redelivery.</summary>
    public int OriginMessageId { get; init; }

    /// <summary>Numeric Telegram identity bound to the owned bot at acceptance. Never a bot token.</summary>
    public long StatusIdentity { get; init; }

    /// <summary>Numeric Telegram identity bound to the owned or tenant delivery route at acceptance.</summary>
    public long SenderIdentity { get; init; }

    /// <summary>One copy of the administrator's private text, cleared on completion. Never log or place in a callback.</summary>
    public string? Text { get; set; }

    /// <summary>Optional source channel username or numeric chat id for forwarding; cleared on completion.</summary>
    public string? SourceChat { get; set; }

    /// <summary>Source Telegram post id for forwarding, zero for ordinary text.</summary>
    public int SourceMessageId { get; init; }

    /// <summary>Monotonically increasing optimistic write fence for one job, independent of unrelated bots.</summary>
    public long Revision { get; set; }

    /// <summary>UTC send barrier. A lost attempt becomes uncertain after expiry, never eligible to repeat.</summary>
    public DateTime? SendStartedAtUtc { get; set; }

    /// <summary>Earliest UTC admission time, or the expiry of the current send barrier while in flight.</summary>
    public DateTime NotBeforeUtc { get; set; }

    /// <summary>Retries already scheduled for this position following definite rejections only.</summary>
    public int PositionRetries { get; set; }

    /// <summary>Recipients with a lost acknowledgement or interrupted barrier. Counted separately from proven failures.</summary>
    public int Uncertain { get; set; }

    /// <summary>Whether the final status message may have been delivered without an acknowledgement.</summary>
    public bool SummaryUncertain { get; set; }

    /// <summary>
    /// Telegram chat id where the status message is edited and the final summary is sent.
    /// </summary>
    public long AdminChatId { get; set; }

    /// <summary>
    /// Telegram message id of the refreshable status message.
    /// </summary>
    public int StatusMessageId { get; set; }

    /// <summary>
    /// Telegram user id of the admin or tenant owner who started the broadcast.
    /// </summary>
    public long RequestedByTelegramUserId { get; set; }

    /// <summary>
    /// Total number of unique recipient chats queued for the job.
    /// </summary>
    public int Total { get; set; }

    /// <summary>
    /// Number of queued recipient items that have reached a terminal sent, blocked, failed or uncertain state.
    /// </summary>
    public int Processed { get; set; }

    /// <summary>
    /// Number of recipient messages successfully sent or forwarded.
    /// </summary>
    public int Sent { get; set; }

    /// <summary>
    /// Number of recipients that blocked the bot or denied private-message delivery.
    /// </summary>
    public int Blocked { get; set; }

    /// <summary>
    /// Number of recipient deliveries that failed for non-block reasons after retry handling.
    /// </summary>
    public int Failed { get; set; }

    /// <summary>
    /// Total retry attempts consumed across all queued items.
    /// </summary>
    public int RetryAttempts { get; set; }

    /// <summary>
    /// Number of text messages resent without Markdown after Telegram rejected Markdown entities.
    /// </summary>
    public int MarkdownFallbackSent { get; set; }

    /// <summary>
    /// Whether the broadcast forwards an existing Telegram post instead of sending plain text.
    /// </summary>
    public bool IsForward { get; set; }

    /// <summary>Internal key of the owned bot managing this job, never the optional tenant sender.</summary>
    public required string StatusBotId { get; init; }

    /// <summary>Internal key of the exact delivery bot selected before collecting recipients.</summary>
    public required string SenderBotId { get; init; }

    /// <summary>
    /// Telegram error code from the most recent failed delivery, or zero for non-Telegram failures.
    /// </summary>
    public int LastErrorCode { get; set; }

    /// <summary>
    /// Most recent delivery error text, safe only for admin/owner status messages after HTML encoding.
    /// </summary>
    public string? LastError { get; set; }

    /// <summary>
    /// UTC timestamp when the job was queued.
    /// </summary>
    public DateTime CreatedAtUtc { get; set; }

    /// <summary>
    /// UTC timestamp of the latest counter update.
    /// </summary>
    public DateTime UpdatedAtUtc { get; set; }

    /// <summary>
    /// UTC timestamp when all queued items reached a terminal state, or <c>null</c> while still running.
    /// </summary>
    public DateTime? CompletedAtUtc { get; set; }
}
