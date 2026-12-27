using Adminbot.Domain;
using Microsoft.EntityFrameworkCore;
using Xunit;

/// <summary>SQLite boundaries between current storefront permissions and immutable customer debit receipts.</summary>
public sealed partial class ConcurrencyTests
{
    /// <summary>Re-granting a storefront to a replacement owner cannot authorize the previous owner's pending order.</summary>
    /// <returns>Completes after verifying that neither a customer debit nor ledger evidence was created.</returns>
    [Fact]
    public async Task Storefront_reapproval_does_not_authorize_the_old_owners_unpaid_order()
    {
        using var databases = new Databases();
        var (wallet, funding, order) = await SeedCustomerWalletOrderAsync(databases);
        await using var db = databases.Users.CreateDbContext();
        var store = await db.BotInstances.SingleAsync();
        // The replacement has valid independent consent, but the order still belongs to the original owner.
        store.OwnerTelegramUserId = store.TenantCustomerWalletApprovedOwnerId = 457;
        await db.SaveChangesAsync();
        Assert.True(TenantCustomerWalletPolicy.IsApproved(store));

        await Assert.ThrowsAsync<InvalidOperationException>(() => funding.DebitAsync(order));
        Assert.Equal(500_000, await wallet.GetAccountBalance(123));
        Assert.Null(await wallet.GetWalletOperationAsync(TenantCustomerWalletFunding.DebitKey(order.Id)));
        Assert.Empty(await db.WalletLedgerEntries.ToListAsync());

        // Neither reusing a key nor submitting the old row id can replace its recorded merchant.
        order.OwnerTelegramUserId = 457;
        await Assert.ThrowsAsync<InvalidOperationException>(() => funding.AdmitAsync(order, "fixture-admission"));
        Assert.Equal(456, (await db.TenantBotOrders.AsNoTracking().SingleAsync()).OwnerTelegramUserId);
    }

    /// <summary>After a crash and revocation the same receipt still repairs the order; fresh admissions are denied.</summary>
    /// <returns>Completes after two recovery calls and a check of the original whole-toman balance and ledger.</returns>
    [Fact]
    public async Task Storefront_revocation_blocks_new_orders_but_debit_recovery_uses_the_original_receipt()
    {
        using var databases = new Databases();
        var (wallet, funding, order) = await SeedCustomerWalletOrderAsync(databases);
        var key = TenantCustomerWalletFunding.DebitKey(order.Id);
        // credentials.db committed; users.db has not yet recorded the debit.
        Assert.NotNull(await wallet.TryDebitWalletIfSufficientAsync(123, 100_000, key, order.TenantBotId));
        await using var db = databases.Users.CreateDbContext();
        TenantCustomerWalletPolicy.Revoke(await db.BotInstances.SingleAsync());
        await db.SaveChangesAsync();

        Assert.True(await funding.DebitAsync(order));
        Assert.True(await funding.DebitAsync(order));
        Assert.Equal(400_000, await wallet.GetAccountBalance(123));
        Assert.Equal(1, await db.WalletLedgerEntries.CountAsync(x => x.IdempotencyKey == key));
        Assert.Equal("paid", (await db.TenantBotOrders.AsNoTracking().SingleAsync()).CustomerWalletState);
        var next = new TenantBotOrder { TenantBotId = order.TenantBotId, OwnerTelegramUserId = 456,
            CustomerTelegramUserId = 123, CustomerChatId = 123, SalePriceToman = 100_000, ServiceKey = "normal" };
        await Assert.ThrowsAsync<InvalidOperationException>(() => funding.AdmitAsync(next, "fixture-next"));
        Assert.Equal(1, await db.TenantBotOrders.CountAsync());
    }
}
