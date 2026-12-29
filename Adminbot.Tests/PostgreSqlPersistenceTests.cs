using System.Text.RegularExpressions;
using Adminbot.Application.Storefronts;
using Adminbot.Domain;
using Adminbot.Domain.Background;
using Adminbot.Domain.Orders;
using Adminbot.Persistence.Background;
using Adminbot.Persistence.PostgreSql;
using Adminbot.Persistence.PostgreSql.Rows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

/// <summary>Guards the new provider separately from the deployed SQLite paths and the three-schema rehearsal.</summary>
/// <remarks>No connection string is accepted. Live checks use only a fresh Unix socket under the isolated cluster runner.</remarks>
public sealed class PostgreSqlPersistenceTests
{
    /// <summary>Global test identity above Int32, deliberately reused for a different legacy state row.</summary>
    private const long Buyer = 4_200_000_123;

    /// <summary>UTC sample whose last tick would be lost by a microsecond timestamp conversion.</summary>
    private static readonly DateTime Instant = new(638999999999999999, DateTimeKind.Utc);

    /// <summary>Verifies the independent provider catalog, including all identity, lock and optimistic concurrency metadata.</summary>
    /// <remarks>This is an offline check of the model and migration snapshot; it cannot contact a server.</remarks>
    [Fact]
    public void Model_preserves_the_single_schema_and_every_business_index()
    {
        using var db = new PostgreSqlDesignFactory().CreateDbContext([]);
        Assert.True(db.Database.IsNpgsql());
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.False(db.Database.CreateExecutionStrategy().RetriesOnFailure);
        var model = db.GetService<IDesignTimeModel>().Model;
        var tables = model.GetRelationalModel().Tables.ToArray();
        Assert.Equal(55, tables.Length);
        Assert.All(tables, table =>
        {
            Assert.Equal("app", table.Schema);
            Assert.NotNull(table.PrimaryKey);
            Assert.Matches("^[a-z][a-z0-9_]*$", table.Name);
        });
        var columns = tables.SelectMany(t => t.Columns).ToArray();
        Assert.Equal(1075, columns.Length);
        Assert.All(columns, column => Assert.Matches("^[a-z][a-z0-9_]*$", column.Name));
        Assert.All(columns.Where(c => c.StoreType == "text"), c => Assert.Equal("C", c.Collation));
        var indexes = tables.SelectMany(t => t.Indexes).ToArray();
        Assert.Equal(173, indexes.Length);
        Assert.Equal(40, indexes.Count(i => i.IsUnique));
        Assert.Equal(12, indexes.Count(i => i.IsUnique && i.Filter != null));
        Assert.Equal(2, tables.Sum(t => t.ForeignKeyConstraints.Count()));
        Assert.Equal(2, tables.Sum(t => t.CheckConstraints.Count()));
        var properties = model.GetEntityTypes().SelectMany(t => t.GetProperties()).ToArray();
        Assert.Equal(31, properties.Count(p => p.ValueGenerated == ValueGenerated.OnAdd));
        Assert.Equal(["broadcast_jobs", "telegram_endpoint_states"], model.GetEntityTypes()
            .Where(t => t.GetProperties().Any(p => p.IsConcurrencyToken))
            .Select(t => t.GetTableName()!).Order().ToArray());
        Assert.All(properties.Where(p => p.GetColumnName().EndsWith("_utc_ticks", StringComparison.Ordinal)),
            p => Assert.Same(StorageConversions.UtcTicks, p.GetValueConverter()));
    }

