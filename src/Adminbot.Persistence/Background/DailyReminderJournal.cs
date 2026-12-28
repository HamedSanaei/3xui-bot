using Microsoft.EntityFrameworkCore;

namespace Adminbot.Persistence.Background;

/// <summary>Daily time-reminder send barrier; comments, emails and message text never enter this journal.</summary>
public sealed class DailyReminderJournal
{
    private readonly Func<DbContext> _open;

    /// <summary>Creates a journal backed by a fresh workflow context for each small send group.</summary>
    /// <param name="open">Required SQLite or PostgreSQL factory; the journal owns and disposes every returned context.</param>
    /// <remarks>No network or wallet dependency. All owned and tenant workers share the same deduplication store.</remarks>
    /// <example><code>var journal = new DailyReminderJournal(users.CreateDbContext);</code></example>
    public DailyReminderJournal(Func<DbContext> open) => _open = open;

    /// <summary>Atomically admits only new accounts within an already enriched, owner-scoped daily message.</summary>
    /// <param name="day">Calendar date in Tehran, never the host's local date.</param>
    /// <param name="botId">Required canonical internal route from the exact active bot, not a token or Telegram id.</param>
    /// <param name="userId">Positive Telegram owner id scoped by the bot id.</param>
    /// <param name="clientIds">Distinct positive XUI client ids in the bounded message; invalid ids are excluded.</param>
    /// <param name="token">Cancellation for local reads and writes only.</param>
    /// <returns>Ids owned by this send only; empty if every account is consumed or the route is invalid.</returns>
    /// <remarks>Begin only after verifying the panel response and destination. Use SQLite writer admission or one
    /// atomic PostgreSQL insert. No external call may occur until after commit. An ambiguous send keeps the daily barrier.</remarks>
    /// <example><code>var fresh = await journal.ClaimAsync(iranDate, bot.Id, owner, clientIds, token);</code></example>
    public async Task<HashSet<int>> ClaimAsync(DateOnly day, string botId, long userId,
        IEnumerable<int> clientIds, CancellationToken token)
    {
        var ids = clientIds.Where(id => id > 0).ToHashSet();
        if (ids.Count == 0 || string.IsNullOrWhiteSpace(botId) || userId <= 0) return [];
        await using var db = _open();
        if (db.Database.IsNpgsql())
        {
            // Claim in stable key order even when overlapping groups arrive in opposite order.
            // RETURNING excludes receipts committed by a competing sender during the wait.
            var clients = ids.ToArray();
            return (await db.Database.SqlQuery<int>($"""
                INSERT INTO app.daily_reminder_receipts (iran_day, bot_id, user_id, client_id)
                SELECT {day.DayNumber}, {botId}, {userId}, id FROM unnest({clients}::integer[]) AS id ORDER BY id
                ON CONFLICT (iran_day, bot_id, user_id, client_id) DO NOTHING
                RETURNING client_id AS "Value"
                """).ToListAsync(token)).ToHashSet();
        }
        var receipts = db.Set<DailyReminderReceipt>();
        var existing = receipts.AsNoTracking().Where(r => r.IranDay == day.DayNumber && r.BotId == botId &&
            r.UserId == userId && ids.Contains(r.ClientId)).Select(r => r.ClientId);
        // No writer admission is needed on a duplicate scan.
        if (await existing.CountAsync(token) == ids.Count) return [];
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        ids.ExceptWith(await existing.ToListAsync(token));
        foreach (var id in ids)
            receipts.Add(new DailyReminderReceipt { IranDay = day.DayNumber, BotId = botId, UserId = userId, ClientId = id });
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return ids;
    }
}
