using Adminbot.Services.Renewals;
using Adminbot.Domain;
using Adminbot.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json;
using Xunit;
using Operation = XuiV3RenewalOperationStore.RenewalOperationDraft;
using Lifecycle = Adminbot.Domain.XuiV3RenewalOperationStatuses;
using Settlement = Adminbot.Domain.XuiV3RenewalSettlementStatuses;

public sealed partial class ConcurrencyTests
{
    /// <summary>Stable synthetic panel identity, never a live account or token.</summary>
    private const string DelayUuid = "00000000-0000-4000-8000-000000000130";

    /// <summary>Third-party payers receive a receipt but do not inherit another owner's subscription.</summary>
    /// <param name="ownerId">Positive Telegram id on the panel, or zero for unavailable primary ownership.</param>
    /// <param name="metadataOwner">Original owner id independently recorded in the panel comment.</param>
    /// <param name="origin">Original internal store, never chosen from the callback.</param>
    /// <param name="visible">Whether the private customer receipt may include the subscription link.</param>
    /// <remarks>Tests persisted notification snapshots, not just the button or live confirmation screen.</remarks>
    [Theory]
    [InlineData(42, 42, "tenant-a", true)]
    [InlineData(42, 42, "tenant-b", false)]
    [InlineData(77, 77, "tenant-a", false)]
    [InlineData(42, 77, "tenant-a", false)]
    [InlineData(0, 0, "tenant-a", false)]
    public void Renewal_delivery_requires_owner_and_bot(long ownerId, long metadataOwner, string origin, bool visible)
    {
        var order = new TenantBotOrder
        {
            OrderKind = TenantBotOrderKinds.Renew, TenantBotId = "tenant-a", OrderId = "order",
            TargetAccountEmail = "slot<&", CustomerChatId = 42, CustomerTelegramUserId = 42, SalePriceToman = 10_000
        };
        var client = new XuiV3Client
        {
            Email = order.TargetAccountEmail, TgId = ownerId, SubId = "private-subscription",
            Comment = JsonConvert.SerializeObject(new XuiV3ClientMetadata
            {
                TelegramUserId = metadataOwner, CreatedByBotId = origin, UserComment = "private-comment"
            })
        };
        var panel = new ServerInfo { SubLinkUrl = "https://panel.invalid/sub" };
        Assert.Equal(visible, RenewalDelivery.Stage(order, client,
            new XuiV3RenewalCalculation { RenewedTrafficGb = 10, FinalDurationDays = 31 }, panel));
        var stored = RenewalDelivery.Read(order);
        Assert.NotNull(stored);
        Assert.DoesNotContain("private-comment", order.CreatedAccountJson);
        Assert.Equal(visible, order.CreatedAccountJson.Contains("private-subscription", StringComparison.Ordinal));
        var customer = RenewalDelivery.Receipt(order, stored, customer: true);
        Assert.Contains("slot&lt;&amp;", customer);
        Assert.Equal(visible, customer.Contains("private-subscription", StringComparison.Ordinal));
        Assert.DoesNotContain("private-subscription", RenewalDelivery.Receipt(order, stored, customer: false));
        order.CustomerChatId = -42;
        Assert.Null(RenewalDelivery.Read(order).SubLink);
        order.CustomerChatId = 0;
        order.TenantBotId = "another-store";
        Assert.Null(RenewalDelivery.Read(order).SubLink);
    }

    /// <summary>Old renewal rows with a URL but no authorization are safe to resend; purchase delivery is unchanged.</summary>
    /// <remarks>A hidden owned-bot card renderer must not even be called for an external renewal.</remarks>
    [Fact]
    public void Renewal_delivery_never_reuses_unbound_legacy_credentials()
    {
        var order = new TenantBotOrder
        {
            OrderKind = TenantBotOrderKinds.Renew, TenantBotId = "tenant-a", CustomerTelegramUserId = 42,
            CreatedAccountEmail = "slot", TargetAccountEmail = "slot", CreatedSubLink = "private",
            CreatedAccountJson = """{"SubLink":"private","Comment":"private","Uuid":"private"}"""
        };
        var safe = RenewalDelivery.Read(order);
        Assert.Equal("slot", safe.Email);
        Assert.DoesNotContain("private", JsonConvert.SerializeObject(safe));
        Assert.DoesNotContain("private", RenewalDelivery.Receipt(order, safe, customer: true));
        order.OrderKind = TenantBotOrderKinds.Purchase;
        Assert.Equal("private", RenewalDelivery.Read(order).SubLink);
        order.CreatedAccountJson = "{";
        Assert.Equal("private", RenewalDelivery.Read(order).SubLink);
        Assert.Equal("اکانت: <code>&lt;slot&gt;</code>",
            RenewalDelivery.OwnedDetails(false, "<slot>", () => throw new InvalidOperationException()));
        Assert.Equal("card", RenewalDelivery.OwnedDetails(true, "slot", () => "card"));
    }

