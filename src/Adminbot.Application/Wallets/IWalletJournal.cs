using Adminbot.Domain;
using Adminbot.Domain.Wallets;

namespace Adminbot.Application.Wallets;

/// <summary>One atomic local financial capability, not independent balance and receipt repositories.</summary>
/// <remarks>The caller authorizes a business operation. The implementation serializes writers, checks the key
/// and commits the resulting balance and receipt in one database. It cannot send messages or issue orders.</remarks>
public interface IWalletJournal
{
    /// <summary>Applies an authorized posting or recovers its original financial result.</summary>
    /// <param name="posting">Required immutable global wallet command, including its signed amount in whole toman.</param>
    /// <param name="token">Cancellation of a single persistence attempt. Any later attempt must reuse the key.</param>
    /// <returns>Detached receipt, or null if no user or insufficient funds for a conditional debit. Never post again under a new key.</returns>
    /// <remarks>Caller retries only local contention. Ledger and notification repair use the original receipt in separate transactions.</remarks>
    /// <exception cref="ArgumentException">The operation key or supplied financial evidence is invalid.</exception>
    /// <exception cref="InvalidOperationException">An existing receipt disagrees with this operation.</exception>
    /// <exception cref="OverflowException">The resulting balance would not fit in a signed 64-bit integer.</exception>
    /// <example><code>var receipt = await journal.PostAsync(posting, token);</code></example>
    Task<WalletOperation?> PostAsync(WalletPosting posting, CancellationToken token);
}
