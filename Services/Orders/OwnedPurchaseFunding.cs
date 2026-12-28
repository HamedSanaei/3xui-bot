using Adminbot.Application.Orders;
using Adminbot.Domain;
using Adminbot.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace Adminbot.Services.Orders;

/// <summary>Connects admitted owned purchases to the existing global wallet receipt, site intent and ledger stores.</summary>
/// <param name="users">Shared users database holding the sale, site receipts and projection, never local balances.</param>
/// <param name="credentials">Global bot wallet and signed receipt writer for the authenticated Telegram payer.</param>
/// <param name="site">Scoped website adapter; never used for an order pinned to the local wallet.</param>
/// <remarks>This adapter cannot create a panel client or contact Telegram. It never redirects a website failure to another wallet.</remarks>
public sealed class OwnedPurchaseFunding(UserDbContextFactory users, CredentialsStore credentials,
    GozargahSiteSyncService site) : IPurchaseFunding
{
    /// <summary>Obtains proof under the unchanged debit key, never repricing or switching wallets on recovery.</summary>
    /// <param name="order">Detached sealed order of the authenticated owned bot and payer.</param>
    /// <param name="amountToman">Nonnegative whole-toman sum for proven items only.</param>
    /// <param name="token">Cancellation of the lookups or posting, not proof of external failure.</param>
    /// <returns>Original before/after balances, or null solely if website eligibility fails before a debit.</returns>
    /// <remarks>Bot sales retain the accepted post-creation signed debit policy, including possible negative balances.
    /// The local receipt and balance are atomic in credentials.db. Website intents in users.db prohibit POST replay.</remarks>
    /// <exception cref="SiteWalletDebitUncertainException">The external debit cannot be proven; do not compensate.</exception>
    /// <exception cref="InvalidOperationException">A funded sale lost its proof or a receipt conflicts.</exception>
    /// <example><code>var receipt = await funding.DebitOnceAsync(order, order.ProvenSubtotal(), token);</code></example>
    public async Task<PurchaseDebit> DebitOnceAsync(OwnedPurchaseOrder order, long amountToman, CancellationToken token)
    {
        if (amountToman != order.ProvenSubtotal() || order.StoppedAtUtc != null)
            throw new InvalidOperationException("Purchase amount or status conflict.");

        if (order.SiteWallet)
        {
            if (order.FundedAtUtc.HasValue || order.SettledAtUtc.HasValue)
            {
                await using var db = users.CreateDbContext();
                var proof = await db.Set<SiteWalletDebitOperation>().AsNoTracking().SingleAsync(x =>
                    x.Id == order.DebitKey && x.OwnerTelegramUserId == order.BuyerId &&
                    x.AmountToman == amountToman && x.Status == "applied", token);
                return new(proof.Id, proof.OwnerTelegramUserId, proof.BeforeBalance, proof.AfterBalance);
            }
            var result = await site.DeductSiteWalletAfterPanelSuccessAsync(order.BuyerId, amountToman,
                "xui-v3-bulk", order.Id, "Owned purchase via site wallet", token);
            return result.Success ? new(order.DebitKey, order.BuyerId, result.BeforeWallet, result.AfterWallet) : null;
        }

        if (amountToman == 0)
        {
            var balance = await credentials.GetAccountBalance(order.BuyerId);
            return new(order.DebitKey, order.BuyerId, balance, balance);
        }
        var receipt = await credentials.GetWalletOperationAsync(order.DebitKey, token);
        if (receipt == null)
        {
            if (order.FundedAtUtc.HasValue || order.SettledAtUtc.HasValue)
                throw new InvalidOperationException("Funded purchase has no wallet receipt.");
            receipt = await credentials.MutateWalletAsync(order.BuyerId, -amountToman, order.DebitKey, token, order.BotId);
        }
        if (receipt.BotId != order.BotId || receipt.AmountToman != -amountToman)
            throw new InvalidOperationException("Wallet receipt conflicts with the accepted purchase.");
        return new(receipt.OperationKey, receipt.TelegramUserId, receipt.BeforeBalance, receipt.AfterBalance);
    }
}
