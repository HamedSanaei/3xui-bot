using Adminbot.Application.Orders;
using Adminbot.Domain.Orders;
using Adminbot.Services.Orders;
using Adminbot.Domain;
using Adminbot.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Telegram.Bot.Requests;
using Telegram.Bot.Requests.Abstractions;
using Xunit;

public sealed partial class ConcurrencyTests
{
    /// <summary>Stops the purchase between its credentials receipt and users ledger, then repeats confirmation with fresh services.</summary>
    /// <param name="secondFailure">Synthetic rejection or duplicate response for item two; null exercises the one-item path.</param>
    /// <returns>A test that passes only if one proved item funds exactly one ledger row and one delivery across restarts.</returns>
    /// <remarks>SQLite deliberately rejects the first projection. Recovery checks a changed UUID, a forged legacy click,
    /// and (for single sales) a ledger worker winning the race before the buyer returns. All HTTP is loopback.</remarks>
    [Theory]
    [InlineData(null)]
    [InlineData("at least one inbound is required")]
    [InlineData("client already exists")]
    public async Task Owned_order_restarts_after_debit_without_reposting_or_repricing(string? secondFailure)
    {
        const long buyerId = 5091;
        const string botId = "owned-order-test";
        using var databases = new Databases();
        await using var panel = await ProvisionalPanel.StartAsync();
        panel.SecondAddFailure = secondFailure;
        var count = secondFailure == null ? 1 : 3;
        var client = new StorefrontClient();
        using var context = new BotContextAccessor().Push(new BotRuntimeContext
        {
            Config = new BotInstanceConfig { Id = botId, Type = BotInstanceTypes.Owned }, Client = client
        });
        var plan = new XuiV3PurchaseSelection { ServiceKey = "normal", DurationKey = "m1", TrafficGb = 10, AccountCount = count };
        var prior = UserDbContext.DatabasePath;
        UserDbContext.ConfigureDatabasePath(Path.Combine(databases.DirectoryPath, "users.db"));
        try
        {
            long price = 0;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                await using var provider = OwnedOrderProvider(databases, panel.Url);
                await using var scope = provider.CreateAsyncScope();
                var services = scope.ServiceProvider;
                var credentials = services.GetRequiredService<CredentialsStore>();
                var state = services.GetRequiredService<UserStateStore>();
                var flow = services.GetRequiredService<XuiV3BotFlowService>();
                await using var users = databases.Users.CreateDbContext();
                if (attempt == 0)
                {
                    price = services.GetRequiredService<XuiV3PurchaseService>().ResolveOwnedPurchase(plan, false).PriceToman;
                    Assert.True(price > 0);
                    await credentials.AddEmptyUser(buyerId);
                    await credentials.SavePhoneNumber(buyerId, "+989123456789");
                    // Enough for admission, not for a second full order after any single successful item.
                    await credentials.MutateWalletAsync(buyerId, price * count, "test:order:fund");
                    await state.SaveUserStatus(new User
                    {
                        Id = buyerId, Flow = "xui-v3", LastStep = "confirm", SelectedCountry = "normal",
                        SelectedPeriod = "m1", TotoalGB = "10", PendingAccountCount = count, PurchaseSessionId = "r4"
                    });
                    await users.Database.ExecuteSqlRawAsync("""
                        CREATE TRIGGER pause_projection BEFORE INSERT ON WalletLedgerEntries
                        BEGIN SELECT RAISE(ABORT, 'interrupted after receipt'); END;
                        """);
                }
                var user = await credentials.GetUserStatusWithId(buyerId);
                if (attempt == 1)
                {
                    if (secondFailure == null)
                    {
                        await using var wallet = databases.Credentials.CreateDbContext();
                        await wallet.WalletOperations.Where(x => x.AmountToman < 0)
                            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAtUtc, DateTime.UtcNow.AddMinutes(-2)));
                        using var worker = new WalletOperationReconciliationService(databases.Credentials, databases.Users,
                            services.GetRequiredService<WalletLedgerService>(), NullLogger<WalletOperationReconciliationService>.Instance);
                        Assert.Equal(1, await worker.ReconcileAsync());
                        Assert.Equal(0, await worker.ReconcileAsync());
                        var paid = await users.Set<OwnedPurchaseOrder>().AsNoTracking().SingleAsync();
                        Assert.NotNull(paid.SettledAtUtc);
                        Assert.Equal(paid.Id, (await users.WalletLedgerEntries.AsNoTracking().SingleAsync()).OrderId);
                    }
                    var original = panel.PanelUuid;
                    panel.PanelUuid = Guid.NewGuid().ToString("D");
                    Assert.True(await flow.TryHandleCallbackAsync(client,
                        ConnectionGuideCallback(buyerId, XuiV3PurchaseCallbacks.Confirm(plan)), user,
                        await state.GetUserStatus(buyerId), null, default));
                    Assert.Empty(client.SinglePhotoCaptions);
                    panel.PanelUuid = original;
                    Assert.True(await flow.TryHandleCallbackAsync(client,
                        ConnectionGuideCallback(buyerId, "x3:ok:normal:100:m1"), user,
                        await state.GetUserStatus(buyerId), null, default));
                    Assert.Empty(client.SinglePhotoCaptions);
                }
                Assert.True(await flow.TryHandleCallbackAsync(client,
                    ConnectionGuideCallback(buyerId, XuiV3PurchaseCallbacks.Confirm(plan)),
                    user, await state.GetUserStatus(buyerId), null, default));
                Assert.Equal(price * (count - 1), await credentials.GetAccountBalance(buyerId));
                Assert.Equal(count == 1 ? 1 : 2, panel.PostCount);
                if (attempt == 0)
                {
                    Assert.Empty(client.SinglePhotoCaptions);
                    Assert.False(await users.WalletLedgerEntries.AnyAsync());
                    var frozen = await users.Set<OwnedPurchaseOrder>().AsNoTracking().Include(x => x.Items).SingleAsync();
                    Assert.NotNull(frozen.FundedAtUtc);
                    Assert.Null(frozen.SettledAtUtc);
                    Assert.Equal(price, frozen.ProvenSubtotal());
                    Assert.Equal(count, frozen.Items.Count);
                    if (count > 1)
                    {
                        var second = secondFailure == "client already exists" ? PurchaseItemResult.Uncertain : PurchaseItemResult.Rejected;
                        Assert.Equal(second, frozen.Items.Single(x => x.Position == 2).Result);
                        Assert.Equal(PurchaseItemResult.NotStarted, frozen.Items.Single(x => x.Position == 3).Result);
                    }
                    await users.Database.ExecuteSqlRawAsync("DROP TRIGGER pause_projection;");
                    continue;
                }
                Assert.Single(client.SinglePhotoCaptions);
                var ledger = await users.WalletLedgerEntries.SingleAsync();
                Assert.Equal("purchase:purchase:owned-order-test:r4:debit", ledger.IdempotencyKey);
                Assert.Equal("purchase:owned-order-test:r4", ledger.OrderId);
                Assert.Equal(price, ledger.AmountToman);
                Assert.Equal(price * count, ledger.BalanceBefore);
                Assert.Equal(price * (count - 1), ledger.BalanceAfter);
                var restored = await users.Set<OwnedPurchaseOrder>().Include(x => x.Items).SingleAsync();
                Assert.NotNull(restored.SettledAtUtc);
                Assert.Equal(1, restored.Items.Single(x => x.Position == 1).MessageId);
                Assert.Equal(1, (await state.GetUserStatus(buyerId)).AccountCounter);
            }
        }
        finally
        {
            UserDbContext.ConfigureDatabasePath(prior);
        }
    }

    /// <summary>Proves that the additive order migration never infers funding or delivery from historical panel reservations.</summary>
    /// <returns>A regression check that a legacy creation and atomic admission guard survive the users.db upgrade.</returns>
    /// <remarks>No credentials wallet, live bot or external panel is involved. The old reservation remains available for review.</remarks>
    [Fact]
    public async Task Owned_order_upgrade_leaves_old_reservations_unfunded_and_unreplayed()
    {
        using var databases = new Databases(initialize: false);
        await using var db = databases.Users.CreateDbContext();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261227000000_AddReleaseNoticeReceipts");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO XuiV3CreationOperations(OperationKey,PanelKey,TelegramUserId,ClientJson,InboundIdsJson,CreatedAtUtc,Outcome)
            VALUES ('create:purchase:demo:123:1','A',741,'{{}}','[1]','2026-01-01',3)
            """);
        await migrator.MigrateAsync();
        await using var current = databases.Users.CreateDbContext();
        Assert.False(current.Database.HasPendingModelChanges());
        current.BotUserStates.Add(new BotUserState
        {
            BotId = "demo", TelegramUserId = 741, Flow = "xui-v3", LastStep = "confirm", PurchaseSessionId = "123"
        });
        await current.SaveChangesAsync();
        var sale = TestSealedSale(false);
        sale.Items.Clear();
        sale.SealedAtUtc = null;
        Assert.False(await new OwnedPurchaseJournal(databases.Users).StartAsync(sale, default));
        Assert.Equal(XuiV3CreationOutcome.DefinitiveRejected, (await current.XuiV3CreationOperations.SingleAsync()).Outcome);
        Assert.False(await current.Set<OwnedPurchaseOrder>().AnyAsync());
        Assert.False(await current.Set<OwnedPurchaseItem>().AnyAsync());
        Assert.False(await current.WalletLedgerEntries.AnyAsync());
    }

    /// <summary>Simulates Telegram accepting a photo and losing its response before the local message ID update.</summary>
    /// <remarks>This double records the real send before failing. Counting only successful awaits would miss a duplicate.</remarks>
    private sealed class LostPurchaseAck : StorefrontClient
    {
        /// <summary>Records the transport request and interrupts only the first account photo.</summary>
        /// <typeparam name="TResponse">Expected Telegram SDK return type.</typeparam>
        /// <param name="request">Synthetic Telegram request for an isolated buyer.</param>
        /// <param name="cancellationToken">Test cancellation forwarded to the recorder.</param>
        /// <returns>The fake Telegram result unless this is the first photo.</returns>
        /// <exception cref="TimeoutException">The first photo was accepted but no response arrived.</exception>
        public override Task<TResponse> SendRequest<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            var result = base.SendRequest(request, cancellationToken);
            if (request is SendPhotoRequest && SinglePhotoSends == 1)
                throw new TimeoutException("accepted without acknowledgement");
            return result;
        }
    }

    /// <summary>Runs two simultaneous confirmations with an actual SQLite sale and a lost Telegram acknowledgement.</summary>
    /// <returns>A test proving a single add, charge and send even when a competing callback sees no remaining funds.</returns>
    /// <remarks>The still-claimed slot is recoverable through account management, not by replaying the order.</remarks>
    [Fact]
    public async Task Owned_order_concurrent_callbacks_cannot_replay_an_uncertain_telegram_send()
    {
        using var databases = new Databases();
        await using var panel = await ProvisionalPanel.StartAsync();
        await using var provider = OwnedOrderProvider(databases, panel.Url);
        var firstClient = new LostPurchaseAck();
        var nextClient = new LostPurchaseAck();
        using var context = new BotContextAccessor().Push(new BotRuntimeContext
        {
            Config = new BotInstanceConfig { Id = "owned-lost-ack", Type = BotInstanceTypes.Owned }, Client = firstClient
        });
        const long buyer = 5092;
        var credentials = provider.GetRequiredService<CredentialsStore>();
        var state = provider.GetRequiredService<UserStateStore>();
        await credentials.AddEmptyUser(buyer);
        await credentials.SavePhoneNumber(buyer, "+989123456789");
        await credentials.MutateWalletAsync(buyer, 1_000_000, "test:lost:fund");
        await state.SaveUserStatus(new User
        {
            Id = buyer, Flow = "xui-v3", LastStep = "confirm", SelectedCountry = "normal",
            SelectedPeriod = "m1", TotoalGB = "10", PendingAccountCount = 1
        });
        var plan = new XuiV3PurchaseSelection { ServiceKey = "normal", DurationKey = "m1", TrafficGb = 10 };
        var saved = await state.GetUserStatus(buyer);
        var profile = await credentials.GetUserStatusWithId(buyer);
        await using var a = provider.CreateAsyncScope();
        await using var b = provider.CreateAsyncScope();
        var data = XuiV3PurchaseCallbacks.Confirm(plan);
        await Task.WhenAll(
            a.ServiceProvider.GetRequiredService<XuiV3BotFlowService>().TryHandleCallbackAsync(
                firstClient, ConnectionGuideCallback(buyer, data), profile, saved, null, default),
            b.ServiceProvider.GetRequiredService<XuiV3BotFlowService>().TryHandleCallbackAsync(
                nextClient, ConnectionGuideCallback(buyer, data), profile, saved, null, default));

        Assert.Equal(1, panel.PostCount);
        Assert.Equal(1, firstClient.SinglePhotoSends + nextClient.SinglePhotoSends);
        await using var db = databases.Users.CreateDbContext();
        var order = await db.Set<OwnedPurchaseOrder>().Include(x => x.Items).SingleAsync();
        var item = Assert.Single(order.Items);
        Assert.NotNull(order.SettledAtUtc);
        Assert.NotNull(item.SendStartedAtUtc);
        Assert.Null(item.MessageId);
        Assert.Equal(order.UnitToman, (await db.WalletLedgerEntries.SingleAsync()).AmountToman);
        Assert.Equal(1_000_000 - order.UnitToman, await credentials.GetAccountBalance(buyer));
    }

    /// <summary>Changes a real owned quote after preview and confirms both the old and refreshed buttons through the dispatcher.</summary>
    /// <returns>A test proving that the stale amount or a crafted legacy button cannot admit work on a new quote.</returns>
    /// <remarks>The second fresh confirmation still uses the configured price and exactly one creation.</remarks>
    [Fact]
    public async Task Owned_order_requires_current_quote_and_refreshes_changed_terms_before_effects()
    {
        using var databases = new Databases();
        await using var panel = await ProvisionalPanel.StartAsync();
        await using var provider = OwnedOrderProvider(databases, panel.Url);
        await using var scope = provider.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var client = new StorefrontClient();
        using var context = new BotContextAccessor().Push(new BotRuntimeContext
        {
            Config = new BotInstanceConfig { Id = "owned-quote", Type = BotInstanceTypes.Owned }, Client = client
        });
        const long buyer = 5093;
        var credentials = services.GetRequiredService<CredentialsStore>();
        var state = services.GetRequiredService<UserStateStore>();
        var flow = services.GetRequiredService<XuiV3BotFlowService>();
        await credentials.AddEmptyUser(buyer);
        await credentials.SavePhoneNumber(buyer, "+989123456789");
        await credentials.MutateWalletAsync(buyer, 1_000_000, "test:quote:fund");
        var profile = await credentials.GetUserStatusWithId(buyer);
        var plan = new XuiV3PurchaseSelection { ServiceKey = "normal", DurationKey = "m1", TrafficGb = 10 };
        var current = OwnedPurchaseExecution.Quote(
            services.GetRequiredService<XuiV3PurchaseService>().ResolveOwnedPurchase(plan, false), plan, false);
        var prior = (current with { UnitToman = current.UnitToman + 1 }).Issue();
        Assert.False(current.Matches(prior));
        Assert.False(current.Matches("q2."));
        Assert.False((current with { Colleague = true }).Matches(current.Issue()));
        Assert.False((current with { Quantity = 2 }).Matches(current.Issue()));
        Assert.True(System.Text.Encoding.UTF8.GetByteCount($"x3:sitepay:{prior}") <= 64);
        await state.SaveUserStatus(new User
        {
            Id = buyer, Flow = "xui-v3", LastStep = "confirm", SelectedCountry = "normal",
            SelectedPeriod = "m1", TotoalGB = "10", PendingAccountCount = 1, PurchaseSessionId = prior
        });
        var stale = $"x3:ok:{prior}";
        foreach (var action in new[] { stale, stale, XuiV3PurchaseCallbacks.Confirm(plan), "x3:ok:q2.forged" })
            await flow.TryHandleCallbackAsync(client, ConnectionGuideCallback(buyer, action), profile,
                await state.GetUserStatus(buyer), null, default);
        Assert.Equal(0, panel.PostCount);
        Assert.Equal(1_000_000, await credentials.GetAccountBalance(buyer));
        await using var db = databases.Users.CreateDbContext();
        Assert.False(await db.Set<OwnedPurchaseOrder>().AnyAsync());
        var next = await state.GetUserStatus(buyer);
        Assert.True(current.Matches(next.PurchaseSessionId));
        var refreshed = Assert.Single(client.Callbacks, x => x == $"x3:ok:{next.PurchaseSessionId}");
        await flow.TryHandleCallbackAsync(client, ConnectionGuideCallback(buyer, refreshed), profile, next, null, default);
        Assert.Equal(1, panel.PostCount);
        Assert.Single(client.SinglePhotoCaptions);
        Assert.Equal(1_000_000 - current.UnitToman, await credentials.GetAccountBalance(buyer));
    }

    /// <summary>Checks legacy, in-flight and unknown panel outcomes without issuing any mutation or charge.</summary>
    /// <returns>A test proving that even an explicit operator action cannot open a generation on unknown evidence.</returns>
    [Fact]
    public async Task Owned_order_and_tenant_attempts_share_conservative_outcome_classification()
    {
        Assert.Equal(PurchaseItemResult.NotStarted, PurchaseBatch.Classify(null));
        Assert.Equal(PurchaseItemResult.NotStarted, PurchaseBatch.Classify(XuiV3CreationOutcome.Reserved));
        Assert.Equal(PurchaseItemResult.Uncertain, PurchaseBatch.Classify(XuiV3CreationOutcome.PostStarted));
        Assert.Equal(PurchaseItemResult.Uncertain, PurchaseBatch.Classify((XuiV3CreationOutcome)99));
        using var databases = new Databases();
        await using var db = databases.Users.CreateDbContext();
        db.Add(TenantAttempt(205, 1, (XuiV3CreationOutcome)99));
        await db.SaveChangesAsync();
        var authorization = TenantProvisioningRetryAuthorization.ReviewedRecovery(7, 205, "review-41");
        var result = await TenantCoordinator(databases).ResolvePurchaseAttemptAsync(205, authorization, default);
        Assert.False(result.Allowed);
        Assert.Equal(1, await db.XuiV3CreationOperations.CountAsync());
    }
    /// <summary>Prevents an old unpaid site sale from deleting a different account after email reuse.</summary>
    /// <returns>A loopback test that only the original identity can reach the compensating delete.</returns>
    /// <remarks>All accounts and payment evidence are synthetic. No payment is posted in this test.</remarks>
    [Fact]
    public async Task Owned_order_compensation_requires_complete_live_identity()
    {
        using var databases = new Databases();
        await using var panel = await ProvisionalPanel.StartAsync();
        await using var host = OwnedOrderProvider(databases, panel.Url);
        await using var scope = host.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var server = new ServerInfo { Url = panel.Url, ApiToken = "test-only" };
        using var client = new HttpClient();
        using var request = new StringContent("""{"client":{"email":"slot-1","tgId":741,"subId":"synthetic"}}""");
        using var created = await client.PostAsync(panel.Url + "/panel/api/clients/add", request);
        created.EnsureSuccessStatusCode();
        var item = new XuiV3AccountCreationResult { Email = "slot-1", Uuid = panel.PanelUuid, SubId = "synthetic" };
        Assert.False(await ApiServicev3.TryDeleteUnfundedPurchaseAsync(server, settings, 742, item, default));
        panel.PanelUuid = Guid.NewGuid().ToString("D");
        Assert.False(await ApiServicev3.TryDeleteUnfundedPurchaseAsync(server, settings, 741, item, default));
        Assert.Equal(0, panel.DeleteCount);
        panel.PanelUuid = item.Uuid;
        Assert.True(await ApiServicev3.TryDeleteUnfundedPurchaseAsync(server, settings, 741, item, default));
        Assert.Equal(1, panel.DeleteCount);
    }


    /// <summary>Builds a sealed order for isolation, receipt and negative-evidence checks without a real account.</summary>
    /// <param name="site">True to bind website funding; false for the local payer.</param>
    /// <param name="result">Single frozen creation result. Only Applied may be billed.</param>
    /// <returns>A detached one-slot order for the test owned bot with a 125-toman unit price.</returns>
    /// <example><code>var sale = TestSealedSale(true);</code></example>
    private static OwnedPurchaseOrder TestSealedSale(bool site, PurchaseItemResult result = PurchaseItemResult.Applied)
    {
        const string orderId = "purchase:demo:123";
        return new OwnedPurchaseOrder
        {
            Id = orderId, BotId = "demo", BuyerId = 741, ChatId = 741, PanelKey = "A", SiteWallet = site,
            ServiceKey = "normal", ServiceName = "demo", PlanKey = "30d", TrafficGb = 10,
            TrafficBytes = 10L << 30, DurationDays = 30, Quantity = 1, UnitToman = 125,
            AcceptedAtUtc = DateTime.UtcNow, SealedAtUtc = DateTime.UtcNow,
            Items = [new OwnedPurchaseItem { OrderId = orderId, Position = 1, Result = result }]
        };
    }

    /// <summary>Exercises the real site receipt store without using live HTTP or authorizing a second wallet.</summary>
    /// <param name="status">Synthetic website receipt: sending is uncertain, applied must be reused, absent is ineligible.</param>
    /// <returns>No local wallet mutation, and only exact applied evidence may unlock delivery.</returns>
    [Theory]
    [InlineData("sending")]
    [InlineData("applied")]
    [InlineData("absent")]
    public async Task Owned_order_site_debit_never_falls_back_to_the_bot_wallet(string status)
    {
        using var databases = new Databases();
        await using var provider = StorefrontProvider(databases);
        await using var scope = provider.CreateAsyncScope();
        var settlement = scope.ServiceProvider.GetRequiredService<SettleOwnedPurchase>();
        var sale = TestSealedSale(true);
        await using var db = databases.Users.CreateDbContext();
        db.Add(sale);
        if (status != "absent")
            db.Add(new SiteWalletDebitOperation
            {
                Id = sale.DebitKey, OwnerTelegramUserId = sale.BuyerId, AmountToman = 125,
                Status = status, BeforeBalance = 500, AfterBalance = 375
            });
        await db.SaveChangesAsync();

        var journal = provider.GetRequiredService<OwnedPurchaseJournal>();
        var slot = Assert.Single(sale.Items);
        Assert.False(await journal.TryClaimAsync(slot, default));
        Assert.False(sale.CanResume("demo", 741, 741, "A", false));
        Assert.False(sale.CanResume("other", 741, 741, "A", true));
        Assert.False(sale.CanResume("demo", 742, 741, "A", true));
        Assert.False(sale.CanResume("demo", 741, 742, "A", true));
        Assert.False(sale.CanResume("demo", 741, 741, "B", true));
        if (status == "sending")
        {
            for (var repeat = 0; repeat < 2; repeat++)
                await Assert.ThrowsAsync<SiteWalletDebitUncertainException>(() => settlement.ExecuteAsync(sale, default));
            Assert.Null(sale.FundedAtUtc);
            Assert.Null(sale.StoppedAtUtc);
        }
        else if (status == "applied")
        {
            var receipt = await settlement.ExecuteAsync(sale, default);
            Assert.Equal(new PurchaseDebit(sale.DebitKey, 741, 500, 375), receipt);
            Assert.Equal(receipt, await settlement.ExecuteAsync(sale, default));
            Assert.NotNull(sale.SettledAtUtc);
            Assert.Single((await Task.WhenAll(journal.TryClaimAsync(slot, default), journal.TryClaimAsync(slot, default))), x => x);
        }
        else
        {
            Assert.Null(await settlement.ExecuteAsync(sale, default));
            Assert.NotNull(sale.StoppedAtUtc);
            await Assert.ThrowsAsync<InvalidOperationException>(() => settlement.ExecuteAsync(sale, default));
        }
        await using var wallet = databases.Credentials.CreateDbContext();
        Assert.False(await wallet.WalletOperations.AnyAsync());
        Assert.False(await db.WalletLedgerEntries.AnyAsync());
    }

    /// <summary>Rejects foreign, missing and inconsistent proofs through the worker's projection-only port.</summary>
    /// <returns>A check that no ledger marker or wallet change follows an invalid receipt.</returns>
    /// <remarks>These inputs protect the independent payment, settlement and delivery milestones after restarts.</remarks>
    [Fact]
    public async Task Owned_order_conflicting_proof_never_releases_delivery()
    {
        using var stores = new Databases();
        await using var provider = StorefrontProvider(stores);
        await using var scope = provider.CreateAsyncScope();
        var projection = scope.ServiceProvider.GetRequiredService<IPurchaseProjection>();
        var sale = TestSealedSale(false);
        await using var db = stores.Users.CreateDbContext();
        db.Add(sale);
        await db.SaveChangesAsync();
        var proof = new PurchaseDebit(sale.DebitKey, sale.BuyerId, 125, 0);
        foreach (var invalid in new PurchaseDebit?[]
        {
            null, proof with { Key = "wrong" }, proof with { BuyerId = 742 }, proof with { AfterToman = 1 }
        })
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                SettleOwnedPurchase.ApplyProofAsync(projection, sale, invalid, default));
        }

        sale.SettledAtUtc = DateTime.UtcNow;
        Assert.Throws<InvalidOperationException>(() => sale.PayableSubtotal());
        Assert.Throws<InvalidOperationException>(() => TestSealedSale(false, PurchaseItemResult.Uncertain).PayableSubtotal());
        Assert.Null((await db.Set<OwnedPurchaseOrder>().AsNoTracking().SingleAsync()).FundedAtUtc);
        Assert.False(await db.WalletLedgerEntries.AnyAsync());
    }

    /// <summary>Refuses missing or contradictory proofs, including gaps followed by a later applied slot.</summary>
    /// <remarks>A malformed order cannot silently change a subtotal already attached to a wallet key.</remarks>
    [Fact]
    public void Owned_order_cannot_charge_a_missing_or_ambiguous_position()
    {
        var sale = TestSealedSale(false, PurchaseItemResult.Uncertain);
        Assert.Equal(0, sale.ProvenSubtotal());
        sale.Items[0].Result = (PurchaseItemResult)99;
        Assert.Throws<InvalidOperationException>(() => sale.ProvenSubtotal());
        sale.Items.Clear();
        Assert.Throws<InvalidOperationException>(() => sale.ProvenSubtotal());
        sale.Items.Add(new OwnedPurchaseItem { OrderId = sale.Id, Position = 2, Result = PurchaseItemResult.Applied });
        Assert.Throws<InvalidOperationException>(() => sale.ProvenSubtotal());
        sale.SealedAtUtc = null;
        Assert.Throws<InvalidOperationException>(() => sale.ProvenSubtotal());
    }

    /// <summary>Builds a fresh production composition over the test pair of SQLite files.</summary>
    /// <param name="databases">Isolated test databases retained between simulated process restarts.</param>
    /// <param name="panelUrl">Required loopback HTTP address of the test XUI server.</param>
    /// <returns>A disposable provider resolving the owned flow without starting polling or using live credentials.</returns>
    /// <example><code>await using var host = OwnedOrderProvider(databases, panel.Url);</code></example>
    private static ServiceProvider OwnedOrderProvider(Databases databases, string panelUrl)
        => StorefrontProvider(databases, panelUrl: panelUrl, configureServices: services =>
        {
            var original = (IConfiguration)services.Last(x => x.ServiceType == typeof(IConfiguration)).ImplementationInstance!;
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddConfiguration(original)
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["XuiApiVersionMode"] = "v3", ["XuiV3SubLinkBaseUrl"] = "https://example.invalid/sub"
                }).Build());
        });
}
