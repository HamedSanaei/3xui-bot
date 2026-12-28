using System.Data;
using Adminbot.Application.Wallets;
using Adminbot.Domain;
using Adminbot.Domain.Wallets;
using Microsoft.EntityFrameworkCore;

namespace Adminbot.Persistence.PostgreSql;

/// <summary>Posts an authorized global balance change and its durable receipt in one PostgreSQL transaction.</summary>
/// <param name="contexts">Required short-lived Npgsql context factory; never a shared tracked context.</param>
/// <param name="clock">Required UTC clock for the first commit only.</param>
/// <remarks>Not registered in the SQLite host. Origin bot is evidence, not a separate wallet. The journal
/// never settles a provider, creates an account or projects a ledger or notification. No automatic retries.</remarks>
public sealed class PostgreSqlWalletJournal(IDbContextFactory<AdminbotDbContext> contexts, TimeProvider clock) : IWalletJournal
{
    /// <summary>Returns the original receipt on replay or posts one signed whole-toman delta.</summary>
    /// <param name="posting">Authorized, globally keyed wallet event with the original bot scope and funding terms.</param>
    /// <param name="token">Cancels one local attempt; an uncertain commit requires looking up the same key.</param>
    /// <returns>Detached evidence or null for absent owner or insufficient conditional debit. Never log balances.</returns>
    /// <remarks>Lock the event before the account. Different event keys for one wallet serialize on its row.
    /// Negative balances are permitted only by the existing unconditional posting policy.</remarks>
    /// <exception cref="ArgumentException">The posting has invalid approval, key or amount.</exception>
    /// <exception cref="InvalidOperationException">Existing evidence contradicts the event.</exception>
    /// <exception cref="OverflowException">The new signed balance cannot be represented.</exception>
    /// <example><code>var receipt = await journal.PostAsync(posting, cancellationToken);</code></example>
    public async Task<WalletOperation?> PostAsync(WalletPosting posting, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(posting);
        posting.Validate();
        await using var db = await contexts.CreateDbContextAsync(token);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        // Hash collisions only serialize unrelated events. The full business key is still checked below.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({posting.OperationKey}, 101))", token);
        var existing = await db.Set<WalletOperation>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.OperationKey == posting.OperationKey, token);
        if (existing != null)
            return posting.Decide(existing, null, existing.CreatedAtUtc);

        var profile = await db.Set<CredUser>()
            .FromSql($"SELECT * FROM app.users WHERE telegram_user_id = {posting.TelegramUserId} FOR UPDATE")
            .AsTracking().SingleOrDefaultAsync(token);
        if (profile == null) return null;
        var receipt = posting.Decide(null, profile.AccountBalance, clock.GetUtcNow().UtcDateTime);
        if (receipt == null) return null;

        // Neither evidence nor balance is visible on its own, even when the original caller lost its reply.
        profile.AccountBalance = receipt.AfterBalance;
        db.Add(receipt);
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        db.Entry(receipt).State = EntityState.Detached;
        return receipt;
    }
}