    /// <summary>Checks exact conversion of leases, calendar labels, offsets and immutable broadcast snapshots.</summary>
    /// <remarks>Do not silently shift an unspecified time, discard fractions or accept corrupt recipient pages.</remarks>
    [Fact]
    public void Conversions_reject_ambiguous_times_and_invalid_private_pages()
    {
        var utc = StorageConversions.UtcTicks;
        Assert.Equal(Instant.Ticks, utc.ConvertToProvider(Instant));
        Assert.Equal(DateTimeKind.Utc, ((DateTime)utc.ConvertFromProvider(Instant.Ticks)!).Kind);
        Assert.Equal(0L, utc.ConvertToProvider(DateTime.MinValue));
        Assert.Throws<ArgumentException>(() => utc.ConvertToProvider(DateTime.SpecifyKind(Instant, DateTimeKind.Local)));
        Assert.Throws<ArgumentException>(() => utc.ConvertToProvider(DateTime.SpecifyKind(Instant, DateTimeKind.Unspecified)));
        Assert.Throws<ArgumentException>(() => StorageConversions.IranDay.ConvertToProvider(Instant));
        var offset = new DateTimeOffset(Instant).ToOffset(TimeSpan.FromMinutes(210));
        var converter = StorageConversions.OffsetText;
        Assert.True(offset.EqualsExact((DateTimeOffset)converter.ConvertFromProvider(converter.ConvertToProvider(offset))!));
        var page = StorageConversions.Addresses;
        Assert.Throws<InvalidDataException>(() => page.ConvertFromProvider("[1,-1]"));
        Assert.Throws<InvalidDataException>(() => page.ConvertFromProvider("null"));
        Assert.Throws<InvalidDataException>(() => page.ConvertToProvider(Enumerable.Repeat(1L, 257).ToArray()));
        long[] original = [Buyer, 2, 1];
        var copy = StorageConversions.AddressComparer.Snapshot(original);
        original[0]++;
        Assert.False(StorageConversions.AddressComparer.Equals(original, copy));
    }

    /// <summary>Checks the offline initial migration and, only under the private runner, its real PostgreSQL effects.</summary>
    /// <returns>Completes after offline checks or all requested database checks. No provider or bot is started.</returns>
    /// <remarks>Run scripts/postgresql/check_model.py to require the live phase. No operator endpoint is supported.</remarks>
    [Fact]
    public async Task Initial_migration_is_independent_and_preserves_claims_after_restart()
    {
        using var design = new PostgreSqlDesignFactory().CreateDbContext([]);
        var migrator = design.GetService<IMigrator>();
        var script = migrator.GenerateScript();
        Assert.Contains("app.\"__EFMigrationsHistory\"", script);
        Assert.Equal(55, Regex.Matches(script, @"CREATE TABLE app\.[a-z]").Count);
        Assert.DoesNotContain("INSERT INTO app.users", script);
        Assert.DoesNotContain("INSERT INTO app.payment_settlement_notifications", script);
        Assert.Contains("DROP TABLE app.owned_purchase_items", migrator.GenerateScript(design.Database.GetMigrations().Single(), "0"));

        var socket = Environment.GetEnvironmentVariable("ADMINBOT_PG_MODEL_LAB");
        if (socket is null)
            return;

        Assert.True(OperatingSystem.IsLinux());
        Assert.Matches(@"\A/tmp/adminbot-pg-[a-z0-9_]{8}\z", socket);
        Assert.Null(new DirectoryInfo(socket).LinkTarget);
        var connection = new NpgsqlConnectionStringBuilder
        {
            Host = socket, Port = 55439, Database = "adminbot_lab", Username = "lab_operator",
            Pooling = false, Timeout = 3, CommandTimeout = 15, SslMode = SslMode.Disable
        };
        var options = new DbContextOptionsBuilder<AdminbotDbContext>().UseNpgsql(connection.ConnectionString).Options;
        await using (var empty = new AdminbotDbContext(options))
        {
            // Refuse even an accidental connection to another cluster or an existing application database.
            Assert.Equal(socket + "/data", await empty.Database.SqlQueryRaw<string>(
                """SELECT current_setting('data_directory') AS "Value" """).SingleAsync());
            Assert.False(await empty.Database.SqlQueryRaw<bool>(
                """SELECT to_regnamespace('app') IS NOT NULL AS "Value" """).SingleAsync());
            await empty.Database.MigrateAsync();
            Assert.Empty(await empty.Set<WalletOperation>().ToListAsync());
            Assert.Empty(await empty.Set<PaymentSettlementNotificationRow>().ToListAsync());
            await SeedAsync(empty);
        }

        await VerifyRestartAsync(options);
        await VerifyGuardsAsync(options);
    }