    /// <summary>Builds an applied-value test vector with distinct before and after terms and an external payer.</summary>
    /// <param name="key">Required test business key, preserved across all retries.</param>
    /// <returns>The durable draft, synthetic owner snapshot and exact update to send once to the loopback panel.</returns>
    /// <remarks>Buyer 131 pays for owner 137. No ownership transfer, user lookup or live catalog is involved.</remarks>
    /// <example><code>var (draft, original, update) = DelayedRenewal("delayed");</code></example>
    private static (Operation Draft, XuiV3Client Original, XuiV3ClientPayload Update) DelayedRenewal(string key)
    {
        var before = new XuiV3Client
        {
            Email = "slot@integration.invalid", Uuid = DelayUuid, SubId = "dummy", TgId = 137, Enable = true,
            TotalGB = 10L << 30, ExpiryTime = 2_000_000_000_000, Comment = """{"cycle":1}"""
        };
        var update = new XuiV3ClientPayload
        {
            Email = before.Email, Uuid = before.Uuid, SubId = before.SubId, TgId = before.TgId, Enable = true,
            TotalGB = 20L << 30, ExpiryTime = 2_002_592_000_000, Comment = """{"cycle":2}"""
        };
        return (new Operation
        {
            OperationKey = key, BotId = "main", TelegramUserId = 131, TargetEmail = before.Email, TargetUuid = before.Uuid,
            ServiceKey = "normal", PaymentMethod = "credit", PriceToman = 75_000, AddedTrafficGb = 10,
            AddedTrafficBytes = 10L << 30, AddedDurationDays = 30,
            ExpectedTotalBytesBefore = before.TotalGB, ExpectedExpiryTimeBefore = before.ExpiryTime,
            TargetTotalBytes = update.TotalGB, TargetExpiryTime = update.ExpiryTime,
            PreMutationSnapshotJson = XuiV3RenewalOperationStore.BuildPreMutationSnapshotJson(before),
            MutationPayloadJson = JsonConvert.SerializeObject(update)
        }, before, update);
    }

    /// <summary>Runs one real recovery iteration with fresh dependency scopes, isolated SQLite and no live Telegram connection.</summary>
    /// <param name="stores">Test-owned user and credential files retained across simulated restarts.</param>
    /// <param name="panel">Loopback XUI fixture shared by the restarted hosts.</param>
    /// <returns>The count claimed by this recovery worker; no held historical work may appear.</returns>
    /// <remarks>Recreating every dependency catches accidental reliance on a conversation or in-memory receipt.</remarks>
    /// <example><code>Assert.Equal(1, await RestartRenewalsAsync(stores, panel));</code></example>
    private static async Task<int> RestartRenewalsAsync(Databases stores, FakeUpstreamPanel panel)
    {
        var store = ManualReviewStore(stores);
        await using var host = RenewalProvider(stores, store, panel.Url);
        using var worker = new XuiV3RenewalRecoveryService(store,
            host.GetRequiredService<XuiV3RenewalAppliedSettlementRouter>(), host.GetRequiredService<IConfiguration>(),
            NullLogger<XuiV3RenewalRecoveryService>.Instance);
        return await worker.RunOnceAsync(default);
    }

