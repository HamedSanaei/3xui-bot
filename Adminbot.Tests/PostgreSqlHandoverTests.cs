using System.Text.RegularExpressions;
using Adminbot.Domain;
using Adminbot.Domain.Logging;
using Adminbot.Domain.Orders;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

/// <summary>Exercises the real SQLite boundaries on either side of the optional offline PostgreSQL rehearsal.</summary>
public sealed partial class ConcurrencyTests
{
    /// <summary>Global synthetic Telegram id outside Int32; never addresses a Telegram client.</summary>
    private const long LabBuyer = 4_200_000_123;

    /// <summary>Business key of the synthetic paid wallet charge; the outbox is not its financial receipt.</summary>
    private const string LabCredit = "payment:uniquepay:77";

    /// <summary>Signed debit committed only by the isolated PostgreSQL writer during the experiment.</summary>
    private const string LabDebit = "purchase:pg-new:debit";

    /// <summary>Three independent files, including the operational log outbox that is not managed by EF.</summary>
    private static readonly string[] LabFiles = ["users.db", "credentials.db", "telegram-log-outbox.db"];

    /// <summary>Proves migrations, receipt replay and interrupted work survive a real file handover.</summary>
    /// <returns>Completes after replay has been verified against disposable databases; no handlers start.</returns>
    /// <remarks>
    /// Normal test runs exercise a SQLite round trip. The optional runner passes a single-use directory name
    /// under the test assembly, never an operator database path. A return run must recover the additional debit.
    /// </remarks>
    [Fact]
    public async Task PostgreSql_handover_preserves_synthetic_receipts_and_claims()
    {
        using var source = new Databases(initialize: false);
        var command = Environment.GetEnvironmentVariable("ADMINBOT_PG_HANDOVER");
        var returning = command?.StartsWith("return:", StringComparison.Ordinal) == true;
        var snapshot = source.DirectoryPath;
        if (command != null)
        {
            var match = Regex.Match(command, @"\A(seed|return):(handover-[a-z0-9_]{8})\z");
            Assert.True(match.Success);
            var root = Path.Combine(AppContext.BaseDirectory, match.Groups[2].Value);
            Assert.True(Directory.Exists(root));
            Assert.False(File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint));
            snapshot = Path.Combine(root, returning ? "restored" : "source");
            if (returning)
            {
                Assert.True(Directory.Exists(snapshot));
                Assert.False(File.GetAttributes(snapshot).HasFlag(FileAttributes.ReparsePoint));
            }
            else
            {
                Assert.Empty(Directory.EnumerateFileSystemEntries(root));
                Directory.CreateDirectory(snapshot);
            }
        }

        if (!returning)
        {
            await SeedHandoverAsync(source);
            if (command != null)
                CopyLabFiles(source.DirectoryPath, snapshot);
        }