    /// <summary>Inserts overlapping bot keys, scoped gateway pointers, a paid receipt and an unresolved renewal lock.</summary>
    /// <param name="db">Empty migrated disposable lab context. Never supply a host or operator database.</param>
    /// <returns>Completes after the synthetic fixture commits. No application settlement path is executed.</returns>
    /// <remarks>The same number belongs to unrelated profiles. The wallet receipt is a fixture, not a second balance.</remarks>
    private static async Task SeedAsync(AdminbotDbContext db)
    {
        db.AddRange(
            new CredUser { TelegramUserId = Buyer, ChatID = -Buyer, AccountBalance = 900_000, BlockedAtUtc = Instant },
            new LegacyUserStateRow { Id = Buyer, ConfigPrice = 123, ConfigPriceText = "00123", LastFreeAcc = Instant.Date },
            new WalletOperation
            {
                OperationKey = "payment:lab:7", TelegramUserId = Buyer, AmountToman = 900_000,
                BeforeBalance = 0, AfterBalance = 900_000, CreatedAtUtc = Instant
            },
            new WalletLedgerEntryRow { IdempotencyKey = "payment:lab:7", TelegramUserId = Buyer, AmountToman = 900_000 },
            new SwapinoPaymentInfoRow { OrderId = "lab", BaseAmount = 0.1234567890123456789012345678m },
            new CookieDataRow { Id = Guid.NewGuid(), ExpirationDate = new DateTimeOffset(Instant).ToOffset(TimeSpan.FromMinutes(210)) },
            new ColleagueTrialGrantRow
            {
                Id = "grant", BotId = "a", ServiceKey = "normal", TelegramUserId = Buyer,
                DeliveryRequestKey = "delivery", OperationKey = "creation", GrantDateIran = new DateTime(2026, 3, 21)
            },
            new TelegramEndpointStateRow { BotId = "a", TelegramBotId = 87, AutoFailoverEnabled = false },
            // The tenant order has two identities. Only the gateway uses the numeric primary key.
            new TenantBotOrderRow
            {
                Id = 43, OrderId = "order-007", TenantBotId = "a", OrderKind = "renew",
                OwnerTelegramUserId = Buyer + 1, CustomerTelegramUserId = Buyer, ProvisionalDeliveryState = "none",
                UniquePayPaymentInfoId = 71, ManualReceiptId = 42
            },
            new TenantManualPaymentReceiptRow
            {
                Id = 42, OrderId = "order-007", TenantBotOrderId = 43, TenantBotId = "A",
                OwnerTelegramUserId = Buyer + 1, CustomerTelegramUserId = Buyer
            },
            new UniquePayPaymentInfoRow
            {
                Id = 71, HashId = "synthetic", BotId = "a", TenantBotOrderId = 43, TelegramUserId = Buyer,
                TenantOwnerTelegramUserId = Buyer + 1, PaymentPurpose = "tenant_order",
                CreationState = "ambiguous", SettlementState = "pending"
            },
            new XuiV3RenewalOperation
            {
                OperationKey = "renew:1", OperationId = "first", AccountLockKey = "lab:held",
                TenantBotId = "a", TelegramUserId = Buyer,
                Status = "manual_review", RecoveryEligible = false, TenantBotOrderId = "order-007"
            },
            new BroadcastJob { Id = "broadcast", StatusBotId = "a", SenderBotId = "a" },
            new BroadcastPage { JobId = "broadcast", Page = 0, Addresses = [Buyer, 11L] },
            new OwnedPurchaseOrder
            {
                Id = "owned", BotId = "a", BuyerId = Buyer, PanelKey = "lab",
                ServiceKey = "normal", ServiceName = "test", PlanKey = "m1",
                Items = [new OwnedPurchaseItem { OrderId = "owned", Position = 1 }]
            });
        foreach (var bot in new[] { "a", "A" })
        {
            db.Add(new BotUserStateRow { BotId = bot, TelegramUserId = Buyer, Flow = bot, CreatedAtUtc = Instant });
            db.Add(new TelegramUpdateInboxEntryRow { BotId = bot, UpdateId = 71, TelegramUserId = Buyer, Status = "pending" });
        }
        await db.SaveChangesAsync();
    }

