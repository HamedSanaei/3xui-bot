using System.Reflection;
using System.Text.RegularExpressions;
using Adminbot.Domain;
using Adminbot.Domain.Logging;
using Adminbot.Domain.Renewals;
using Adminbot.Domain.Wallets;
using Adminbot.Persistence.Background;
using Adminbot.Persistence.PostgreSql;
using Adminbot.Persistence.PostgreSql.Rows;
using Adminbot.Persistence.Renewals;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

/// <summary>Offline boundaries for the private single-schema transfer and contention rehearsal.</summary>
/// <remarks>Accept only a fresh cluster socket created by the Linux runner. No configured bot or provider is loaded.</remarks>
public sealed partial class PostgreSqlCopyTests
{
    /// <summary>Reserved synthetic wallet; pre-existing rows with this key must abort the exercise.</summary>
    private const long Buyer = 8_123_456_789_123;

    /// <summary>Exact timestamp used to independently predict new receipts during reverse verification.</summary>
    private static readonly DateTime At = new(638999999999999999, DateTimeKind.Utc);

    /// <summary>Tests wallet policy offline; the rehearsal runner additionally selects one fenced database phase.</summary>
    /// <returns>Completes when the selected isolated phase has passed. No external mutation is possible.</returns>
    /// <remarks>Writes use reserved synthetic identities and a separately fenced writer role. Migrations and
    /// disposable benchmark setup use the lab operator. No real customer's payment is submitted.</remarks>
    [Fact]
    public async Task Check_fenced_application_transfer()
    {
        var debit = new WalletPosting(Buyer, -25000, "lab:wallet:debit", "lab-copy", true, true, "official", null, null);
        Assert.Null(debit.Decide(null, 24999, At));
        Assert.Equal(75000, debit.Decide(null, 100000, At)!.AfterBalance);
        var command = Environment.GetEnvironmentVariable("ADMINBOT_PG_COPY_LAB");
        if (command == null) return;
        var match = Regex.Match(command, @"\A(prepare|verify|exercise|return|load|race):(/var/tmp/adminbot-pg-[a-z0-9_]{8})\z");
        Assert.True(match.Success && OperatingSystem.IsLinux());
        var root = match.Groups[2].Value;
        Assert.Null(new DirectoryInfo(root).LinkTarget);
        var settings = new NpgsqlConnectionStringBuilder
        {
            Host = root, Port = 55439, Database = "adminbot_lab", Username = "lab_operator",
            Pooling = false, Timeout = 4, CommandTimeout = 60, SslMode = SslMode.Disable
        };
        await using (var guard = new NpgsqlConnection(settings.ConnectionString))
        {
            await guard.OpenAsync();
            await using var location = new NpgsqlCommand("SELECT current_setting('data_directory')", guard);
            Assert.Equal(root + "/data", await location.ExecuteScalarAsync());
        }
        if (match.Groups[1].Value is "exercise" or "race")
            settings.Username = "order_writer";
        var options = new DbContextOptionsBuilder<AdminbotDbContext>().UseNpgsql(settings.ConnectionString).Options;
        await using var db = new AdminbotDbContext(options);
        switch (match.Groups[1].Value)
        {
            case "prepare":
                Assert.False(await db.Database.SqlQueryRaw<bool>(
                    """SELECT to_regnamespace('app') IS NOT NULL AS "Value" """).SingleAsync());
                await db.Database.MigrateAsync();
                await TemplatesAsync(Path.Combine(root, "templates"));
                break;
            case "verify":
                // Exercise all CLR conversions, including tables not covered by the aggregate probes.
                foreach (var entity in db.Model.GetEntityTypes())
                {
                    var method = typeof(PostgreSqlCopyTests).GetMethod(nameof(MaterializeAsync),
                        BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(entity.ClrType);
                    await (Task)method.Invoke(null, [db])!;
                }
                await CheckScopesAsync(db, new PostgreSqlStorefrontEvidence(new LabFactory(options)));
                break;
            case "exercise":
                await ExerciseAsync(db, options, debit);
                break;
            case "return":
                await VerifyReturnAsync(Path.Combine(root, "after"), debit);
                break;
            case "load":
                await MeasureAsync(root, settings.ConnectionString);
                break;
            case "race":
                await ContendAsync(db, options, debit);
                break;
        }
    }

    /// <summary>Checks a copied store binding and verifies that unrelated bots cannot read its order.</summary>
    /// <param name="db">Verified private database with the complete frozen import.</param>
    /// <param name="reader">Payload-free reader over independent sessions against that database.</param>
    /// <returns>Completes after checking available customer scopes without returning identifiers.</returns>
    /// <remarks>Allow small fixtures with no prior orders or states. Never repair a historical link.</remarks>
    private static async Task CheckScopesAsync(AdminbotDbContext db, PostgreSqlStorefrontEvidence reader)
    {
        var state = await db.Set<BotUserStateRow>().Where(s => s.TelegramUserId > 0 && s.BotId != "")
            .OrderBy(s => s.BotId).ThenBy(s => s.TelegramUserId)
            .Select(s => new { s.BotId, s.TelegramUserId }).FirstOrDefaultAsync();
        if (state != null)
            Assert.True((await reader.ActivityAsync(state.BotId, state.TelegramUserId, default)).HasConversation);
        var orders = await db.Set<TenantBotOrderRow>().Where(o => o.Id > 0 && o.TenantBotId != null &&
                o.TenantBotId != "" && o.OwnerTelegramUserId > 0 && o.CustomerTelegramUserId > 0)
            .OrderByDescending(o => o.Id).Take(10)
            .Select(o => new { o.Id, o.TenantBotId, o.OwnerTelegramUserId, o.CustomerTelegramUserId }).ToListAsync();
        foreach (var row in orders)
        {
            Assert.NotNull(await reader.TenantAsync(row.TenantBotId!, row.OwnerTelegramUserId,
                row.CustomerTelegramUserId, row.Id, default));
            Assert.Null(await reader.TenantAsync(row.TenantBotId + "-other", row.OwnerTelegramUserId,
                row.CustomerTelegramUserId, row.Id, default));
        }
    }

    /// <summary>Creates fresh SQLite destinations with the original EF migrations and operational DDL.</summary>
    /// <param name="folder">New subdirectory of the disposable cluster, never the frozen source directory.</param>
    /// <returns>Completes after all SQLite handles are closed and the database files are self-contained.</returns>
    /// <remarks>These templates contain no money, credentials or outbound deliveries.</remarks>
    private static async Task TemplatesAsync(string folder)
    {
        Assert.False(Directory.Exists(folder));
        Directory.CreateDirectory(folder);
        await using (var users = new UserDbContext(new DbContextOptionsBuilder<UserDbContext>()
            .UseSqlite($"Data Source={folder}/users.db;Pooling=False").Options))
            await users.Database.MigrateAsync();
        await using (var profiles = new CredentialsDbContext(new DbContextOptionsBuilder<CredentialsDbContext>()
            .UseSqlite($"Data Source={folder}/credentials.db;Pooling=False").Options))
            await profiles.Database.MigrateAsync();
        await using (var logs = new TelegramLogOutbox(Path.Combine(folder, "telegram-log-outbox.db"))) { }
        SqliteConnection.ClearAllPools();
    }

    /// <summary>Streams one mapped entity type without tracking or printing any personal fields.</summary>
    /// <typeparam name="T">Mapped domain entity or internal PostgreSQL row.</typeparam>
    /// <param name="db">Read-only verification context for the private migrated database.</param>
    /// <returns>Completes after materializing every row without retaining it in the change tracker.</returns>
    /// <example><code>await MaterializeAsync&lt;CredUser&gt;(db);</code></example>
    private static async Task MaterializeAsync<T>(AdminbotDbContext db) where T : class
    {
        await foreach (var _ in db.Set<T>().AsNoTracking().AsAsyncEnumerable()) { }
    }

    /// <summary>Exercises simultaneous replays of one synthetic debit and creates its independent ledger projection.</summary>
    /// <param name="db">Disposable, already verified copy. No live wallet may be used for the synthetic identity.</param>
    /// <param name="options">Independent application connection settings scoped to this test run.</param>
    /// <param name="debit">One conditional 25,000 toman debit from a new 100,000 toman synthetic profile.</param>
    /// <returns>Completes after all eight callers observe the same original receipt and one balance change.</returns>
    /// <remarks>The independent projection is not a second posting. A rejected or mismatched replay cannot write.</remarks>
    private static async Task ExerciseAsync(AdminbotDbContext db, DbContextOptions<AdminbotDbContext> options, WalletPosting debit)
    {
        Assert.False(await db.Set<CredUser>().AnyAsync(x => x.TelegramUserId == Buyer));
        Assert.False(await db.Set<WalletOperation>().AnyAsync(x => x.OperationKey == debit.OperationKey));
        db.Add(new CredUser { TelegramUserId = Buyer, ChatID = Buyer, AccountBalance = 100000 });
        await db.SaveChangesAsync();
        var journal = new PostgreSqlWalletJournal(new LabFactory(options), new LabTime());
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => journal.PostAsync(debit, default)));
        Assert.All(results, r => Assert.True(r is { BeforeBalance: 100000, AfterBalance: 75000 }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => journal.PostAsync(debit with { AmountToman = -1 }, default));
        Assert.Null(await journal.PostAsync(debit with { OperationKey = "lab:overdraft", AmountToman = -75001 }, default));
        db.Add(new WalletLedgerEntryRow
        {
            IdempotencyKey = debit.OperationKey, BotId = debit.BotId, TelegramUserId = Buyer, Direction = "debit",
            AmountToman = 25000, BalanceBefore = 100000, BalanceAfter = 75000, CreatedAtUtc = At
        });
        await db.SaveChangesAsync();
    }

