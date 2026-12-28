using Adminbot.Domain;
using Adminbot.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

/// <summary>Exercises exclusive serving and compatibility across binary handover using disposable database pairs.</summary>
public sealed partial class ConcurrencyTests
{
    /// <summary>Only one serving generation may touch either shared file; a partial lock failure releases the other.</summary>
    /// <remarks>Operator checks and migrations on copies do not count as a second active server.</remarks>
    [Fact]
    public void Host_lease_excludes_both_shared_files_releases_partial_claims_and_allows_a_restart()
    {
        using var databases = new Databases(initialize: false);
        var users = Path.Combine(databases.DirectoryPath, "users.db");
        var credentials = Path.Combine(databases.DirectoryPath, "credentials.db");
        var alternate = Path.Combine(databases.DirectoryPath, "alternate.db");
        var unused = Path.Combine(databases.DirectoryPath, "unused.db");
        Assert.Throws<ArgumentException>(() => HostWriterLease.Acquire("relative.db", credentials));
        using (HostWriterLease.Acquire(users, credentials))
        {
            Assert.Throws<IOException>(() => HostWriterLease.Acquire(users, credentials));
            Assert.Throws<IOException>(() => HostWriterLease.Acquire(users, alternate));
            Assert.Throws<IOException>(() => HostWriterLease.Acquire(alternate, credentials));
            using var independent = HostWriterLease.Acquire(alternate, unused);
        }
        using var replacement = HostWriterLease.Acquire(users, credentials);
        Assert.True(File.Exists(users + ".host.lock"));
    }

    /// <summary>Upgrade real SQLite files with both stores live in the old contract, then reopen and drain only safe queued work.</summary>
    /// <returns>Completion after identity, ownership, reserved totals, manual review and exactly one debit survive restart.</returns>
    /// <remarks>Starts at the deployed baseline. The copy-only CLI must not upgrade its sources; the exclusive serving path does so once.</remarks>
    [Fact]
    public async Task Host_upgrade_preserves_legacy_intents_and_only_resumes_proven_work()
    {
        using var stores = new Databases(initialize: false);
        var users = Path.Combine(stores.DirectoryPath, "users.db");
        var credentials = Path.Combine(stores.DirectoryPath, "credentials.db");
        const string baseline = "20261127045831_AddWalletChargeCampaign";
        const string target = "11111111-2222-3333-4444-555555555555";
        await using (var auth = stores.Credentials.CreateDbContext())
            await auth.Database.MigrateAsync();
        await using (var old = stores.Users.CreateDbContext())
        {
            await old.GetService<IMigrator>().MigrateAsync(baseline);
            // Existing reservations and a partially processed renewal remain tied to the same store and account.
            old.BotUserStates.AddRange(
                new BotUserState { BotId = "a", TelegramUserId = 123, Flow = "xui-v3-renew", LastStep = "renew-account" },
                new BotUserState { BotId = "b", TelegramUserId = 123, SelectedCountry = "normal" });
            old.TenantBotOrders.Add(new TenantBotOrder
            {
                OrderId = "open-legacy", TenantBotId = "b", CustomerTelegramUserId = 123, OwnerTelegramUserId = 321,
                PaymentStatus = "pending", ServiceKey = "normal", SalePriceToman = 90000, BaseCostToman = 75000,
                ProfitToman = 15000, AccountCount = 1
            });
            old.XuiV3RenewalOperations.Add(new XuiV3RenewalOperation
            {
                OperationId = "pending-legacy", OperationKey = "renewal:pending-legacy", TelegramUserId = 123, BotId = "a",
                TargetEmail = "synthetic", TargetUuid = target, AccountLockKey = "uuid:" + target, PriceToman = 100,
                RecoveryEligible = false, Status = XuiV3RenewalOperationStatuses.ManualReview
            });
            await old.SaveChangesAsync();
        }
        var original = new CredentialsStore(stores.Credentials);
        await original.AddEmptyUser(123);
        await original.MutateWalletAsync(123, 180000, "funding:previous");
        await original.MutateWalletAsync(123, -90000, "purchase:previous:debit");
        await stores.Inbox.TryAcceptAsync("a", Update(11, 123), 20, default);
        await stores.Inbox.TryAcceptAsync("a", Update(12, 123), 20, default);
        var first = (await stores.Inbox.ReadReadyAsync(10, default)).First();
        Assert.NotNull(await stores.Inbox.ClaimAsync(first.Sequence, default));

        Assert.Equal(0, await HostCommands.TryRunAsync([
            "--migration-check", "--users-source", users, "--credentials-source", credentials]));
        await using (var untouched = stores.Users.CreateDbContext())
            Assert.Equal(baseline, (await untouched.Database.GetAppliedMigrationsAsync()).Last());

        using (HostWriterLease.Acquire(users, credentials))
        {
            await using var next = stores.Users.CreateDbContext();
            await next.Database.MigrateAsync();
            Assert.Equal("renew-account", (await next.BotUserStates.SingleAsync(x => x.BotId == "a")).LastStep);
            Assert.Equal("normal", (await next.BotUserStates.SingleAsync(x => x.BotId == "b")).SelectedCountry);
            var order = await next.TenantBotOrders.SingleAsync();
            Assert.Equal(("open-legacy", "b", 90000L, "pending", false),
                (order.OrderId, order.TenantBotId, order.SalePriceToman, order.PaymentStatus, order.IsFulfilled));
            var renewal = await next.XuiV3RenewalOperations.SingleAsync();
            Assert.False(renewal.RecoveryEligible);
            Assert.Equal(XuiV3RenewalOperationStatuses.ManualReview, renewal.Status);
            Assert.Equal("uuid:" + target, renewal.AccountLockKey);
            Assert.Empty(await next.PaymentSettlementNotifications.ToListAsync());

            // Never replay an interrupted callback; its queued successor remains eligible exactly once.
            var processed = new System.Collections.Concurrent.ConcurrentBag<int>();
            using var scheduler = Create(stores, new Executor((item, _) =>
            {
                processed.Add(item.Update.Id);
                return Task.CompletedTask;
            }));
            await scheduler.StartAsync(default);
            await scheduler.StopAsync(default);
            Assert.Equal([12], processed.ToArray());
            Assert.Equal("completed_with_review", (await next.TelegramUpdateInbox.SingleAsync(x => x.UpdateId == 11)).Status);
        }
        using var restarted = HostWriterLease.Acquire(users, credentials);
        var wallet = new CredentialsStore(stores.Credentials);
        await wallet.MutateWalletAsync(123, -90000, "purchase:previous:debit");
        Assert.Equal(90000, await wallet.GetAccountBalance(123));
        await using var receipts = stores.Credentials.CreateDbContext();
        Assert.Equal(2, await receipts.WalletOperations.CountAsync());
        Assert.Equal(0, await stores.Inbox.CountPendingAsync(default));
    }
}
