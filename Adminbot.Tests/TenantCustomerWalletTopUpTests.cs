using System.Net;
using System.Text;
using Adminbot.Domain;
using Adminbot.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using Xunit;

public sealed partial class ConcurrencyTests
{
    /// <summary>All live central gateways override debt-mode tenant opt-outs and recover one customer/owner credit after revocation.</summary>
    /// <param name="gateway">One of the five supported central automatic providers.</param>
    /// <param name="providerKey">Stable key used by existing provider wallet receipts.</param>
    /// <returns>A task completing after fake HTTP creation and real two-database recovery checks.</returns>
    [Theory]
    [InlineData(PaymentGateway.HooshPay, "hooshpay")]
    [InlineData(PaymentGateway.Tetraminator, "tetraminator")]
    [InlineData(PaymentGateway.UniquePay, "uniquepay")]
    [InlineData(PaymentGateway.AtlasPay, "atlaspay")]
    [InlineData(PaymentGateway.NowPayments, "nowpayments")]
    public async Task TenantCustomerWallet_Central_charge_origin_and_crash_credit_survive_revocation(PaymentGateway gateway, string providerKey)
    {
        using var databases = new Databases();
        var (wallet, _, _) = await SeedCustomerWalletOrderAsync(databases);
        await wallet.AddEmptyUser(456);
        await using (var db = databases.Users.CreateDbContext())
        {
            db.WalletChargeCampaigns.Add(new WalletChargeCampaign { Enabled = true });
            var store = await db.BotInstances.SingleAsync();
            store.TenantHooshPayEnabled = store.TenantTetraminatorEnabled = store.TenantUniquePayEnabled =
                store.TenantAtlasPayEnabled = store.TenantNowPaymentsEnabled = false;
            await db.SaveChangesAsync();
        }
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["hooshPayApiKey"] = "test-only", ["hooshPayBaseUrl"] = "https://hoosh.example/", ["hooshPayIpnUrl"] = "https://merchant.example/hp",
            ["tetraminatorApiKey"] = "test-only", ["tetraminatorApiBaseUrl"] = "https://tetra.example/", ["tetraminatorCallbackUrl"] = "https://merchant.example/tm",
            ["uniquePayBusinessToken"] = "test-only", ["uniquePayApiBaseUrl"] = "https://unique.example/", ["uniquePayReturnUrl"] = "https://merchant.example/up-return",
            ["uniquePayCallbackUrl"] = "https://merchant.example/up", ["atlasPayApiKey"] = "test-only", ["atlasPayBaseUrl"] = "https://atlas.example/api/v1",
            ["nowPaymentApiKey"] = "test-only", ["nowpaymentIpnUrl"] = "https://merchant.example/np", ["nowpaymentPriceCurrency"] = "usdtbsc",
            ["tetraminatorMinimumAmountToman"] = "10000"
        }).Build();
        var posts = 0;
        var handler = new AtlasHttpHandler(async (_, request, body, _) =>
        {
            Interlocked.Increment(ref posts);
            await using var db = databases.Users.CreateDbContext();
            var count = gateway switch
            {
                PaymentGateway.HooshPay => await db.HooshPayPaymentInfos.CountAsync(x => x.BotId == "tenant-a" && x.WalletOriginBotType == "tenant" && x.WalletOriginTelegramBotId == 789),
                PaymentGateway.Tetraminator => await db.TetraminatorPaymentInfos.CountAsync(x => x.BotId == "tenant-a" && x.WalletOriginBotType == "tenant" && x.WalletOriginTelegramBotId == 789),
                PaymentGateway.UniquePay => await db.UniquePayPaymentInfos.CountAsync(x => x.BotId == "tenant-a" && x.WalletOriginBotType == "tenant" && x.WalletOriginTelegramBotId == 789),
                PaymentGateway.AtlasPay => await db.AtlasPayPaymentInfos.CountAsync(x => x.BotId == "tenant-a" && x.WalletOriginBotType == "tenant" && x.WalletOriginTelegramBotId == 789),
                _ => await db.SwapinoPaymentInfos.CountAsync(x => x.BotId == "tenant-a" && x.WalletOriginBotType == "tenant" && x.WalletOriginTelegramBotId == 789)
            };
            Assert.Equal(1, count);
            var hash = gateway == PaymentGateway.UniquePay ? (await db.UniquePayPaymentInfos.SingleAsync()).HashId : "test";
            return JsonResponse(HttpStatusCode.OK, new JObject {
                ["success"] = true, ["status"] = true, ["code"] = 200, ["hashId"] = hash, ["refId"] = "fixture-ref",
                ["data"] = new JObject { ["uid"] = "fixture-id", ["amount"] = 100000, ["payment_url"] = "https://pay.example/" },
                ["pay_id"] = "fixture-id", ["payment_link"] = "https://pay.example/", ["paymentLink"] = "https://pay.example/",
                ["gateway_link"] = gateway == PaymentGateway.Tetraminator ? "https://gateway.example/invoice/fixture-id" : null,
                ["id"] = 1, ["invoice_url"] = "https://pay.example/", ["price_amount"] = 1, ["price_currency"] = "usdtbsc",
                ["orderId"] = 1, ["trackingCode"] = "fixture-track", ["totalAmountToman"] = 100000,
                ["cardNumberMasked"] = "****", ["cardNumber"] = "6037999999991234",
                ["cardHolderName"] = "Fixture Holder", ["bankName"] = "Fixture Bank",
                ["paymentDeadlineAt"] = "2027-01-01T00:00:00Z", ["customerStartLink"] = "https://t.me/fixture_bot?start=test"
            }.ToString());
        });
        HttpClient Client() => new(handler, disposeHandler: false);
        var availability = new GatewayAvailabilityProbe();
        await availability.SetEnabledAsync(PaymentGateway.Tetraminator, true, availability.Snapshot.Revision);
        await availability.SetEnabledAsync(PaymentGateway.NowPayments, true, availability.Snapshot.Revision);
        var policy = new TenantCustomerWalletPolicy(databases.Users, config.Get<AppConfig>()!, NullLogger<TenantCustomerWalletPolicy>.Instance);
        var workflow = new UserWorkflowStore(databases.Users);
        var charges = new WalletChargeApplicationService(workflow, config.Get<AppConfig>()!, availability, policy,
            TenantWalletFundingAccess(databases, config),
            new HooshPay(config, Client()), new Tetraminator(config, Client()), new UniquePay(config, Client()),
            new AtlasPay(config, Client()), new NowPayments(config, Client(), new TenantWalletQuote()), wallet, new BotRegistry(config));
        var invoice = await charges.CreateTenantAsync("tenant-a", 123, 123, 100000, gateway, default);
        Assert.NotEmpty(invoice.Url); Assert.Equal(1, posts);
        await using (var promises = databases.Users.CreateDbContext())
            Assert.Empty(await promises.WalletChargeBonuses.ToListAsync());
        if (gateway == PaymentGateway.Tetraminator)
        {
            // Both links identify ONE invoice; the actual tenant wallet flow must expose bot then online choices,
            // without affecting the recovery/credit assertions below.
            Assert.Equal("https://pay.example/", invoice.Url);
            Assert.NotNull(invoice.TetraminatorLinks);
            Assert.Equal("https://pay.example/", invoice.TetraminatorLinks.PaymentLink);
            Assert.Equal("https://gateway.example/invoice/fixture-id", invoice.TetraminatorLinks.GatewayLink);
            await using var linksDb = databases.Users.CreateDbContext();
            Assert.Equal(invoice.Url, (await linksDb.TetraminatorPaymentInfos.AsNoTracking().SingleAsync()).PaymentLink);
            Assert.Equal(invoice.TetraminatorLinks.GatewayLink, (await linksDb.TetraminatorPaymentInfos.AsNoTracking().SingleAsync()).GatewayLink);
        }
        if (gateway == PaymentGateway.AtlasPay)
        {
            Assert.NotNull(invoice.DirectPayment);
            Assert.Equal("6037999999991234", invoice.DirectPayment!.CardNumber);
            Assert.Equal("Fixture Holder", invoice.DirectPayment.CardHolderName);
            Assert.Equal("Fixture Bank", invoice.DirectPayment.BankName);
            Assert.Equal(100000, invoice.DirectPayment.TotalAmountToman);
        }
        else
        {
            Assert.Null(invoice.DirectPayment);
        }
        await using (var db = databases.Users.CreateDbContext())
        { var store = await db.BotInstances.SingleAsync(); TenantCustomerWalletPolicy.Revoke(store); await db.SaveChangesAsync(); }
        await Assert.ThrowsAsync<InvalidOperationException>(() => charges.CreateTenantAsync("tenant-a", 123, 123, 100000, gateway, default));
        // The provider's committed credit receipt is authoritative even if users.db did not yet record settlement.
        var key = $"payment:{providerKey}:1:credit";
        await wallet.MutateWalletAsync(123, 100000, key, botId: "tenant-a");
        await using (var db = databases.Credentials.CreateDbContext())
            await db.WalletOperations.ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAtUtc, DateTime.UtcNow.AddMinutes(-2)));
        var ledger = new WalletLedgerService(databases.Users, wallet);
        var mirror = new TenantWalletOwnerTopUpMirrorService(
            wallet, ledger, databases.Users, NullLogger<TenantWalletOwnerTopUpMirrorService>.Instance);
        var recovery = new WalletOperationReconciliationService(
            databases.Credentials, databases.Users, ledger, mirror,
            NullLogger<WalletOperationReconciliationService>.Instance);
        await recovery.ReconcileAsync(); await recovery.ReconcileAsync();
        Assert.Equal(600000, await wallet.GetAccountBalance(123));
        Assert.Equal(100000, await wallet.GetAccountBalance(456));
        await using var verify = databases.Users.CreateDbContext();
        var entry = await verify.WalletLedgerEntries.SingleAsync(x => x.IdempotencyKey == key);
        Assert.Equal("tenant", entry.BotType); Assert.Equal("tenant-a", entry.BotId); Assert.Equal(providerKey, entry.Provider);
        var mirrorKey = $"tenant-wallet-topup:{providerKey}:1:owner-credit";
        var mirrorEntry = await verify.WalletLedgerEntries.SingleAsync(x => x.IdempotencyKey == mirrorKey);
        Assert.Equal(WalletLedgerReasons.TenantWalletTopUpMirror, mirrorEntry.Reason);
        Assert.Equal(456, mirrorEntry.TelegramUserId); Assert.Equal(123, mirrorEntry.CounterpartyTelegramUserId);
        var notificationKey = $"tenant-wallet:{providerKey}:1";
        var notification = await verify.PaymentSettlementNotifications
            .SingleAsync(x => x.NotificationKey == notificationKey);
        Assert.Equal(notificationKey, notification.NotificationKey);
        Assert.Equal("tenant-a", notification.BotId); Assert.Equal(BotInstanceTypes.Tenant, notification.WalletOriginBotType);
        Assert.Equal(789, notification.WalletOriginTelegramBotId); Assert.Equal(123, notification.TelegramUserId);
        Assert.Equal(123, notification.ChatId); Assert.Equal(1, posts);
    }

    /// <summary>An explicit AtlasPay rejection is final and preserves its safe reason.</summary>
    /// <returns>Completes when exactly one failed invoice attempt is visible after reopening the database.</returns>
    [Fact]
    public async Task TenantCustomerWallet_AtlasPay_400_persists_provider_reason_without_retry()
    {
        using var databases = new Databases();
        var (wallet, _, _) = await SeedCustomerWalletOrderAsync(databases);
        await wallet.AddEmptyUser(456);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["atlasPayApiKey"] = "test-only",
            ["atlasPayBaseUrl"] = "https://atlas.example/api/v1"
        }).Build();
        var posts = 0;
        var handler = new AtlasHttpHandler((_, _, _, _) =>
        {
            Interlocked.Increment(ref posts);
            return Task.FromResult(JsonResponse(HttpStatusCode.BadRequest, "{\"error\":\"fixture invalid amount\"}"));
        });
        var charges = TestWalletCharges(databases, config, handler);

        var ex = await Assert.ThrowsAsync<AtlasPayApiException>(() =>
            charges.CreateTenantAsync("tenant-a", 123, 123, 50_000, PaymentGateway.AtlasPay, default));

        Assert.Equal(1, posts);
        Assert.Equal(400, ex.StatusCode);
        Assert.Equal("fixture invalid amount", AtlasPay.SafeProviderErrorMessage(ex));
        await using var db = databases.Users.CreateDbContext();
        var payment = await db.AtlasPayPaymentInfos.SingleAsync();
        Assert.Equal(AtlasPayCreationStates.Failed, payment.CreationState);
        Assert.Equal("400", payment.CreationErrorCode);
        Assert.Equal("400", payment.ErrorCode);
        Assert.Contains("fixture invalid amount", payment.ErrorMessage);
    }

    /// <summary>Tenant customer top-ups must persist the same one-POST classification as owned and order checkout.</summary>
    /// <param name="status">Synthetic HTTP response, either an explicit rejection or an ambiguous gateway outage.</param>
    /// <param name="rejected">Whether the reservation is closed rather than eligible for read-only inquiry.</param>
    /// <returns>Completes after reopening the persisted attempt and verifying no balance, outbox or order was created by the failed request.</returns>
    /// <remarks>A later UI failure cannot convert a successful invoice to an ambiguous attempt or clear a provider link.</remarks>
    [Theory]
    [InlineData(HttpStatusCode.BadRequest, true)]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    public async Task TenantCustomerWallet_UniquePay_failure_records_one_post_without_losing_its_inquiry_key(
        HttpStatusCode status, bool rejected)
    {
        using var databases = new Databases();
        var (wallet, _, _) = await SeedCustomerWalletOrderAsync(databases);
        await wallet.AddEmptyUser(456);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["uniquePayBusinessToken"] = "test-only", ["uniquePayApiBaseUrl"] = "https://unique.example/",
            ["uniquePayReturnUrl"] = "https://merchant.example/return", ["uniquePayCallbackUrl"] = "https://merchant.example/callback"
        }).Build();
        var posts = 0;
        var handler = new AtlasHttpHandler((_, _, _, _) =>
        {
            Interlocked.Increment(ref posts);
            return Task.FromResult(JsonResponse(status, "opaque-provider-body"));
        });
        var charges = TestWalletCharges(databases, config, handler);
        await Assert.ThrowsAsync<UniquePayApiException>(() =>
            charges.CreateTenantAsync("tenant-a", 123, 123, 100_000, PaymentGateway.UniquePay, default));

        await using var db = databases.Users.CreateDbContext();
        var payment = await db.UniquePayPaymentInfos.AsNoTracking().SingleAsync();
        Assert.Equal(1, posts);
        Assert.Equal(1, payment.CreationAttemptCount);
        Assert.False(string.IsNullOrWhiteSpace(payment.HashId));
        Assert.Equal(rejected ? UniquePayCreationStates.Failed : UniquePayCreationStates.Ambiguous, payment.CreationState);
        Assert.Equal(rejected ? UniquePayStatuses.Failed : UniquePayStatuses.Pending, payment.PaymentStatus);
        Assert.Equal(!rejected, payment.NextInquiryAtUtc.HasValue);
        Assert.DoesNotContain("opaque-provider-body", payment.ErrorMessage);
        Assert.False(payment.IsAddedToBalance);
        Assert.Null(payment.TenantBotOrderId);
        Assert.Empty(await db.PaymentSettlementNotifications.ToListAsync());
        Assert.Equal(500_000, await wallet.GetAccountBalance(123));
        Assert.Equal(0, await wallet.GetAccountBalance(456));

        // Detached synthetic success simulates a read-only inquiry resolving a prior timeout.
        if (!rejected)
        {
            payment.Apply(new UniquePayCreateInvoiceResponse { RefIdValue = "test", PaymentLink = "https://invoice.example/1" });
            Assert.Throws<InvalidOperationException>(() => payment.RecordCreateException(new TimeoutException(), 60, DateTime.UtcNow));
            Assert.Equal(UniquePayCreationStates.Created, payment.CreationState);
        }
    }

    /// <summary>Wires both tenant wallet failure scenarios to the real gateway adapters and an in-memory transport.</summary>
    /// <param name="databases">Isolated pair of SQLite stores seeded with one customer and storefront.</param>
    /// <param name="config">Only synthetic URLs and settings for the provider under test.</param>
    /// <param name="handler">Required fake HTTP handler that counts calls without network access.</param>
    /// <returns>A charge coordinator whose persistence is scoped to this test and whose provider calls cannot leave the process.</returns>
    /// <example><code>var charges = TestWalletCharges(databases, config, handler);</code></example>
    private static WalletChargeApplicationService TestWalletCharges(Databases databases, IConfiguration config, HttpMessageHandler handler)
    {
        HttpClient Client() => new(handler, disposeHandler: false);
        var availability = new GatewayAvailabilityProbe();
        var policy = new TenantCustomerWalletPolicy(
            databases.Users,
            config.Get<AppConfig>()!,
            NullLogger<TenantCustomerWalletPolicy>.Instance);
        return new WalletChargeApplicationService(
            new UserWorkflowStore(databases.Users),
            config.Get<AppConfig>()!,
            availability,
            policy,
            TenantWalletFundingAccess(databases, config),
            new HooshPay(config, Client()),
            new Tetraminator(config, Client()),
            new UniquePay(config, Client()),
            new AtlasPay(config, Client()),
            new NowPayments(config, Client(), new TenantWalletQuote()));
    }

    /// <summary>A temporary customer credit must not implicitly fund a tenant owner on restart.</summary>
    /// <returns>Completes after restart repair, durable official confirmation and two callbacks result in one credit per distinct wallet.</returns>
    /// <remarks>The first recovery sees only an administrator exception. The second simulates interruption after official confirmation but before its mirror.</remarks>
    [Fact]
    public async Task TenantCustomerWallet_HooshPay_provisional_credit_mirrors_owner_only_after_official_confirmation()
    {
        using var databases = new Databases();
        var configuration = AtlasTenantConfiguration(databases, "http://127.0.0.1:1");
        await using var provider = AtlasTenantProvider(
            databases, configuration, new AtlasPay(configuration), out _, out _);
        var wallet = provider.GetRequiredService<CredentialsStore>();
        await SeedCustomerWalletOrderAsync(databases);
        await wallet.AddEmptyUser(456);

        var payment = HooshPayPaymentInfo.CreateWalletCharge(
            123, 100_000, "https://merchant.example/hp", "https://merchant.example/return", 123);
        payment.BotId = "tenant-a";
        payment.BotUsername = "wallet_test";
        payment.WalletOriginBotType = BotInstanceTypes.Tenant;
        payment.WalletOriginTelegramBotId = 789;
        payment.TenantOwnerTelegramUserId = 456;
        payment.PaymentStatus = HooshPayStatuses.Pending;
        await using (var db = databases.Users.CreateDbContext())
        {
            db.HooshPayPaymentInfos.Add(payment);
            await db.SaveChangesAsync();
        }

        await using (var scope = provider.CreateAsyncScope())
        {
            var settlement = scope.ServiceProvider.GetRequiredService<HooshPaySettlementService>();
            var provisional = await settlement.ApplyProvisionalWalletPaymentAsync(payment, 999, 123);
            Assert.Equal(NowPaymentsSettlementStatus.Applied, provisional.Status);
        }
        Assert.Equal(600_000, await wallet.GetAccountBalance(123));
        Assert.Equal(0, await wallet.GetAccountBalance(456));

        var principalKey = $"payment:hooshpay:{payment.Id}:credit";
        await using (var db = databases.Credentials.CreateDbContext())
            await db.WalletOperations.Where(x => x.OperationKey == principalKey)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.CreatedAtUtc, DateTime.UtcNow.AddHours(-1)));
        await using var recoveryScope = provider.CreateAsyncScope();
        using var recovery = new WalletOperationReconciliationService(databases.Credentials, databases.Users,
            recoveryScope.ServiceProvider.GetRequiredService<WalletLedgerService>(),
            recoveryScope.ServiceProvider.GetRequiredService<TenantWalletOwnerTopUpMirrorService>(),
            NullLogger<WalletOperationReconciliationService>.Instance);
        await recovery.ReconcileAsync();
        Assert.Equal(0, await wallet.GetAccountBalance(456));
        Assert.Null((await wallet.GetWalletOperationAsync(principalKey)).ReconciledAtUtc);

        HooshPayPaymentInfo official;
        await using (var db = databases.Users.CreateDbContext())
        {
            official = await db.HooshPayPaymentInfos.SingleAsync(x => x.Id == payment.Id);
            Assert.True(official.IsProvisionallyApproved);
            official.PaymentStatus = HooshPayStatuses.Paid;
            await db.SaveChangesAsync();
        }

        await using (var scope = provider.CreateAsyncScope())
        {
            var settlement = scope.ServiceProvider.GetRequiredService<HooshPaySettlementService>();
            Assert.True(await settlement.RecordProviderConfirmationAfterProvisionalAsync(official, "fixture-official"));
            // No foreground mirror ran between official confirmation and this recovery scan.
            await recovery.ReconcileAsync();
            Assert.Equal(100_000, await wallet.GetAccountBalance(456));
            Assert.NotNull((await wallet.GetWalletOperationAsync(principalKey)).ReconciledAtUtc);
            Assert.Equal(NowPaymentsSettlementStatus.AlreadyAdded,
                (await settlement.ApplyFinishedPaymentAsync(official, "fixture-official")).Status);
            Assert.Equal(NowPaymentsSettlementStatus.AlreadyAdded,
                (await settlement.ApplyFinishedPaymentAsync(official, "fixture-replay")).Status);
        }

        Assert.Equal(600_000, await wallet.GetAccountBalance(123));
        Assert.Equal(100_000, await wallet.GetAccountBalance(456));
        await using var credentials = databases.Credentials.CreateDbContext();
        var mirrorKey = $"tenant-wallet-topup:hooshpay:{payment.Id}:owner-credit";
        Assert.Equal(1, await credentials.WalletOperations.CountAsync(x => x.OperationKey == mirrorKey));
        await using var users = databases.Users.CreateDbContext();
        Assert.Equal(1, await users.WalletLedgerEntries.CountAsync(x =>
            x.IdempotencyKey == mirrorKey && x.Reason == WalletLedgerReasons.TenantWalletTopUpMirror));
    }

    /// <summary>Actual personal-card receipt evidence stays approvable in owner debt, crediting only the customer once without creating an account.</summary>
    /// <returns>A task completing after two production approvals and captured Telegram delivery with real SQLite financial checks.</returns>
    /// <remarks>Checks the first delivered confirmation and financial replay invariants without changing the existing personal-card notification replay behavior.</remarks>
    [Fact]
    public async Task TenantCustomerWallet_Personal_card_approval_credits_only_customer_once()
    {
        using var databases = new Databases();
        var configuration = AtlasTenantConfiguration(databases, "http://127.0.0.1:1");
        await using var provider = AtlasTenantProvider(
            databases, configuration, new AtlasPay(configuration), out var registry, out var clients);
        var wallet = provider.GetRequiredService<CredentialsStore>();
        await wallet.AddEmptyUser(123);
        await wallet.MutateWalletAsync(123, 10_000, "fixture:card-customer");
        await wallet.AddEmptyUser(456);
        await wallet.MutateWalletAsync(456, 70_000, "fixture:card-owner");

        var store = new BotInstance
        {
            Id = "tenant-card-wallet",
            Username = "tenant_card_wallet",
            Token = "789:" + new string('a', 35),
            Type = BotInstanceTypes.Tenant,
            Enabled = true,
            OwnerTelegramUserId = 456,
            TelegramBotId = 789,
            TenantStoreNumber = 1,
            TenantCardPaymentEnabled = true,
            TenantCardNumber = "6037991234567890",
            TenantCardHolderName = "Fixture Owner",
            CreatedAtUtc = DateTime.UtcNow
        };

        int receiptId;
        int orderId;
        await using (var db = databases.Users.CreateDbContext())
        {
            db.BotInstances.Add(store);
            var order = new TenantBotOrder
            {
                OrderId = "wallet-card-topup-1",
                TenantBotId = store.Id,
                TenantBotUsername = store.Username,
                OwnerTelegramUserId = 456,
                CustomerTelegramUserId = 123,
                CustomerChatId = 123,
                OrderKind = TenantBotOrderKinds.WalletCharge,
                AccountCount = 0,
                SalePriceToman = 100_000,
                BaseCostToman = 0,
                ProfitToman = 0,
                PaymentProvider = "tenant_card",
                PaymentStatus = TenantBotOrderStatuses.ReceiptSubmitted,
                CreatedAtUtc = DateTime.UtcNow
            };
            db.TenantBotOrders.Add(order);
            await db.SaveChangesAsync();
            var receipt = new TenantManualPaymentReceipt
            {
                TenantBotOrderId = order.Id,
                OrderId = order.OrderId,
                TenantBotId = order.TenantBotId,
                TenantBotUsername = order.TenantBotUsername,
                OwnerTelegramUserId = 456,
                CustomerTelegramUserId = 123,
                CustomerChatId = 123,
                PhotoFileId = "fixture-photo",
                AmountToman = 100_000,
                Status = TenantManualPaymentReceiptStatuses.Pending,
                CreatedAtUtc = DateTime.UtcNow
            };
            db.TenantManualPaymentReceipts.Add(receipt);
            await db.SaveChangesAsync();
            order.ManualReceiptId = receipt.Id;
            await db.SaveChangesAsync();
            receiptId = receipt.Id;
            orderId = order.Id;
        }
        registry.Upsert(store);
        await wallet.MutateWalletAsync(456, -140_000, "fixture:card-owner-existing-receipt-debt");

        await using var scope = provider.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<TenantBotService>();
        await service.APPROVEMANUALRECEIPTASYNC(receiptId, 456, default);

        var text = Assert.Single(clients[store.Id].Texts);
        AssertCombinedWalletChargeNotice(text);
        await service.APPROVEMANUALRECEIPTASYNC(receiptId, 456, default);
        Assert.Equal(110_000, await wallet.GetAccountBalance(123));
        Assert.Equal(-70_000, await wallet.GetAccountBalance(456));

        await using (var credentials = databases.Credentials.CreateDbContext())
        {
            var key = $"tenant-card-wallet-charge:{orderId}:credit";
            Assert.Equal(1, await credentials.WalletOperations.CountAsync(x => x.OperationKey == key));
            var credit = await credentials.WalletOperations.SingleAsync(x => x.OperationKey == key);
            Assert.Equal(100_000, credit.AmountToman);
            Assert.Equal(123, credit.TelegramUserId);
            Assert.Contains(credit.AfterBalance.ToString("N0", System.Globalization.CultureInfo.CurrentCulture), text);
        }
        await using (var verify = databases.Users.CreateDbContext())
        {
            var key = $"tenant-card-wallet-charge:{orderId}:credit";
            Assert.Equal(1, await verify.WalletLedgerEntries.CountAsync(x => x.IdempotencyKey == key));
            var entry = await verify.WalletLedgerEntries.SingleAsync(x => x.IdempotencyKey == key);
            Assert.Equal(WalletLedgerReasons.WalletCharge, entry.Reason);
            Assert.Equal("tenant_card", entry.Provider);
            Assert.Equal(123, entry.TelegramUserId);
            Assert.Equal(456, entry.OwnerTelegramUserId);
            Assert.Empty(await verify.TenantBotLedgerEntries.Where(x => x.TenantBotOrderId == orderId).ToListAsync());
            Assert.False(await verify.WalletLedgerEntries.AnyAsync(x =>
                x.ReferenceId == orderId.ToString() && x.Reason == WalletLedgerReasons.TenantWalletTopUpMirror));
            var order = await verify.TenantBotOrders.SingleAsync(x => x.Id == orderId);
            Assert.True(order.IsFulfilled);
            Assert.False(order.IsOwnerCredited);
            Assert.Equal(0, order.OwnerWalletDelta);
            Assert.Empty(await verify.XuiV3CreationOperations.ToListAsync());
            Assert.Empty(await verify.XuiV3RenewalOperations.ToListAsync());
        }
    }

    /// <summary>All five persisted tenant wallet-charge transports freshly recheck owner recovery before their first provider POST.</summary>
    /// <param name="gateway">Provider selected while underfunding overrode its saved storefront opt-out.</param>
    /// <returns>A task after funded-mode admission rejection proves no external request or financial mutation occurred.</returns>
    /// <remarks>Staging durable intent or passing a prior menu snapshot never bypasses the current saved preference after recovery.</remarks>
    [Theory]
    [InlineData(PaymentGateway.HooshPay)]
    [InlineData(PaymentGateway.Tetraminator)]
    [InlineData(PaymentGateway.UniquePay)]
    [InlineData(PaymentGateway.AtlasPay)]
    [InlineData(PaymentGateway.NowPayments)]
    public async Task TenantCustomerWallet_First_provider_POST_rechecks_funding_after_recovery(PaymentGateway gateway)
    {
        using var databases = new Databases();
        var (wallet, _, _) = await SeedCustomerWalletOrderAsync(databases);
        await wallet.AddEmptyUser(456);
        await wallet.MutateWalletAsync(456, -1, "wallet-menu-owner-debt");
        await using (var db = databases.Users.CreateDbContext())
        {
            var store = await db.BotInstances.SingleAsync();
            store.TenantHooshPayEnabled = store.TenantTetraminatorEnabled = store.TenantUniquePayEnabled =
                store.TenantAtlasPayEnabled = store.TenantNowPaymentsEnabled = false;
            await db.SaveChangesAsync();
        }
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["tetraminatorMinimumAmountToman"] = "10000" }).Build();
        var posts = 0;
        var handler = new AtlasHttpHandler((_, _, _, _) =>
        {
            Interlocked.Increment(ref posts);
            return Task.FromResult(JsonResponse(HttpStatusCode.InternalServerError, "{}"));
        });
        HttpClient Client() => new(handler, disposeHandler: false);
        var availability = new GatewayAvailabilityProbe();
        await availability.SetEnabledAsync(gateway, true, availability.Snapshot.Revision);
        var access = TenantWalletFundingAccess(databases, configuration);
        var workflow = new UserWorkflowStore(databases.Users);
        var charges = new WalletChargeApplicationService(workflow, configuration.Get<AppConfig>()!, availability,
            new TenantCustomerWalletPolicy(databases.Users, configuration.Get<AppConfig>()!, NullLogger<TenantCustomerWalletPolicy>.Instance),
            access, new HooshPay(configuration, Client()), new Tetraminator(configuration, Client()),
            new UniquePay(configuration, Client()), new AtlasPay(configuration, Client()),
            new NowPayments(configuration, Client(), new TenantWalletQuote()));
        await using (var db = databases.Users.CreateDbContext())
            Assert.True(charges.IsAvailable(gateway, await db.BotInstances.SingleAsync(),
                await access.EvaluateFundingSnapshotAsync(456, default)));
        Func<Task> create;
        switch (gateway)
        {
            case PaymentGateway.HooshPay:
            {
                var payment = HooshPayPaymentInfo.CreateWalletCharge(123, 100000, "https://merchant.example/hp", "https://merchant.example/return", 123);
                payment.BotId = "tenant-a"; payment.WalletOriginBotType = BotInstanceTypes.Tenant;
                workflow.Add(payment); create = () => charges.CreateHooshPayAsync(payment, default); break;
            }
            case PaymentGateway.Tetraminator:
            {
                var payment = TetraminatorPaymentInfo.CreateWalletCharge(123, 100000, "https://merchant.example/tm", 123);
                payment.BotId = "tenant-a"; payment.WalletOriginBotType = BotInstanceTypes.Tenant;
                workflow.Add(payment); create = () => charges.CreateTetraminatorAsync(payment, default); break;
            }
            case PaymentGateway.UniquePay:
            {
                var payment = UniquePayPaymentInfo.CreateWalletCharge(123, 123, 100000, 12);
                payment.BotId = "tenant-a"; payment.WalletOriginBotType = BotInstanceTypes.Tenant;
                workflow.Add(payment); create = () => charges.CreateUniquePayAsync(payment, "https://merchant.example/return", "https://merchant.example/up", default); break;
            }
            case PaymentGateway.AtlasPay:
            {
                var payment = AtlasPayPaymentInfo.CreateWalletCharge(123, 123, 100000);
                payment.BotId = "tenant-a"; payment.WalletOriginBotType = BotInstanceTypes.Tenant;
                payment.BeginCreationAttempt(DateTime.UtcNow);
                workflow.Add(payment); create = () => charges.CreateAtlasPayAsync(payment, default); break;
            }
            default:
            {
                var payment = SwapinoPaymentInfo.CreateCryptoCharge(123, 100000, "https://merchant.example/np", 123);
                payment.BotId = "tenant-a"; payment.WalletOriginBotType = BotInstanceTypes.Tenant;
                workflow.Add(payment); create = () => charges.CreateNowPaymentsAsync(payment, "usdtbsc", "https://merchant.example/return", "https://merchant.example/cancel", default); break;
            }
        }
        await workflow.SaveAsync();
        await wallet.MutateWalletAsync(456, 2, "wallet-post-owner-recovery");
        await Assert.ThrowsAsync<InvalidOperationException>(create);
        Assert.Equal(0, posts);
        Assert.Equal(1, await wallet.GetAccountBalance(456));
        Assert.Equal(500000, await wallet.GetAccountBalance(123));
    }

    /// <summary>Builds the production read-only owner evaluator for isolated wallet-charge fixtures.</summary>
    /// <param name="databases">Disposable users/credentials SQLite factories, never production paths.</param>
    /// <param name="configuration">Fixture provider configuration; site-wallet access stays disabled unless explicitly configured.</param>
    /// <returns>A fresh owner evaluator using the existing OR rule without wallet mutations.</returns>
    /// <remarks>Missing owners fail closed. Underfunded existing owners use live central gateways irrespective of tenant preferences.</remarks>
    /// <example><code>var access = TenantWalletFundingAccess(databases, configuration);</code></example>
    private static TenantAccessService TenantWalletFundingAccess(Databases databases, IConfiguration configuration)
    {
        var credentials = new CredentialsStore(databases.Credentials);
        var site = new GozargahSiteSyncService(databases.Users, credentials,
            new GozargahSiteApiClient(configuration, NullLogger<GozargahSiteApiClient>.Instance),
            configuration, NullLogger<GozargahSiteSyncService>.Instance);
        return new TenantAccessService(databases.Users, credentials, site, configuration, NullLogger<TenantAccessService>.Instance);
    }

    /// <summary>Supplies a deterministic canonical IRT exchange rate without contacting a live pricing service.</summary>
    private sealed class TenantWalletQuote : IDollarPriceQuoteProvider
    {
        /// <summary>Returns one fixed canonical quote for the fake central crypto gateway.</summary>
        /// <param name="cancellationToken">Unused because no external work is performed.</param>
        /// <returns>A non-secret test rate of 100,000 toman per USDT.</returns>
        public Task<DollarPriceQuote> NobitexUSDTIRTQuote(CancellationToken cancellationToken = default)
            => Task.FromResult(new DollarPriceQuote { Price = 100000, NormalizedUnit = "IRT", Source = "fixture" });
    }
}
