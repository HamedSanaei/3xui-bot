using System.Net.NetworkInformation;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Adminbot.Domain;
using Adminbot.Domain.Logging;
using Adminbot.Hosting;
using Adminbot.Services.TelegramEndpoints;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Xunit;

/// <summary>Full host gate for a private socket-only database cloned after exact import verification.</summary>
public sealed partial class PostgreSqlHostTests
{
    /// <summary>Same synthetic actor across two bots to exercise isolation and a single global wallet.</summary>
    private const long Actor = 8123456789192;

    /// <summary>Proves a missing legacy section remains valid, but a malformed explicit selection cannot fall back.</summary>
    /// <remarks>JSON uses the same case-insensitive property names as both runtime configuration layouts.</remarks>
    [Fact]
    public void Engine_is_explicit_and_bounded()
    {
        var root = new System.Text.Json.Nodes.JsonObject(new() { PropertyNameCaseInsensitive = true });
        DatabaseSettings.Validate(root);
        foreach (var provider in new[] { "SQLite", "PostgreSQL" })
        {
            root["database"] = new System.Text.Json.Nodes.JsonObject { ["provider"] = provider };
            DatabaseSettings.Validate(root);
            root["database"]!["maximumPoolSize"] = 1;
            Assert.Throws<InvalidDataException>(() => DatabaseSettings.Validate(root));
        }
        root["database"] = new System.Text.Json.Nodes.JsonObject { ["provider"] = "other" };
        Assert.Throws<InvalidDataException>(() => DatabaseSettings.Validate(root));
        root["database"] = null;
        Assert.Throws<InvalidDataException>(() => DatabaseSettings.Validate(root));
    }