    /// <summary>Reopens the database and checks migration idempotency, exact time and strict store projections.</summary>
    /// <param name="options">Connection options already fenced to the temporary PostgreSQL cluster.</param>
    /// <returns>Completes after reading committed synthetic values through fresh provider mappings.</returns>
    /// <remarks>No retries or repairs are allowed. The historical payment has no notification backfill.</remarks>
    private static async Task VerifyRestartAsync(DbContextOptions<AdminbotDbContext> options)
    {
        await using var db = new AdminbotDbContext(options);
        await db.Database.MigrateAsync();
        Assert.Single(await db.Database.GetAppliedMigrationsAsync());
        Assert.Empty(await db.Set<PaymentSettlementNotificationRow>().ToListAsync());
        var profile = await db.Set<CredUser>().SingleAsync(x => x.BlockedAtUtc == Instant);
        Assert.Equal(900_000, profile.AccountBalance);
        Assert.Equal(-Buyer, profile.ChatID);
        Assert.Equal(DateTimeKind.Utc, profile.BlockedAtUtc!.Value.Kind);
        var legacy = await db.Set<LegacyUserStateRow>().SingleAsync(x => x.Id == Buyer);
        Assert.Equal(123, legacy.ConfigPrice);
        Assert.Equal("00123", legacy.ConfigPriceText);
        Assert.Equal(Instant.Date.Ticks, legacy.LastFreeAcc.Ticks);
        Assert.Equal(DateTimeKind.Unspecified, legacy.LastFreeAcc.Kind);
        Assert.Equal(2, await db.Set<BotUserStateRow>().CountAsync(s => s.TelegramUserId == Buyer && s.BotId == s.Flow));
        Assert.Equal(2, await db.Set<TelegramUpdateInboxEntryRow>().CountAsync());
        Assert.Single(await db.Set<WalletOperation>().ToListAsync());
        Assert.True((await db.Set<WalletLedgerEntryRow>().SingleAsync()).Id > 0);
        Assert.Equal(0.1234567890123456789012345678m, (await db.Set<SwapinoPaymentInfoRow>().SingleAsync()).BaseAmount);
        Assert.True((await db.Set<CookieDataRow>().SingleAsync()).ExpirationDate
            .EqualsExact(new DateTimeOffset(Instant).ToOffset(TimeSpan.FromMinutes(210))));
        Assert.Equal(new DateTime(2026, 3, 21), (await db.Set<ColleagueTrialGrantRow>().SingleAsync()).GrantDateIran);
        Assert.False((await db.Set<TelegramEndpointStateRow>().SingleAsync()).AutoFailoverEnabled);
        var binding = await (
            from order in db.Set<TenantBotOrderRow>()
            join invoice in db.Set<UniquePayPaymentInfoRow>() on order.Id equals invoice.TenantBotOrderId
            join renewal in db.Set<XuiV3RenewalOperation>() on order.OrderId equals renewal.TenantBotOrderId
            where order.TenantBotId == "a" && invoice.BotId == order.TenantBotId && renewal.TenantBotId == order.TenantBotId
                && invoice.Id == order.UniquePayPaymentInfoId && invoice.TelegramUserId == order.CustomerTelegramUserId
            select new { order.OrderId, invoice.CreationState, renewal.RecoveryEligible }).SingleAsync();
        Assert.Equal("order-007", binding.OrderId);
        Assert.Equal("ambiguous", binding.CreationState);
        Assert.False(binding.RecoveryEligible);
        var reader = new PostgreSqlStorefrontEvidence(new PostgreSqlCopyTests.LabFactory(options));
        Assert.Equal(new BotActivity(true, 1, 1, 0), await reader.ActivityAsync("a", Buyer, default));
        Assert.Equal(new BotActivity(true, 1, 0, 0), await reader.ActivityAsync("A", Buyer, default));
        // The unrelated card receipt has matching ids and parties but a different case-sensitive tenant.
        Assert.Equal(new TenantEvidence(1, false, 0, 0, 1), await reader.TenantAsync("a", Buyer + 1, Buyer, 43, default));
        Assert.Null(await reader.TenantAsync("A", Buyer + 1, Buyer, 43, default));
        Assert.Null(await reader.TenantAsync("a", Buyer, Buyer, 43, default));
        Assert.Null(await reader.TenantAsync("a", Buyer + 1, Buyer + 1, 43, default));
        Assert.Equal(new long[] { Buyer, 11 }, (await db.Set<BroadcastPage>().SingleAsync()).Addresses);
    }

