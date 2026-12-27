namespace Adminbot.Domain;

/// <summary>Persistent claim for one internal bot, Telegram sender and product version in users.db.</summary>
/// <remarks>Keep across resets, rebuilds and rollback. No conversation FK: a user can see home without a state row.</remarks>
public sealed class ReleaseNoticeReceipt
{
    /// <summary>Stable internal owned or tenant bot key from the authenticated update context, not a token.</summary>
    public string BotId { get; set; }
    /// <summary>Positive Telegram sender id, scoped by BotId; not an order or tenant-owner id.</summary>
    public long TelegramUserId { get; set; }
    /// <summary>Fixed-width sortable release key; neither SHA nor CI attempt participates in deduplication.</summary>
    public string VersionKey { get; set; }
    /// <summary>Uncertain before send; delivered on success, rejected on definite refusal, silent for no relevant news.</summary>
    public string Status { get; set; }
}