    /// <summary>Protects cadence, failure cooldown, manual upload during pause and stale panel rejection.</summary>
    /// <remarks>No Telegram connection. Reopening the shared directory models a release restart during upload.</remarks>
    [Fact]
    public void Archive_clock_survives_restart_and_respects_newer_admin_choices()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var clock = new BackgroundTestClock();
            var schedule = new PostgreSqlBackupSchedule(directory.FullName, clock);
            var original = schedule.Current;
            Assert.Equal(6, original.Hours);
            Assert.Contains(".dump", TelegramBotService.BackupPanel(original).Text);
            Assert.False(schedule.Change(original.Revision, "7"));
            Assert.True(schedule.Change(original.Revision, "3"));
            Assert.False(schedule.Change(original.Revision, "now"));
            clock.Advance(TimeSpan.FromHours(3));
            Assert.NotNull(schedule.Claim());
            schedule = new PostgreSqlBackupSchedule(directory.FullName, clock);
            Assert.Null(schedule.Claim());
            Assert.True(schedule.Current.Failed);
            clock.Advance(TimeSpan.FromMinutes(15));
            var claim = schedule.Claim();
            Assert.NotNull(claim);
            Assert.True(schedule.Change(schedule.Current.Revision, "0"));
            schedule.Delivered(claim.Value);
            Assert.Null(schedule.Current.NextUtc);
            Assert.True(schedule.Change(schedule.Current.Revision, "now"));
            schedule.Delivered(schedule.Claim()!.Value);
            Assert.Equal(clock.GetUtcNow().UtcDateTime, schedule.Current.LastUtc);
            Assert.Null(schedule.Current.NextUtc);
        }
        finally { directory.Delete(recursive: true); }
    }

    /// <summary>Runs the single host with every hosted service, synthetic Telegram and no file provider.</summary>
    /// <returns>Completes after query translation and, only in the private runner, host drain and native provider checks.</returns>
    /// <remarks>Requires the private Linux runner. Old work is quarantined by database policies, not replayed.
    /// Only the local disposable database is writable; no application settings are read from the checkout.</remarks>
    [Fact]
    public async Task Full_host_uses_only_postgresql()
    {
        // This offline gate runs in the ordinary suite too; SQLite NOCASE/PRAGMA must not leak into the server query.
        await using (var model = new UserDbContext(new DbContextOptionsBuilder<UserDbContext>().UseNpgsql().Options))
        {
            var sql = model.PaymentSettlementNotifications.OrderByDue(model, row => row.NextAttemptAtUtc)
                .ThenBy(row => row.Id).Take(4).ToQueryString();
            Assert.Contains("IS NOT NULL", sql);
            Assert.Contains("app.payment_settlement_notifications", sql);
        }
        var command = Environment.GetEnvironmentVariable("ADMINBOT_PG_COPY_LAB");
        if (command == null) return;
        var match = Regex.Match(command, @"\Ahost:(/var/tmp/adminbot-pg-[a-z0-9_]{8})\z");
        Assert.True(match.Success && OperatingSystem.IsLinux());
        Assert.All(NetworkInterface.GetAllNetworkInterfaces(), nic =>
            Assert.Equal(NetworkInterfaceType.Loopback, nic.NetworkInterfaceType));
        var root = match.Groups[1].Value;
        Assert.Null(new DirectoryInfo(root).LinkTarget);
        var settings = new NpgsqlConnectionStringBuilder
        {
            Host = root, Port = 55439, Database = "adminbot_host", Username = "lab_operator",
            Timeout = 4, CommandTimeout = 20, SslMode = SslMode.Disable
        };
        await using (var reader = NpgsqlDataSource.Create(settings.ConnectionString))
        {
            await using var location = reader.CreateCommand("SELECT current_setting('data_directory')");
            Assert.True(root + "/data" == (await location.ExecuteScalarAsync() as string));
            await CheckRowsAsync(new UserDbContext(new DbContextOptionsBuilder<UserDbContext>().UseNpgsql(reader).Options));
            await CheckRowsAsync(new CredentialsDbContext(new DbContextOptionsBuilder<CredentialsDbContext>().UseNpgsql(reader).Options));
        }

        settings.Username = "host_writer";
        await using var source = NpgsqlDataSource.Create(settings.ConnectionString);
        var bin = Environment.GetEnvironmentVariable("ADMINBOT_LAB_PG_BIN")!;
        Assert.Matches(@"\A/usr/lib/postgresql/\d+/bin\z", bin);
        var archive = new PostgreSqlArchive(bin, root, 55439, "adminbot_host", "lab_operator", null);
        var binding = new PostgreSqlHostStorage(source, archive.OpenAsync);
        using var telegram = new LocalTelegram();
        var prior = Environment.CurrentDirectory;
        var faults = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>();
        // A worker can catch and suppress a failed command. Record only SQLSTATE, never provider text.
        EventHandler<System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs> observe = (_, e) =>
        {
            if (e.Exception is PostgresException pg) faults.TryAdd(pg.SqlState, 0);
        };
        AppDomain.CurrentDomain.FirstChanceException += observe;
        try
        {
            Environment.CurrentDirectory = Path.Combine(root, "runtime");
            Assert.Equal(0, await Program.RunHostAsync([], binding,
                services => services.AddSingleton(sp => new BotClientProvider(
                    sp.GetRequiredService<BotRegistry>(), sp.GetRequiredService<TelegramEndpointRuntimeGate>(),
                    sp.GetRequiredService<TelegramEndpointRoutingOptions>(), telegram)),
                services => VerifyHostAsync(services, binding, telegram)));
            Assert.Null(UserDbContext.RuntimeSource);
            await using var reacquired = await binding.AcquireAsync();
            Assert.True(faults.IsEmpty, string.Join(", ", faults.Keys.Select(code => $"SqlState: {code}")));
            Assert.DoesNotContain(File.ReadLines("/proc/self/maps"), line => line.Contains("sqlite3", StringComparison.OrdinalIgnoreCase));
            // This single isolated clone has exactly one advisory lease. No production DSN is accepted.
            settings.Username = "lab_operator";
            await using var control = NpgsqlDataSource.Create(settings.ConnectionString);
            await using var terminate = control.CreateCommand("""
                SELECT pg_terminate_backend((SELECT pid FROM pg_locks WHERE locktype='advisory' AND granted
                    AND database=(SELECT oid FROM pg_database WHERE datname='adminbot_host')))
                WHERE current_database()='adminbot_host'
                """);
            Assert.True(await terminate.ExecuteScalarAsync() is true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await Assert.ThrowsAnyAsync<NpgsqlException>(() => reacquired.WatchAsync(timeout.Token));
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= observe;
            Environment.CurrentDirectory = prior;
        }
    }

    /// <summary>Forces every legacy CLR field through the actual provider reader before quarantining old work.</summary>
    /// <param name="db">Unfiltered lab projection owned and disposed here; never used for writes.</param>
    /// <returns>Completes when all mapped rows can be materialized without tracking or exporting their contents.</returns>
    /// <remarks>Reflection selects a closed generic reader for each compatibility model type.</remarks>
    private static async Task CheckRowsAsync(DbContext db)
    {
        await using var context = db;
        foreach (var entity in db.Model.GetEntityTypes())
        {
            var read = typeof(PostgreSqlHostTests).GetMethod(nameof(ConsumeAsync),
                BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(entity.ClrType);
            await (Task)read.Invoke(null, [db])!;
        }
    }

    /// <summary>Streams a single table through the live converters.</summary>
    /// <typeparam name="T">Mapped runtime entity, not the migration model.</typeparam>
    /// <param name="db">Borrowed operation-local context on the isolated host clone.</param>
    /// <returns>Completion only; no private values leave the test.</returns>
    private static async Task ConsumeAsync<T>(DbContext db) where T : class
    {
        await foreach (var _ in db.Set<T>().AsNoTracking().AsAsyncEnumerable()) { }
    }

    /// <summary>Exercises real receiver, scheduler, outbox and financial operations against the leased server.</summary>
    /// <param name="services">Validated application service provider after Kestrel startup.</param>
    /// <param name="storage">Private PostgreSQL binding shared by the factories, legacy helpers and logger.</param>
    /// <param name="telegram">Local receiver transport with one synthetic command per bot.</param>
    /// <returns>Completes only after readiness, both updates, idempotent posting and backup acknowledgement.</returns>
    /// <remarks>Eight submissions of each receipt must produce just one credit and one debit in toman.</remarks>
    private static async Task VerifyHostAsync(IServiceProvider services, PostgreSqlHostStorage storage, LocalTelegram telegram)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await storage.AcquireAsync());
        Assert.True(services.GetServices<IHostedService>().Count() >= 20);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        var challenge = $"{Environment.ProcessId}:{Guid.NewGuid():N}";
        await File.WriteAllTextAsync("Data/.release-request", challenge, token);
        var workflows = services.GetRequiredService<UserDbContextFactory>();
        await using var db = workflows.CreateDbContext();
        Assert.True(db.Database.IsNpgsql());
        await using var legacy = new UserDbContext();
        Assert.True(legacy.Database.IsNpgsql());
        await using var logs = new PostgreSqlLogStore(storage.Source);
        var before = await logs.ReadBackupAsync();
        var schedule = services.GetRequiredService<PostgreSqlBackupSchedule>();
        Assert.Null(schedule.Claim());
        Assert.True(services.GetRequiredService<TelegramLogDispatcher>().EnqueueDurable(
            new TelegramLogItem(TelegramLogDeliveryKind.Payment, "lab", "lab-owned", "-1001000000002", "-1001000000001")));
        Assert.True(schedule.Change(schedule.Current.Revision, "now"));
        while (!File.Exists("Data/.release-ready")) await Task.Delay(100, token);
        Assert.StartsWith(challenge + " " + ReleaseReadiness.Identity(), await File.ReadAllTextAsync("Data/.release-ready", token));
        foreach (var bot in new[] { "lab-owned", "lab-tenant" })
        {
            Assert.True(services.GetRequiredService<MultiBotHostedService>().HasLiveReceiver(bot));
            while (!await db.TelegramUpdateInbox.AnyAsync(x => x.BotId == bot && x.TelegramUserId == Actor &&
                x.UpdateId == 8787 && x.Status == "completed", token)) await Task.Delay(100, token);
            var notices = services.GetRequiredService<ReleaseNoticeStore>();
            Assert.True(await notices.ClaimAsync(bot, Actor, "9.9.9", true, token));
            Assert.False(await notices.ClaimAsync(bot, Actor, "9.9.9", true, token));
            await notices.CompleteAsync(bot, Actor, "9.9.9", true, token);
        }
        var inbox = services.GetRequiredService<TelegramUpdateInboxStore>();
        Assert.NotNull(await inbox.FindPreviousLaneExecutionAsync(long.MaxValue, "lab-owned", Actor,
            DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow, token));
        await CheckConcurrentClaimsAsync(workflows, token);
        var reports = await services.GetRequiredService<UsageAnalyticsService>().GetTenantWeeklyReportsAsync(
            new DateTime(2026, 3, 21), [new TenantWeeklyReportTarget("lab-tenant", 8123456789191)], token);
        Assert.Single(reports);
        var barrier = services.GetRequiredService<Adminbot.Persistence.Background.DailyReminderJournal>();
        var claims = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            barrier.ClaimAsync(new DateOnly(2026, 3, 21), "lab-owned", Actor, [1234], token)));
        Assert.Single(claims.SelectMany(values => values));
        var wallet = services.GetRequiredService<CredentialsStore>();
        await wallet.AddEmptyUser(Actor);
        await wallet.SaveUserStatus(new CredUser { TelegramUserId = Actor, Username = "labXfixtureQP513" });
        Assert.Empty(await wallet.FindUsersByUsernameAsync("lab_fixtureQP513", token));
        await wallet.SaveUserStatus(new CredUser { TelegramUserId = Actor, Username = "lab_fixtureQP513" });
        Assert.True((await wallet.FindUsersByUsernameAsync("Lab_FixtureQP513", token)).Single().TelegramUserId == Actor);
        Assert.Equal(0, await wallet.GetAccountBalance(Actor));
        var credits = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            wallet.AddFund(Actor, 100000, "lab:host:credit", "lab-owned")));
        Assert.All(credits, credit => Assert.True(credit));
        var debits = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            wallet.TryDebitWalletIfSufficientAsync(Actor, 25000, "lab:host:debit", "lab-owned", token)));
        Assert.All(debits, receipt => Assert.NotNull(receipt));
        Assert.Equal(75000, await wallet.GetAccountBalance(Actor));
        while ((await logs.ReadBackupAsync()).Covered <= before.Requested || (await logs.GetCountsAsync()).Pending != 0)
            await Task.Delay(100, token);
        Assert.True(telegram.Documents == 1 && telegram.Messages >= 3);
        Assert.NotNull(schedule.Current.LastUtc);
        // A scheduled snapshot must not depend on an intervening wallet event.
        var covered = (await logs.ReadBackupAsync()).Covered;
        Assert.True(schedule.Change(schedule.Current.Revision, "now"));
        while ((await logs.ReadBackupAsync()).Covered <= covered) await Task.Delay(100, token);
        Assert.Equal(2, telegram.Documents);
        Assert.False(schedule.Current.Failed);
        Assert.False(services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested);
    }

    /// <summary>Proves admission waits before a second workflow can check an absent reservation.</summary>
    /// <param name="factory">Host workflow factory; each caller uses its own connection.</param>
    /// <param name="token">Bounded local deadline; no Telegram work is submitted.</param>
    /// <returns>Completes after the waiting transaction obtains its own writer turn.</returns>
    /// <remarks>The two contexts must not share a tracker or rely on a failed insert to detect a competing claim.</remarks>
    private static async Task CheckConcurrentClaimsAsync(UserDbContextFactory factory, CancellationToken token)
    {
        await using var first = factory.CreateDbContext();
        await using var second = factory.CreateDbContext();
        await second.Database.OpenConnectionAsync(token);
        await using var tx = await first.Database.BeginTransactionAsync(token);
        var waiting = second.Database.BeginTransactionAsync(token);
        await Task.Delay(100, token);
        Assert.False(waiting.IsCompleted);
        await tx.CommitAsync(token);
        await using var admitted = await waiting;
        await admitted.CommitAsync(token);
    }

    /// <summary>Provides two independent fake polling streams and consumes no customer data or documents.</summary>
    private sealed class LocalTelegram : HttpMessageHandler
    {
        /// <summary>One update per owned and tenant identity, even after repeated long polls.</summary>
        private readonly System.Collections.Concurrent.ConcurrentDictionary<long, bool> sent = new();

        /// <summary>Count of simulated document responses.</summary>
        internal int Documents;

        /// <summary>Count of text acknowledgements including the financial log.</summary>
        internal int Messages;

        /// <inheritdoc/>
        /// <remarks>Exercise the production SDK and polling loop while sending no network requests.</remarks>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var tenant = path.Contains("7654321988:", StringComparison.Ordinal);
            var id = tenant ? 7654321988L : 7654321987L;
            var user = tenant ? "lab_tenant_bot" : "lab_owned_bot";
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var chat = new { id = Actor, type = "private", first_name = "Lab" };
            object result = true;
            switch (path.Split('/')[^1].ToLowerInvariant())
            {
                case "getme":
                    result = new { id, is_bot = true, first_name = "Lab", username = user };
                    break;
                case "getwebhookinfo":
                    result = new { url = "", has_custom_certificate = false, pending_update_count = 0 };
                    break;
                case "getupdates":
                    await Task.Delay(100, cancellationToken);
                    result = sent.TryAdd(id, true) ? new object[] { new { update_id = 8787, message = new
                    {
                        message_id = 1, date = now, chat, from = new { id = Actor, is_bot = false, first_name = "Lab" },
                        text = "/start", entities = new[] { new { type = "bot_command", offset = 0, length = 6 } }
                    } } } : Array.Empty<object>();
                    break;
                case "senddocument":
                    Assert.False(tenant);
                    await request.Content!.CopyToAsync(Stream.Null, cancellationToken);
                    Interlocked.Increment(ref Documents);
                    result = new { message_id = 4, date = now, chat };
                    break;
                case "sendmessage":
                    Interlocked.Increment(ref Messages);
                    result = new { message_id = 3, date = now, chat, text = "ok" };
                    break;
            }
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { ok = true, result }),
                    Encoding.UTF8, "application/json")
            };
        }
    }
}