    /// <summary>Proves delayed commit, restart, duplicate clicks and racing workers cannot post or debit twice.</summary>
    /// <returns>A regression test for the original timeout between sending one absolute update and observing it on the panel.</returns>
    /// <remarks>Only the schedule is advanced. No state, evidence, receipt or settlement claim is forged on restart.</remarks>
    [Fact]
    public async Task Renewal_restart_after_timeout_settles_one_original_debit_with_get_only()
    {
        using var stores = new Databases();
        await using var panel = await FakeUpstreamPanel.StartAsync();
        var wallet = new CredentialsStore(stores.Credentials);
        await wallet.AddEmptyUser(131);
        await wallet.AddFund(131, 100_000, "seed");
        var (draft, before, _) = DelayedRenewal("renew-delay");
        Assert.NotNull(before.Email);
        Assert.NotNull(before.Uuid);
        Assert.NotNull(before.SubId);
        Assert.NotNull(before.Comment);
        panel.SeedClient(before.Email, 10, 20);
        panel.SetClientIdentity(before.Email, before.Uuid, before.SubId);
        panel.SetClientProvenance(before.Email, before.TgId, before.Comment);
        panel.SetClientQuota(before.Email, before.TotalGB, before.ExpiryTime);
        var store = ManualReviewStore(stores);
        var (operation, created) = await store.CreateOrGetAsync(draft);
        Assert.True(created);
        Assert.True(await store.TryClaimFreshAsync(operation));
        var settings = ManualReviewConfiguration(panel);
        panel.DelayNextUpdate = true;
        Assert.Equal(RenewalWrite.Uncertain, await RenewalDispatch.SendOnceAsync(store, panel.ServerInfo, settings, operation, default));
        Assert.Equal(RenewalWrite.ClaimLost, await RenewalDispatch.SendOnceAsync(store, panel.ServerInfo, settings, operation, default));
        await using var users = stores.Users.CreateDbContext();
        await users.XuiV3RenewalOperations.ExecuteUpdateAsync(s => s.SetProperty(x => x.NextReconcileAtUtc, DateTime.UtcNow));
        Assert.Equal(1, await RestartRenewalsAsync(stores, panel));
        Assert.Equal(100_000, await wallet.GetAccountBalance(131));
        Assert.NotNull(await store.FindBlockingOperationAsync(before.Uuid, before.Email, null));
        Assert.False((await store.CreateOrGetAsync(draft)).Created);
        await Assert.ThrowsAsync<XuiV3RenewalOperationStore.AccountRenewalLockedException>(() =>
            store.CreateOrGetAsync(DelayedRenewal("other").Draft));

        panel.CommitDelayedUpdate();
        await users.XuiV3RenewalOperations.ExecuteUpdateAsync(s => s.SetProperty(x => x.NextReconcileAtUtc, DateTime.UtcNow));
        await Task.WhenAll(RestartRenewalsAsync(stores, panel), RestartRenewalsAsync(stores, panel));
        Assert.Equal(0, await RestartRenewalsAsync(stores, panel));
        var result = await users.XuiV3RenewalOperations.AsNoTracking().SingleAsync();
        Assert.Equal(Lifecycle.Applied, result.Status);
        Assert.Equal(Settlement.Settled, result.SettlementStatus);
        Assert.Null(await store.FindBlockingOperationAsync(before.Uuid, before.Email, null));
        Assert.Equal(25_000, await wallet.GetAccountBalance(131));
        Assert.Equal(1, panel.TotalPostCount);
        Assert.True(panel.ReadCount >= 2);
        await using var receipts = stores.Credentials.CreateDbContext();
        var debit = await receipts.WalletOperations.SingleAsync(x => x.AmountToman < 0);
        Assert.Equal(-75_000, debit.AmountToman);
        var audit = await users.WalletLedgerEntries.SingleAsync(x => x.IdempotencyKey == debit.OperationKey);
        Assert.Equal(131, audit.TelegramUserId);
        Assert.Equal(75_000, audit.AmountToman);
    }