        // Do not open the frozen image for writing, even to replay the same signed business key.
        using var replica = new Databases(initialize: false);
        CopyLabFiles(snapshot, replica.DirectoryPath);
        var wallet = new CredentialsStore(replica.Credentials);
        Assert.Equal(900_000, (await wallet.MutateWalletAsync(LabBuyer, 900_000, LabCredit, botId: "a")).AfterBalance);
        if (returning)
        {
            var debit = await wallet.MutateWalletAsync(LabBuyer, -25_000, LabDebit, botId: "a");
            Assert.Equal((900_000L, 875_000L), (debit.BeforeBalance, debit.AfterBalance));
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => wallet.MutateWalletAsync(LabBuyer, -25_001, LabDebit, botId: "a"));
        }

        Assert.Equal(returning ? 875_000 : 900_000, await wallet.GetAccountBalance(LabBuyer));
        await using var auth = replica.Credentials.CreateDbContext();
        await using var db = replica.Users.CreateDbContext();
        Assert.Empty(await auth.Database.GetPendingMigrationsAsync());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(returning ? 2 : 1, await auth.WalletOperations.CountAsync());
        Assert.Equal(returning ? 2 : 1, await db.WalletLedgerEntries.CountAsync());
        if (returning)
            Assert.Equal(176, (await db.WalletLedgerEntries.SingleAsync(x => x.IdempotencyKey == LabDebit)).Id);
        var owned = await db.Set<OwnedPurchaseOrder>().Include(x => x.Items).SingleAsync();
        Assert.Equal(LabDebit, owned.DebitKey);
        Assert.Equal(25_000, owned.ProvenSubtotal());
        Assert.Equal(returning, owned.FundedAtUtc.HasValue);
        Assert.Equal(2, await db.BotUserStates.CountAsync(x => x.TelegramUserId == LabBuyer));
        var order = await db.TenantBotOrders.SingleAsync();
        var tenant = await db.BotInstances.SingleAsync(x => x.Id == order.TenantBotId);
        Assert.Equal((BotInstanceTypes.Tenant, order.OwnerTelegramUserId),
            (tenant.Type, tenant.OwnerTelegramUserId.GetValueOrDefault()));
        var payment = await db.UniquePayPaymentInfos.SingleAsync(x => x.Id == order.UniquePayPaymentInfoId);
        Assert.Equal((order.Id, order.TenantBotId, UniquePayCreationStates.Ambiguous),
            (payment.TenantBotOrderId.GetValueOrDefault(), payment.BotId, payment.CreationState));
        Assert.False(order.IsFulfilled);
        Assert.Equal(XuiV3RenewalOperationStatuses.ManualReview, (await db.XuiV3RenewalOperations.SingleAsync()).Status);
        Assert.Equal(PaymentSettlementNotificationStatuses.Pending, (await db.PaymentSettlementNotifications.SingleAsync()).Status);
        Assert.Equal(2, await db.TelegramUpdateInbox.CountAsync());
    }

    /// <summary>Produces synthetic rows through the same migrations, journal and queue code as the host.</summary>
    /// <param name="stores">Required newly created test-only files; not configured application paths.</param>
    /// <returns>Completes with a linked pending tenant order, a settled credit and open delivery leases.</returns>
    /// <remarks>The buyer shares a global wallet across bots a and b, not a conversation or an order.</remarks>
    /// <example><code>await SeedHandoverAsync(stores);</code></example>
    private static async Task SeedHandoverAsync(Databases stores)
    {
        const long owner = 6_100_000_123;
        const string target = "11111111-2222-3333-4444-555555555555";
        const string sample = "رسید آزمایشی 🧾\n'quoted'\t\\N";
        var now = DateTime.UtcNow;
        await using (var auth = stores.Credentials.CreateDbContext())
            await auth.Database.MigrateAsync();
        await using (var db = stores.Users.CreateDbContext())
        {
            await db.Database.MigrateAsync();
            db.BotInstances.AddRange(
                new BotInstance { Id = "a", Username = "lab_a", Type = BotInstanceTypes.Owned, Enabled = false },
                new BotInstance
                {
                    Id = "b", Username = "lab_b", Type = BotInstanceTypes.Tenant,
                    OwnerTelegramUserId = owner, TenantStoreNumber = 1, Enabled = false
                });
            db.Add(new OwnedPurchaseOrder
            {
                Id = "pg-new", BotId = "a", BuyerId = LabBuyer, ChatId = LabBuyer, PanelKey = "lab",
                ServiceKey = "normal", ServiceName = "synthetic", PlanKey = "m1", TrafficGb = 10,
                TrafficBytes = 10L << 30, DurationDays = 30, Quantity = 2, UnitToman = 25_000,
                AcceptedAtUtc = now, SealedAtUtc = now,
                Items =
                [
                    new() { OrderId = "pg-new", Position = 1, Result = PurchaseItemResult.Applied },
                    new() { OrderId = "pg-new", Position = 2, Result = PurchaseItemResult.Rejected }
                ]
            });
            db.BotUserStates.AddRange(
                new BotUserState { BotId = "a", TelegramUserId = LabBuyer, Flow = "xui-v3-renew", LastStep = "renew-account" },
                new BotUserState { BotId = "b", TelegramUserId = LabBuyer, SelectedCountry = "normal" });
            var paid = UniquePayPaymentInfo.CreateWalletCharge(LabBuyer, LabBuyer, 900_000, 12m);
            paid.Id = 77;
            paid.BotId = "a";
            paid.BotUsername = "lab_a";
            paid.RefId = "synthetic-paid";
            paid.IsProviderVerified = paid.IsAddedToBalance = true;
            paid.CreationState = UniquePayCreationStates.Created;
            paid.PaymentStatus = UniquePayStatuses.Paid;
            paid.SettlementState = UniquePaySettlementStates.Settled;
            paid.NextInquiryAtUtc = null;
            paid.SettledAtUtc = paid.PaidAtUtc = paid.CreationResolvedAtUtc = now;
            var pending = UniquePayPaymentInfo.CreateWalletCharge(LabBuyer, LabBuyer, 90_000, 12m);
            pending.Id = 78;
            pending.BotId = "b";
            pending.BotUsername = "lab_b";
            pending.PaymentPurpose = TenantBotPaymentPurposes.TenantOrder;
            pending.TenantBotOrderId = 151;
            pending.TenantOwnerTelegramUserId = owner;
            pending.CreationState = UniquePayCreationStates.Ambiguous;
            db.UniquePayPaymentInfos.AddRange(paid, pending);
            db.PaymentSettlementNotifications.Add(PaymentSettlementNotification.CreateOwnedWalletCredit(
                "uniquepay", paid.Id, "a", LabBuyer, LabBuyer, paid.BaseAmountToman, sample, now));
            db.TenantBotOrders.Add(new TenantBotOrder
            {
                Id = 151, OrderId = "pg-open", TenantBotId = "b", CustomerTelegramUserId = LabBuyer,
                OwnerTelegramUserId = owner, PaymentStatus = "pending", ServiceKey = "normal",
                SalePriceToman = 90_000, BaseCostToman = 75_000, ProfitToman = 15_000, AccountCount = 1,
                UniquePayPaymentInfoId = pending.Id
            });
            db.XuiV3RenewalOperations.Add(new XuiV3RenewalOperation
            {
                OperationId = "pending-legacy", OperationKey = "renewal:pending-legacy", TelegramUserId = LabBuyer,
                BotId = "a", TargetEmail = "synthetic", TargetUuid = target, AccountLockKey = "uuid:" + target,
                PriceToman = 100, RecoveryEligible = false, Status = XuiV3RenewalOperationStatuses.ManualReview
            });
            await db.SaveChangesAsync();
        }

        // Keep the charge, its immutable wallet receipt, and its workflow projection independently observable.
        var wallet = new CredentialsStore(stores.Credentials);
        await wallet.AddEmptyUser(LabBuyer);
        await wallet.AddEmptyUser(owner);
        await wallet.MutateWalletAsync(LabBuyer, 900_000, LabCredit, botId: "a");
        await new WalletLedgerService(stores.Users, wallet).RecordAsync(LabBuyer, WalletLedgerDirections.Credit,
            900_000, 0, 900_000, WalletLedgerReasons.WalletCharge, "uniquepay", "payment", "77",
            botId: "a", botUsername: "lab_a", idempotencyKey: LabCredit);
        // Model retired identifiers in the synthetic sequence only; MAX(Id) is not a safe restart point.
        await using (var db = stores.Users.CreateDbContext())
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync(
                "UPDATE sqlite_sequence SET seq = 175 WHERE name = 'WalletLedgerEntries'"));
        await stores.Inbox.TryAcceptAsync("a", Update(81, LabBuyer), 10, default);
        await stores.Inbox.TryAcceptAsync("a", Update(82, LabBuyer), 10, default);
        var first = (await stores.Inbox.ReadReadyAsync(10, default)).First();
        Assert.NotNull(await stores.Inbox.ClaimAsync(first.Sequence, default));

        await using var logger = new TelegramLogOutbox(Path.Combine(stores.DirectoryPath, LabFiles[2]));
        await logger.EnqueueAsync(new TelegramLogOutboxItem(0, now, TelegramLogDeliveryKind.Payment,
            TelegramLogDeliveryKind.Payment, "a", "-1", "-2", sample, 0, now, null!, TelegramLogOutboxStatus.Pending, null, null));
    }

    /// <summary>Transfers consistent SQLite images without relying on uncheckpointed WAL contents.</summary>
    /// <param name="source">Required test-owned folder containing the three completed fixture databases.</param>
    /// <param name="destination">Required new, empty lab destination or disposable database fixture.</param>
    /// <remarks>No application directory, production connection string or attached external database is supported.</remarks>
    /// <example><code>CopyLabFiles(snapshot, replica.DirectoryPath);</code></example>
    private static void CopyLabFiles(string source, string destination)
    {
        foreach (var name in LabFiles)
        {
            var file = Path.Combine(source, name);
            Assert.False(File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint));
            using var input = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            using var output = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = Path.Combine(destination, name), Pooling = false }.ToString());
            input.Open();
            output.Open();
            input.BackupDatabase(output);
        }
    }
}