    /// <summary>Proves independent writers cannot duplicate receipts, take a held account or overwrite newer revisions.</summary>
    /// <param name="options">Private lab options only; each test writer receives its own connection.</param>
    /// <returns>Completes when PostgreSQL enforces the intended conflicts and delete behaviors.</returns>
    /// <remarks>Only disposable broadcast pages cascade. The restrictive order FK protects financial evidence.</remarks>
    private static async Task VerifyGuardsAsync(DbContextOptions<AdminbotDbContext> options)
    {
        await using var first = new AdminbotDbContext(options);
        await using var stale = new AdminbotDbContext(options);
        var current = await first.Set<TelegramEndpointStateRow>().SingleAsync();
        var prior = await stale.Set<TelegramEndpointStateRow>().SingleAsync();
        current.Revision++;
        await first.SaveChangesAsync();
        prior.Revision++;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => stale.SaveChangesAsync());

        await RejectAsync(options, new XuiV3RenewalOperation
        {
            OperationKey = "renew:2", OperationId = "another", AccountLockKey = "lab:held", BotId = "other"
        }, PostgresErrorCodes.UniqueViolation);
        await RejectAsync(options, new WalletOperation { OperationKey = "payment:lab:7", TelegramUserId = Buyer },
            PostgresErrorCodes.UniqueViolation);
        await RejectAsync(options, new WalletLedgerEntryRow { IdempotencyKey = "payment:lab:7" }, PostgresErrorCodes.UniqueViolation);
        await RejectAsync(options, new TelegramUpdateInboxEntryRow { BotId = "a", UpdateId = 71, Status = "pending" },
            PostgresErrorCodes.UniqueViolation);
        await RejectAsync(options, new OwnedPurchaseItem { OrderId = "missing", Position = 2 }, PostgresErrorCodes.ForeignKeyViolation);
        await RejectAsync(options, new DatabaseBackupStateRow { Id = 2, BotId = "a", ChannelId = "lab" }, PostgresErrorCodes.CheckViolation);
        var restrict = await Assert.ThrowsAsync<PostgresException>(() => first.Set<OwnedPurchaseOrder>().ExecuteDeleteAsync());
        // PostgreSQL 16 reports FK violation, 18 reports RESTRICT violation for this same parent delete.
        // In either case the exact owned order and its item must still exist.
        Assert.Contains(restrict.SqlState, new[] { PostgresErrorCodes.ForeignKeyViolation, PostgresErrorCodes.RestrictViolation });
        Assert.True(await first.Set<OwnedPurchaseOrder>().AnyAsync(o => o.Id == "owned"));
        Assert.True(await first.Set<OwnedPurchaseItem>().AnyAsync(i => i.OrderId == "owned" && i.Position == 1));
        Assert.Equal(1, await first.Set<BroadcastJob>().ExecuteDeleteAsync());
        Assert.False(await first.Set<BroadcastPage>().AnyAsync());
        Assert.Equal(900_000, (await first.Set<CredUser>().SingleAsync()).AccountBalance);
    }

    /// <summary>Asserts a specific database rejection using a separate context, not a change-tracker collision.</summary>
    /// <param name="options">Isolated lab options, never a supplied production URL.</param>
    /// <param name="row">Synthetic conflicting or invalid row that must not commit.</param>
    /// <param name="code">Expected SQLSTATE for the exact violated invariant.</param>
    /// <returns>Completes after the failed unit of work is disposed.</returns>
    /// <example><code>await RejectAsync(options, duplicate, PostgresErrorCodes.UniqueViolation);</code></example>
    private static async Task RejectAsync(DbContextOptions<AdminbotDbContext> options, object row, string code)
    {
        await using var db = new AdminbotDbContext(options);
        db.Add(row);
        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(code, Assert.IsType<PostgresException>(failure.InnerException).SqlState);
    }
}