    /// <summary>Exercises the historical recovery boundary on actual old migrations, including duplicate unresolved rows.</summary>
    /// <returns>A test proving that three independent worker cycles neither touch the panel nor post any historical debit.</returns>
    /// <remarks>The original schema allowed repeated targets. A nullable physical lock does not remove a logical review hold.</remarks>
    [Fact]
    public async Task Renewal_upgrade_quarantines_all_legacy_rows_without_automatic_settlement()
    {
        using var stores = new Databases(initialize: false);
        await using var panel = await FakeUpstreamPanel.StartAsync();
        await using var users = stores.Users.CreateDbContext();
        await using var receipts = stores.Credentials.CreateDbContext();
        await receipts.Database.MigrateAsync();
        var wallet = new CredentialsStore(stores.Credentials);
        await wallet.AddEmptyUser(131);
        await wallet.AddFund(131, 100_000, "seed");
        var migrator = users.GetService<IMigrator>();
        await migrator.MigrateAsync("20260818182034_AddXuiV3RenewalOperations");
        foreach (var status in new[] { Lifecycle.Ambiguous, Lifecycle.Pending, Lifecycle.Processing, Lifecycle.Applied })
        {
            var key = "historical-" + status;
            await users.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO XuiV3RenewalOperations(
                OperationKey, OperationId, BotId, TelegramUserId, TargetEmail, TargetUuid, PaymentMethod, AddedTrafficGb,
                AddedTrafficBytes, AddedDurationDays, PriceToman, ExpectedTotalBytesBefore, ExpectedExpiryTimeBefore,
                TargetTotalBytes, TargetExpiryTime, ShouldResetTraffic, IsUnlimited, Status, SettlementStatus, LeaseUntilUtc, CreatedAtUtc)
                VALUES ({key}, {key}, 'main', 131, 'slot@integration.invalid', {DelayUuid}, 'credit', 10,
                10737418240, 30, 75000, 10737418240, 2000000000000, 21474836480, 2002592000000, 0, 0,
                {status}, 'pending', '2026-01-02', '2026-01-01')
                """);
        }
        await migrator.MigrateAsync();
        for (var restart = 0; restart < 3; restart++)
            Assert.Equal(0, await RestartRenewalsAsync(stores, panel));
        var held = await users.XuiV3RenewalOperations.AsNoTracking().ToListAsync();
        Assert.Equal(4, held.Count);
        Assert.All(held, item =>
        {
            Assert.False(item.RecoveryEligible);
            Assert.Equal(Lifecycle.ManualReview, item.Status);
            Assert.Equal(Settlement.Pending, item.SettlementStatus);
            Assert.Null(item.SettledAtUtc);
        });
        Assert.Equal(100_000, await wallet.GetAccountBalance(131));
        Assert.Equal(0, panel.TotalPostCount + panel.ReadCount);
        Assert.False(await receipts.WalletOperations.AnyAsync(x => x.AmountToman < 0));
        Assert.False(await users.WalletLedgerEntries.AnyAsync());
    }

    /// <summary>Separates the two crash windows around the durable first-write marker.</summary>
    /// <returns>A check that only a pre-POST claim expires and that its stale executor cannot begin a delayed write.</returns>
    /// <remarks>An operation after the marker requires evidence even if no HTTP response was received.</remarks>
    [Fact]
    public async Task Renewal_stale_processing_without_mutation_can_release_but_late_claim_cannot_post()
    {
        using var stores = new Databases();
        var store = ManualReviewStore(stores);
        var (operation, _) = await store.CreateOrGetAsync(DelayedRenewal("old").Draft);
        Assert.True(await store.TryClaimFreshAsync(operation));
        await using var users = stores.Users.CreateDbContext();
        await users.XuiV3RenewalOperations.ExecuteUpdateAsync(s => s.SetProperty(x => x.LeaseUntilUtc, DateTime.UtcNow.AddMinutes(-1)));
        Assert.Empty(await store.ClaimDueReconciliationAsync(1));
        Assert.False(await store.MarkMutationStartedAsync(operation));
        Assert.Equal(Lifecycle.Failed, (await store.GetByKeyAsync(operation.OperationKey))!.Status);
        Assert.True((await store.CreateOrGetAsync(DelayedRenewal("new").Draft)).Created);
    }

    /// <summary>Checks that delayed financial settlement cannot re-enable a subsequently disabled client.</summary>
    /// <returns>One exact receipt for the earlier proven success, zero new XUI writes and no second settlement.</returns>
    /// <remarks>Post-success drift does not authorize another update to the possibly reassigned email.</remarks>
    [Fact]
    public async Task Renewal_restart_after_applied_does_not_mutate_the_current_client()
    {
        using var stores = new Databases();
        await using var panel = await FakeUpstreamPanel.StartAsync();
        var wallet = new CredentialsStore(stores.Credentials);
        await wallet.AddEmptyUser(131);
        await wallet.AddFund(131, 100_000, "seed");
        var store = ManualReviewStore(stores);
        var draft = DelayedRenewal("already-applied").Draft;
        var (operation, _) = await store.CreateOrGetAsync(draft);
        Assert.True(await store.TryClaimFreshAsync(operation));
        Assert.True(await store.MarkMutationStartedAsync(operation));
        Assert.True(await store.MarkAppliedAsync(operation));
        panel.SeedClient(draft.TargetEmail, 100, 200, enable: false);
        await using var db = stores.Users.CreateDbContext();
        await db.XuiV3RenewalOperations.ExecuteUpdateAsync(s => s.SetProperty(x => x.NextReconcileAtUtc, DateTime.UtcNow));
        Assert.Equal(1, await RestartRenewalsAsync(stores, panel));
        Assert.Equal(0, panel.TotalPostCount);
        Assert.Equal(25_000, await wallet.GetAccountBalance(131));
        Assert.Equal(0, await RestartRenewalsAsync(stores, panel));
    }

    /// <summary>Tests that UUID and legacy email fallback cannot race past each other's disjoint unique keys.</summary>
    /// <param name="legacyFirst">True starts with an email-only operation; false exercises the reverse order.</param>
    /// <returns>A test requiring a sole active operation even when the forms use different case or surrounding whitespace.</returns>
    /// <remarks>The store, not a preceding advisory UI check, must reject the second admission.</remarks>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Renewal_restart_incompatible_lock_shapes_share_one_admission_gate(bool legacyFirst)
    {
        using var stores = new Databases();
        var store = ManualReviewStore(stores);
        var legacy = DelayedRenewal("legacy").Draft;
        legacy.TargetUuid = string.Empty;
        legacy.TargetEmail = " SLOT@integration.invalid ";
        var current = DelayedRenewal("current").Draft;
        Assert.True((await store.CreateOrGetAsync(legacyFirst ? legacy : current)).Created);
        await Assert.ThrowsAsync<XuiV3RenewalOperationStore.AccountRenewalLockedException>(() =>
            store.CreateOrGetAsync(legacyFirst ? current : legacy));
    }

    /// <summary>Simulates losing the process after the wallet receipt but before the users.db journal.</summary>
    /// <param name="site">True for a committed website debit; false for an atomic bot receipt.</param>
    /// <returns>Completion after two worker cycles prove no duplicate financial effect or panel mutation.</returns>
    /// <remarks>An expired claim with conclusive evidence needs projection only, not a second debit or manual hold.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Renewal_recovers_a_proven_orphaned_receipt_without_a_second_debit(bool site)
    {
        using var stores = new Databases();
        await using var panel = await FakeUpstreamPanel.StartAsync();
        var wallet = new CredentialsStore(stores.Credentials);
        await wallet.AddEmptyUser(131);
        await wallet.AddFund(131, 100_000, "seed");
        var store = ManualReviewStore(stores);
        var draft = DelayedRenewal("receipt").Draft;
        if (site)
            draft.PaymentMethod = "gozargah_site_wallet";
        var (operation, _) = await store.CreateOrGetAsync(draft);
        Assert.True(await store.TryClaimFreshAsync(operation));
        Assert.True(await store.MarkMutationStartedAsync(operation));
        Assert.True(await store.MarkAppliedAsync(operation));
        Assert.True(await store.TryClaimSettlementAsync(operation));
        await using var db = stores.Users.CreateDbContext();
        if (site)
        {
            db.Add(new SiteWalletDebitOperation
            {
                Id = "site:131:xui-v3-client:" + operation.OperationId, OwnerTelegramUserId = 131,
                AmountToman = 75_000, Status = "applied", BeforeBalance = 100_000, AfterBalance = 25_000
            });
            await db.SaveChangesAsync();
        }
        else
            await wallet.MutateWalletAsync(131, -75_000, "renew:" + operation.OperationId, default, "main");
        await db.XuiV3RenewalOperations.ExecuteUpdateAsync(x => x
            .SetProperty(p => p.SettlementStartedAtUtc, DateTime.UtcNow.AddMinutes(-5))
            .SetProperty(p => p.NextReconcileAtUtc, DateTime.UtcNow));
        Assert.Equal(1, await RestartRenewalsAsync(stores, panel));
        Assert.Equal(0, await RestartRenewalsAsync(stores, panel));
        var done = await db.XuiV3RenewalOperations.AsNoTracking().SingleAsync();
        Assert.Equal(Settlement.Settled, done.SettlementStatus);
        Assert.Null(done.AccountLockKey);
        Assert.Equal(site ? 100_000 : 25_000, await wallet.GetAccountBalance(131));
        Assert.Equal(site ? 0 : 1, await db.WalletLedgerEntries.CountAsync());
        Assert.Equal(0, panel.TotalPostCount + panel.ReadCount);
    }

    /// <summary>Only a matching original buyer and a won lease may settle an applied account.</summary>
    /// <param name="scenario">State of the original settlement claim and its immutable receipt.</param>
    /// <returns>A task completing after the persisted claim, account lock, wallet and ledger have been inspected.</returns>
    /// <remarks>Even an expired lease is not permission to reconstruct a missing debit after a crash.</remarks>
    [Theory]
    [InlineData("busy")]
    [InlineData("orphan")]
    [InlineData("delivered")]
    [InlineData("wrong-amount")]
    public async Task Renewal_post_commit_review_never_invents_a_debit(string scenario)
    {
        using var stores = new Databases();
        var store = ManualReviewStore(stores);
        var wallet = new CredentialsStore(stores.Credentials);
        await wallet.AddEmptyUser(131);
        await wallet.AddFund(131, 100_000, "seed");
        var draft = DelayedRenewal("hold").Draft;
        var (row, _) = await store.CreateOrGetAsync(draft);
        Assert.True(await store.TryClaimFreshAsync(row));
        Assert.True(await store.MarkMutationStartedAsync(row));
        Assert.True(await store.MarkAppliedAsync(row));
        await using var host = RenewalProvider(stores, store, "http://127.0.0.1:1");
        using var scope = host.CreateScope();
        var useCase = scope.ServiceProvider.GetRequiredService<Adminbot.Application.Renewals.SettleOwnedRenewal>();
        Assert.True((await useCase.ExecuteAsync(row.OperationKey, "other", 131, default)).ManualReview);
        Assert.True((await useCase.ExecuteAsync(row.OperationKey, "main", 137, default)).ManualReview);
        Assert.True(await store.TryClaimSettlementAsync(row));

        await using var db = stores.Users.CreateDbContext();
        if (scenario == "orphan")
            await db.XuiV3RenewalOperations.ExecuteUpdateAsync(x =>
                x.SetProperty(p => p.SettlementStartedAtUtc, DateTime.UtcNow.AddMinutes(-5)));
        if (scenario == "delivered")
            await store.MarkSettledAsync(row);
        if (scenario == "wrong-amount")
        {
            await wallet.MutateWalletAsync(131, -500, "renew:" + row.OperationId, default, "main");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                useCase.ExecuteAsync(row.OperationKey, "main", 131, default));
        }
        else
        {
            var result = await useCase.ExecuteAsync(row.OperationKey, "main", 131, default);
            Assert.Null(result.Receipt);
            Assert.Equal(scenario == "busy", result.InProgress);
            Assert.Equal(scenario == "orphan", result.ManualReview);
        }
        var saved = await db.XuiV3RenewalOperations.AsNoTracking().SingleAsync();
        Assert.Equal(scenario == "delivered" ? Settlement.Settled :
            scenario == "orphan" ? Settlement.ManualReview : Settlement.Settling, saved.SettlementStatus);
        Assert.Equal(scenario != "delivered", saved.AccountLockKey != null);
        Assert.Equal(scenario == "wrong-amount" ? 99_500 : 100_000, await wallet.GetAccountBalance(131));
        Assert.Empty(await db.WalletLedgerEntries.ToListAsync());
    }

    /// <summary>Proves recovery consumes a paid tenant renewal's original terms without a current sale plan or panel write.</summary>
    /// <param name="caseName">Synthetic payment, actor and target variants. Only matching evidence may produce profit.</param>
    /// <returns>Completion after the isolated worker verifies settlement, lock state and the single owner credit.</returns>
    /// <remarks>The retired service and expired-client flag guard against re-entering catalog selection or replaying reset.</remarks>
    [Theory]
    [InlineData("paid")]
    [InlineData("missing-payment")]
    [InlineData("changed-buyer")]
    [InlineData("changed-uuid")]
    [InlineData("wrong-amount")]
    [InlineData("other-store")]
    [InlineData("unlinked")]
    public async Task Renewal_tenant_recovery_uses_frozen_terms_and_original_payment(string caseName)
    {
        using var stores = new Databases();
        await using var panel = await FakeUpstreamPanel.StartAsync();
        var wallet = new CredentialsStore(stores.Credentials);
        await wallet.AddEmptyUser(711);
        await wallet.AddEmptyUser(7468859738);
        var orderId = await SeedRenewalOrderAsync(stores, "legacy-catalog");
        var store = ManualReviewStore(stores);
        var draft = DelayedRenewal("tenant-renew-legacy-catalog").Draft;
        draft.TenantBotOrderId = "legacy-catalog";
        draft.BotId = draft.TenantBotId = "tenant-reset";
        draft.ServiceKey = "tenant-service";
        draft.TelegramUserId = 7468859738;
        draft.PriceToman = 150_000;
        draft.PaymentMethod = "tenant_order";
        draft.ShouldResetTraffic = true;
        await using var db = stores.Users.CreateDbContext();
        var order = await db.TenantBotOrders.SingleAsync(x => x.Id == orderId);
        order.TargetAccountEmail = draft.TargetEmail;
        order.TargetAccountUuid = caseName == "changed-uuid" ? Guid.NewGuid().ToString("D") : draft.TargetUuid;
        if (caseName == "changed-buyer")
            order.CustomerTelegramUserId = 711;
        order.PaidAtUtc = DateTime.UtcNow;
        db.BotInstances.Add(new BotInstance
        {
            Id = "tenant-reset", Type = BotInstanceTypes.Tenant, Enabled = true, OwnerTelegramUserId = 711,
            Username = "reset_store", Token = "10004:" + new string('b', 35)
        });
        if (caseName != "missing-payment")
        {
            var paid = new HooshPayPaymentInfo
            {
                BotId = caseName == "other-store" ? "wrong" : order.TenantBotId,
                TenantBotOrderId = orderId, OrderId = order.OrderId,
                TelegramUserId = order.CustomerTelegramUserId, TenantOwnerTelegramUserId = 711,
                PaymentPurpose = TenantBotPaymentPurposes.TenantOrder,
                AmountToman = order.SalePriceToman - (caseName == "wrong-amount" ? 1 : 0),
                PaymentStatus = HooshPayStatuses.Paid, PaidAtUtc = order.PaidAtUtc
            };
            db.HooshPayPaymentInfos.Add(paid);
            await db.SaveChangesAsync();
            order.HooshPayPaymentInfoId = caseName == "unlinked" ? null : paid.Id;
        }
        await db.SaveChangesAsync();
        var (operation, _) = await store.CreateOrGetAsync(draft);
        Assert.True(await store.TryClaimFreshAsync(operation));
        Assert.True(await store.MarkMutationStartedAsync(operation));
        Assert.True(await store.MarkAppliedAsync(operation));
        await db.XuiV3RenewalOperations.ExecuteUpdateAsync(x => x.SetProperty(p => p.NextReconcileAtUtc, DateTime.UtcNow));
        Assert.Equal(1, await RestartRenewalsAsync(stores, panel));
        Assert.Equal(0, await RestartRenewalsAsync(stores, panel));
        await db.Entry(order).ReloadAsync();
        var approved = caseName == "paid";
        Assert.Equal(approved, order.IsFulfilled);
        Assert.Equal(approved ? 50_000 : 0, await wallet.GetAccountBalance(711));
        if (approved)
        {
            var profit = await wallet.GetWalletOperationAsync($"tenant:{order.Id}:profit", default);
            Assert.NotNull(profit);
            Assert.Equal(order.TenantBotId, profit.BotId);
        }
        Assert.Equal(approved ? 1 : 0, await db.TenantBotLedgerEntries.CountAsync());
        Assert.Equal(approved ? 3 : 0, await db.TenantOrderNotifications.CountAsync());
        Assert.Equal(approved, (await store.GetByKeyAsync(draft.OperationKey))!.AccountLockKey == null);
        Assert.Equal(0, panel.TotalPostCount + panel.ReadCount);
    }

    /// <summary>Competes for a single UUID using both legacy email and current key shapes on independent writers.</summary>
    /// <returns>A test proving exactly one claim survives, and stale failure cannot unlock an applied mutation.</returns>
    /// <remarks>A duplicate operation key with the wrong payer is not permission to read or charge another operation.</remarks>
    [Fact]
    public async Task Renewal_concurrent_admission_stale_failure_and_duplicate_settlement_are_fenced()
    {
        using var stores = new Databases();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, 6).Select(async index =>
        {
            var draft = DelayedRenewal("parallel-" + index).Draft;
            if (index % 2 == 0)
                draft.TargetUuid = string.Empty;
            var store = ManualReviewStore(stores);
            await ready.Task;
            try
            {
                return (await store.CreateOrGetAsync(draft)).Operation;
            }
            catch (XuiV3RenewalOperationStore.AccountRenewalLockedException)
            {
                return null;
            }
        }).ToArray();
        ready.SetResult();
        var winner = Assert.Single((await Task.WhenAll(tasks)).OfType<XuiV3RenewalOperation>());
        var store = ManualReviewStore(stores);
        var wrongActor = DelayedRenewal(winner.OperationKey).Draft;
        wrongActor.TelegramUserId++;
        await Assert.ThrowsAsync<XuiV3RenewalOperationStore.AccountRenewalLockedException>(() =>
            store.CreateOrGetAsync(wrongActor));

        Assert.True(await store.TryClaimFreshAsync(winner));
        Assert.False(await store.MarkAppliedAsync(winner));
        Assert.True(await store.MarkMutationStartedAsync(winner));
        Assert.False(await store.MarkMutationStartedAsync(winner));
        var beforeAcceptance = DateTime.UtcNow;
        Assert.True(await store.MarkAppliedAsync(winner));
        Assert.True(winner.NextReconcileAtUtc >= beforeAcceptance.AddMinutes(2));
        await store.MarkFailedAsync(winner, "late reply");
        Assert.NotNull(await store.FindBlockingOperationAsync(winner.TargetUuid, winner.TargetEmail));
        Assert.True(await store.TryClaimSettlementAsync(winner));
        Assert.False(await store.TryClaimSettlementAsync(winner));
        await store.MarkSettledAsync(winner);
        var first = winner.SettledAtUtc;
        await store.MarkSettledAsync(winner);
        var notices = await Task.WhenAll(store.MarkSuccessLogSentAsync(winner), store.MarkSuccessLogSentAsync(winner));
        Assert.Single(notices, accepted => accepted);
        Assert.Equal(first, winner.SettledAtUtc);
        Assert.Null(await store.FindBlockingOperationAsync(winner.TargetUuid, winner.TargetEmail));
    }

    /// <summary>Checks actual database transitions for reset grace, partial commits and identity changes.</summary>
    /// <param name="outcome">Controlled synthetic panel observation, never a user-supplied status.</param>
    /// <returns>A test proving no wallet debit or new mutation on inconclusive or unchanged outcomes.</returns>
    /// <remarks>Only the synthetic timestamps are moved back; the row must stay locked through the first two probes.</remarks>
    [Theory]
    [InlineData("pre")]
    [InlineData("partial")]
    [InlineData("recreated")]
    public async Task Renewal_recovery_keeps_manual_evidence_and_releases_only_exact_pre(string outcome)
    {
        using var stores = new Databases();
        await using var panel = await FakeUpstreamPanel.StartAsync();
        var (draft, before, payload) = DelayedRenewal("evidence");
        Assert.NotNull(before.Email);
        Assert.NotNull(before.Uuid);
        Assert.NotNull(before.SubId);
        Assert.NotNull(before.Comment);
        panel.SeedClient(before.Email, 10, 20);
        panel.SetClientIdentity(before.Email, outcome == "recreated" ? Guid.NewGuid().ToString() : before.Uuid, before.SubId);
        panel.SetClientProvenance(before.Email, before.TgId, before.Comment);
        panel.SetClientQuota(before.Email, outcome == "partial" ? payload.TotalGB : before.TotalGB, before.ExpiryTime);
        var store = ManualReviewStore(stores);
        var (operation, _) = await store.CreateOrGetAsync(draft);
        Assert.True(await store.TryClaimFreshAsync(operation));
        Assert.True(await store.MarkMutationStartedAsync(operation));
        await store.MarkAmbiguousAsync(operation, "timeout");
        await using var db = stores.Users.CreateDbContext();
        var origin = DateTime.UtcNow.AddMinutes(-20);
        await db.XuiV3RenewalOperations.ExecuteUpdateAsync(s => s.SetProperty(x => x.MutationStartedAtUtc, origin));
        var limit = outcome == "pre" ? 3 : 1;
        for (var i = 0; i < limit; i++)
        {
            Assert.NotNull(await store.FindBlockingOperationAsync(before.Uuid, before.Email));
            await db.XuiV3RenewalOperations.ExecuteUpdateAsync(s => s.SetProperty(x => x.NextReconcileAtUtc, DateTime.UtcNow));
            Assert.Equal(1, await RestartRenewalsAsync(stores, panel));
            if (i == 0 && outcome == "pre")
            {
                Assert.Equal(1, (await store.GetByKeyAsync(draft.OperationKey))!.PreMutationObservationCount);
                await db.XuiV3RenewalOperations.ExecuteUpdateAsync(s =>
                    s.SetProperty(x => x.FirstPreMutationObservedAtUtc, origin.AddSeconds(5)));
            }
        }
        var final = await db.XuiV3RenewalOperations.AsNoTracking().SingleAsync();
        Assert.Equal(Settlement.Pending, final.SettlementStatus);
        Assert.Equal(outcome == "pre" ? Lifecycle.Failed : Lifecycle.ManualReview, final.Status);
        Assert.Equal(outcome == "pre", final.AccountLockKey == null);
        Assert.Equal(outcome == "pre" ? "DefinitelyPreMutation" : outcome == "partial" ? "PartiallyApplied" : "Drifted",
            final.LastComparisonOutcome);
        Assert.Equal(0, await RestartRenewalsAsync(stores, panel));
        Assert.False(await db.WalletLedgerEntries.AnyAsync());
        Assert.Equal(0, panel.TotalPostCount);
    }
}