    /// <summary>Competes for one synthetic balance, one unresolved account and overlapping daily send groups.</summary>
    /// <param name="db">Private lab observer after the independently verified reverse export.</param>
    /// <param name="options">Private PostgreSQL socket settings, used to open independent writer connections.</param>
    /// <param name="debit">Synthetic posting whose initial debit left 75,000 whole toman.</param>
    /// <returns>Completes only if no additional purchase, renewal or send rights were granted.</returns>
    /// <remarks>These destructive probes run last. No real recipient, provider or XUI service participates.</remarks>
    private static async Task ContendAsync(AdminbotDbContext db, DbContextOptions<AdminbotDbContext> options, WalletPosting debit)
    {
        var journal = new PostgreSqlWalletJournal(new LabFactory(options), new LabTime());
        // A process restart and pg_restore must not turn the original operation into another debit.
        Assert.True(await db.Set<WalletOperation>().AnyAsync(x => x.OperationKey == debit.OperationKey &&
            x.TelegramUserId == Buyer && x.AfterBalance == 75000));
        Assert.True(await journal.PostAsync(debit, default) is { BeforeBalance: 100000, AfterBalance: 75000 });
        var debits = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => journal.PostAsync(
            debit with { AmountToman = -50000, OperationKey = $"lab:race:{i}" }, default)));
        Assert.Single(debits, x => x != null);
        Assert.Equal(25000, (await db.Set<CredUser>().SingleAsync(x => x.TelegramUserId == Buyer)).AccountBalance);

        // Some legacy callers have only an email; UUID-bearing writers must share that fence.
        var uuid = Guid.NewGuid().ToString("D");
        var email = $"fixture-{Guid.NewGuid():N}@example.invalid";
        var holds = await Task.WhenAll(Enumerable.Range(0, 8).Select(async i =>
        {
            await using var writer = new AdminbotDbContext(options);
            var target = i % 2 == 0 ? null : uuid;
            return await RenewalAdmission.ReserveAsync(writer, new XuiV3RenewalOperation
            {
                OperationId = Guid.NewGuid().ToString("N"), OperationKey = $"lab:hold:{i}",
                TelegramUserId = Buyer, BotId = $"lab-{i}", TargetEmail = email, TargetUuid = target,
                NormalizedTargetEmail = RenewalIdentity.NormalizeEmail(email), NormalizedTargetUuid = target,
                AccountLockKey = RenewalIdentity.BuildAccountLockKey(target, email), CreatedAtUtc = At
            }, default);
        }));
        var winner = Assert.Single(holds, x => x.Created).Operation!;
        Assert.All(holds.Where(x => !x.Created), x => Assert.Equal(winner.OperationId, x.BlockerId));

        var reminders = new DailyReminderJournal(() => new AdminbotDbContext(options));
        var day = DateOnly.FromDateTime(At);
        var groups = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => reminders.ClaimAsync(day,
            "lab-copy", Buyer, i % 2 == 0 ? [2, 1] : [1, 2, 3], default)));
        Assert.Equal(new[] { 1, 2, 3 }, groups.SelectMany(x => x).Order());
        Assert.Single(await reminders.ClaimAsync(day, "lab-other", Buyer, [2], default));
    }

    /// <summary>Verifies post-import evidence using real SQLite readers on the newly reconstructed files only.</summary>
    /// <param name="folder">Private export under the cluster root, not an operator path.</param>
    /// <param name="debit">Expected synthetic business key and original amount, never a fresh authorization.</param>
    /// <returns>Completes after verifying no second debit would be issued for the existing receipt.</returns>
    /// <remarks>Only reads the restored database. No bot, gateway, reconciliation worker or XUI client is started.</remarks>
    private static async Task VerifyReturnAsync(string folder, WalletPosting debit)
    {
        await using var profiles = new CredentialsDbContext(new DbContextOptionsBuilder<CredentialsDbContext>()
            .UseSqlite($"Data Source={folder}/credentials.db;Mode=ReadOnly;Pooling=False").Options);
        var receipt = await profiles.WalletOperations.AsNoTracking().SingleAsync(x => x.OperationKey == debit.OperationKey);
        Assert.Same(receipt, debit.Decide(receipt, null, At));
        Assert.Equal(75000, (await profiles.Users.SingleAsync(x => x.TelegramUserId == Buyer)).AccountBalance);
        await using var users = new UserDbContext(new DbContextOptionsBuilder<UserDbContext>()
            .UseSqlite($"Data Source={folder}/users.db;Mode=ReadOnly;Pooling=False").Options);
        Assert.Equal(1, await users.Set<WalletLedgerEntry>().CountAsync(x => x.IdempotencyKey == debit.OperationKey));
    }

    /// <summary>Constructs an unshared context for each competing wallet caller.</summary>
    /// <param name="options">Verified private lab settings for one cluster.</param>
    internal sealed class LabFactory(DbContextOptions<AdminbotDbContext> options) : IDbContextFactory<AdminbotDbContext>
    {
        /// <summary>Creates one short-lived unit of work without a shared transaction.</summary>
        /// <returns>A fresh context owned by the caller.</returns>
        public AdminbotDbContext CreateDbContext() => new(options);
    }

    /// <summary>Reproducible time independently known to the reverse-verification runner.</summary>
    private sealed class LabTime : TimeProvider
    {
        /// <summary>Supplies the synthetic receipt's exact last tick.</summary>
        /// <returns>Fixed UTC time; never use to schedule production work.</returns>
        public override DateTimeOffset GetUtcNow() => new(At);
    }
}
