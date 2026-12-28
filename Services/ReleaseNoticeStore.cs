using Adminbot.Domain;
using Microsoft.EntityFrameworkCore;

/// <summary>Short users.db operations for at-most-once release notices. No Telegram call holds a database lock.</summary>
/// <param name="factory">Required application factory; contexts are never shared between bots or messages.</param>
public sealed class ReleaseNoticeStore(UserDbContextFactory factory)
{
    /// <summary>Claims the current version for an idle private conversation, or records a silent high-water mark.</summary>
    /// <param name="botId">Required internal owned/tenant bot id from the active update, never a username.</param>
    /// <param name="sender">Positive Telegram sender id, isolated by botId.</param>
    /// <param name="version">Required fixed-width product version key, not a build or tariff revision.</param>
    /// <param name="visible">False records an internal-only release without authorizing a send.</param>
    /// <param name="token">Host cancellation for local reads and the atomic claim.</param>
    /// <returns>True only for the single caller allowed to attempt Telegram delivery now.</returns>
    /// <remarks>Read first to avoid writer pressure on every visit. Both providers use a conditional insert;
    /// a crash leaves uncertain evidence rather than permitting a replay. Receipt uploads also exist outside Flow.</remarks>
    /// <example><code>if (await store.ClaimAsync(botId, sender, release.SortKey, true, token)) await SendAsync();</code></example>
    internal async Task<bool> ClaimAsync(string botId, long sender, string version, bool visible, CancellationToken token)
    {
        await using var db = factory.CreateDbContext();
        if (await db.ReleaseNoticeReceipts.AsNoTracking().AnyAsync(x =>
            x.BotId == botId && x.TelegramUserId == sender && x.VersionKey == version && x.Status != "rejected", token))
            return false;

        // The older host must not announce after rollback, even if its own version has no receipt.
        var initial = visible ? "uncertain" : "silent";
        var affected = db.Database.IsNpgsql() ? await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO app.release_notice_receipts (bot_id, telegram_user_id, version_key, status)
            SELECT {botId}, {sender}, {version}, {initial}
            WHERE NOT EXISTS (SELECT 1 FROM app.release_notice_receipts
                WHERE bot_id = {botId} AND telegram_user_id = {sender} AND version_key > {version})
              AND NOT EXISTS (SELECT 1 FROM app.bot_user_states
                WHERE bot_id = {botId} AND telegram_user_id = {sender}
                AND (coalesce(flow, '') <> '' OR coalesce(last_step, '') <> '' OR pending_receipt_order_db_id IS NOT NULL))
            ON CONFLICT(bot_id, telegram_user_id, version_key) DO UPDATE SET status = excluded.status
            WHERE release_notice_receipts.status = 'rejected'
            """, token) : await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ReleaseNoticeReceipts (BotId, TelegramUserId, VersionKey, Status)
            SELECT {botId}, {sender}, {version}, {initial}
            WHERE NOT EXISTS (SELECT 1 FROM ReleaseNoticeReceipts
                WHERE BotId = {botId} AND TelegramUserId = {sender} AND VersionKey > {version})
              AND NOT EXISTS (SELECT 1 FROM BotUserStates
                WHERE BotId = {botId} AND TelegramUserId = {sender}
                AND (coalesce(Flow, '') <> '' OR coalesce(LastStep, '') <> '' OR PendingReceiptOrderDbId IS NOT NULL))
            ON CONFLICT(BotId, TelegramUserId, VersionKey) DO UPDATE SET Status = excluded.Status
            WHERE ReleaseNoticeReceipts.Status = 'rejected'
            """, token);
        return visible && affected == 1;
    }

    /// <summary>Records a known delivery outcome without reopening an uncertain attempt.</summary>
    /// <param name="botId">Internal bot key used by the original claim.</param>
    /// <param name="sender">Positive Telegram sender id for that bot.</param>
    /// <param name="version">Exact sortable product version claimed before sending.</param>
    /// <param name="delivered">True for Telegram success, false only for a definite refusal safe to retry later.</param>
    /// <param name="token">Host cancellation; failure leaves the claim uncertain.</param>
    /// <returns>A local write task; no further send is scheduled.</returns>
    /// <remarks>A timeout, cancellation or missing acknowledgement must never be passed as rejection.</remarks>
    internal async Task CompleteAsync(string botId, long sender, string version, bool delivered, CancellationToken token)
    {
        await using var db = factory.CreateDbContext();
        await db.ReleaseNoticeReceipts.Where(x => x.BotId == botId && x.TelegramUserId == sender &&
                x.VersionKey == version && x.Status == "uncertain")
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.Status, delivered ? "delivered" : "rejected"), token);
    }
}
