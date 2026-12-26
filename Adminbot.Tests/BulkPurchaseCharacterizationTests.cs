using Adminbot.Domain;
using Microsoft.EntityFrameworkCore;
using Xunit;

public sealed partial class ConcurrencyTests
{
    /// <summary>Locks down per-item proof and the successful subtotal when a three-account purchase stops at item two.</summary>
    /// <param name="failure">Synthetic second-add response from the loopback panel: explicit rejection or unproven duplicate.</param>
    /// <param name="expected">Durable outcome of the second item after the failed request and after reopening the store.</param>
    /// <returns>A task completing after the original request and a duplicate invocation against the same temporary SQLite files.</returns>
    /// <remarks>
    /// The owned purchase service reports prices in toman, not a wallet settlement. A restart must neither issue a
    /// second POST for a known item nor start the third item. A read of the first account cannot prove the second.
    /// </remarks>
    [Theory]
    [InlineData("at least one inbound is required", XuiV3CreationOutcome.DefinitiveRejected)]
    [InlineData("client already exists", XuiV3CreationOutcome.Ambiguous)]
    public async Task Bulk_purchase_stops_at_first_failure_and_preserves_proven_subtotal_on_restart(
        string failure, XuiV3CreationOutcome expected)
    {
        using var databases = new Databases();
        var catalog = WriteTenantCatalog(databases, _ => { });
        await using var panel = await ProvisionalPanel.StartAsync();
        panel.SecondAddFailure = failure;
        var buyer = new CredUser { TelegramUserId = 5150 };
        var server = new ServerInfo { Url = panel.Url, ApiToken = "test-only" };
        var selection = new XuiV3PurchaseSelection { ServiceKey = "normal", TrafficGb = 10, DurationKey = "m1" };
        var options = new XuiV3BulkCreateOptions
        {
            BulkOrderId = "partial-test", AccountCount = 3, NextAccountCounter = 1,
            SaveUserStatus = false, DelayBetweenCreatesMs = 0
        };

        for (var attempt = 0; attempt < 2; attempt++)
        {
            // Reopen the production service and its reservation store, retaining only the original business key and DB.
            var service = BuildPurchaseService(databases, catalog, panel.Url);
            var price = service.ResolveOwnedPurchase(selection, false).PriceToman;
            Assert.True(price > 0);
            var result = await service.CreateBulkAccountsAsync(buyer, server, selection, panel.Url, options);

            Assert.False(result.Success);
            Assert.Equal(3, result.RequestedCount);
            Assert.Equal(3 * price, result.TotalRequestedPriceToman);
            Assert.Equal(1, result.SuccessfulCount);
            Assert.True(Assert.Single(result.CreatedAccounts).Success);
            Assert.Equal(price, result.TotalSuccessfulPriceToman);
            Assert.Equal(2, Assert.Single(result.Failures).Index);
            Assert.Equal(2, panel.PostCount);

            await using var db = databases.Users.CreateDbContext();
            var operations = await db.XuiV3CreationOperations.OrderBy(x => x.OperationKey)
                .Select(x => new { x.OperationKey, x.Outcome }).ToListAsync();
            Assert.Equal(2, operations.Count);
            Assert.Equal(("create:partial-test:1", XuiV3CreationOutcome.Applied), (operations[0].OperationKey, operations[0].Outcome));
            Assert.Equal(("create:partial-test:2", expected), (operations[1].OperationKey, operations[1].Outcome));
            Assert.False(await db.WalletLedgerEntries.AnyAsync());
            await using var credentials = databases.Credentials.CreateDbContext();
            Assert.False(await credentials.WalletOperations.AnyAsync());
        }
    }
}
