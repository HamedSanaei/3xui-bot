using Adminbot.Application.Wallets;
using Adminbot.Domain;
using Adminbot.Domain.Wallets;
using Microsoft.EntityFrameworkCore;

namespace Adminbot.Persistence.Wallets;

/// <summary>Serializes the receipt lookup, funds check and account update in a single credentials database transaction.</summary>
/// <param name="contexts">Required factory for the shared global wallet, never a store-specific database.</param>
/// <param name="clock">UTC clock used only when preparing the first durable receipt.</param>
/// <remarks>All bot origins share the wallet owner ID. The key is unique across processes and restarts.
/// Ledger rows, provider markers, XUI mutations and delivery are outside this transaction.</remarks>
public sealed class WalletJournal(IDbContextFactory<CredentialsDbContext> contexts, TimeProvider clock) : IWalletJournal
{
    /// <summary>Commits the original posting once, returning the recorded balance pair on every matching replay.</summary>
    /// <param name="posting">Required signed whole-toman mutation and original business context, never a Telegram update key.</param>
    /// <param name="token">Caller cancellation of the local database work only.</param>
    /// <returns>A detached receipt or null on absent owner or declined conditional debit. Null has no financial effect.</returns>
    /// <remarks>The writer transaction precedes both reads. No external I/O occurs under the lock. Recovery of
    /// a missing projection reads this receipt; it does not authorize a second balance adjustment.
    /// The selected provider controls writer admission even for stores constructed by recovery workers.</remarks>
    /// <exception cref="ArgumentException">The posting lacks valid financial identity or approval.</exception>
    /// <exception cref="InvalidOperationException">The original receipt conflicts with the requested operation.</exception>
    /// <exception cref="OverflowException">The balance would overflow; the transaction is disposed without committing.</exception>
    /// <example><code>var receipt = await journal.PostAsync(posting, token);</code></example>
    public async Task<WalletOperation?> PostAsync(WalletPosting posting, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(posting);
        posting.Validate();
        await using var db = await contexts.CreateDbContextAsync(token);
        if (db.Database.IsNpgsql())
            return await PostgreSql.PostgreSqlWalletJournal.PostValidatedAsync(db, posting, clock, token);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var existing = await db.WalletOperations.AsNoTracking()
            .SingleOrDefaultAsync(x => x.OperationKey == posting.OperationKey, token);
        if (existing != null)
            return posting.Decide(existing, null, existing.CreatedAtUtc);

        var profile = await db.Users.SingleOrDefaultAsync(x => x.TelegramUserId == posting.TelegramUserId, token);
        if (profile == null) return null;
        var receipt = posting.Decide(null, profile.AccountBalance, clock.GetUtcNow().UtcDateTime);
        if (receipt == null) return null;

        // Both writes roll back together, including on a duplicate-key or arithmetic failure.
        profile.AccountBalance = receipt.AfterBalance;
        db.WalletOperations.Add(receipt);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return receipt;
    }
}
