using System.Net;
using System.Text;
using Adminbot.Domain;
using Adminbot.Persistence.Background;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Telegram.Bot;
using Xunit;

public sealed partial class ConcurrencyTests
{
    /// <summary>Loopback-only XUI list/detail pair and captured Telegram transport, with real SQLite and worker scopes.</summary>
    /// <remarks>List deliberately omits comments. Two bots are known to the host but only one started this user.</remarks>
    private sealed class ReminderHost : HttpMessageHandler, IAsyncDisposable
    {
        private readonly WebApplication _panel;
        private readonly Databases _files;
        private readonly BotContextAccessor _contexts = new();
        private IConfiguration _config = null!;
        private XuiV3PurchaseService _plans = null!;
        private BotRegistry _registry = null!;
        private BotClientProvider _bots = null!;

        /// <summary>Current synthetic clients, with no persisted customer data.</summary>
        public List<XuiV3Client> Clients { get; } = [];
        /// <summary>Private message requests, including explicit failures, captured before fake acknowledgement.</summary>
        public List<(string Route, JObject Body)> Sends { get; } = [];
        /// <summary>Client id whose read-only detail lookup should fail.</summary>
        public int Missing { get; set; }
        /// <summary>HTTP status to return for the next Telegram operation only.</summary>
        public int Failure { get; set; }
        /// <summary>Read-only request count excluding client lists.</summary>
        public int Reads { get; private set; }
        /// <summary>Number of attempted panel writes; always expected to remain zero.</summary>
        public int Mutations { get; private set; }
        /// <summary>Delivery bot from the verified detail, independent of any missing list metadata.</summary>
        public string Origin { get; set; } = "shop";

        /// <summary>Changes the registered tenant owner without changing the numeric bot identity after admission.</summary>
        /// <remarks>Simulates a store transfer while the server is offline; no token or key is replaced.</remarks>
        public void TransferShop() => _registry.GetById("shop").OwnerTelegramUserId = 83;

        /// <summary>Constructs a disposable fixture without opening any external connection.</summary>
        /// <param name="files">Per-test databases with no production records.</param>
        /// <remarks>Only the loopback port assigned by the OS is used. StartAsync seeds the actor after binding.</remarks>
        public ReminderHost(Databases files)
        {
            _files = files;
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            _panel = builder.Build();
            _panel.Run(RespondAsync);
        }

        /// <summary>Serves the list and nested detail contract without accepting writes.</summary>
        /// <param name="context">One loopback HTTP request, containing only synthetic account data.</param>
        /// <returns>Completes after the response body is sent or a write is explicitly refused.</returns>
        /// <remarks>The user comment includes a newline and HTML metacharacters to verify single encoding.</remarks>
        private async Task RespondAsync(HttpContext context)
        {
            if (context.Request.Method != "GET")
            {
                Mutations++;
                context.Response.StatusCode = 405;
                return;
            }

            var path = context.Request.Path.Value!;
            JToken response;
            if (path.EndsWith("/list", StringComparison.Ordinal))
                response = JArray.FromObject(Clients);
            else
            {
                Reads++;
                var client = Clients.Single(c => path.EndsWith("/get/" + c.Email, StringComparison.Ordinal));
                if (client.Id == Missing)
                {
                    await context.Response.WriteAsync("{\"success\":false}");
                    return;
                }

                var detail = JObject.FromObject(client);
                detail["comment"] = JsonConvert.SerializeObject(new
                {
                    TelegramUserId = 42, CreatedByBotId = Origin, UserComment = $"حساب {client.Id}\n<خانه> & ⭐"
                });
                response = new JObject { ["client"] = detail, ["inboundIds"] = JArray.FromObject(client.InboundIds) };
            }
            await context.Response.WriteAsync(new JObject { ["success"] = true, ["obj"] = response }.ToString(Formatting.None));
        }

        /// <summary>Seeds one eligible tenant user and builds both worker adapters against the synthetic HTTP server.</summary>
        /// <returns>Completes with a reusable store and newly created worker instances for each subsequent scan.</returns>
        /// <remarks>The configured owned default must never receive the tenant account. All Telegram calls are intercepted.</remarks>
        public async Task StartAsync()
        {
            await _panel.StartAsync();
            _config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["XuiApiVersionMode"] = "v3", ["XuiV3ApiToken"] = "fixture-only", ["XuiV3ApiBaseUrl"] = _panel.Urls.Single(),
                ["XuiV3ServicePlansPath"] = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Data/xui-v3-service-plans.json")),
                ["Bots:0:Id"] = BotContextAccessor.DefaultBotId, ["Bots:0:Token"] = "123:owned",
                ["Bots:1:Id"] = "shop", ["Bots:1:Token"] = "456:tenant", ["Bots:1:Type"] = BotInstanceTypes.Tenant,
                ["Bots:1:OwnerTelegramUserId"] = "42",
                ["AccountExpiryReminderDays:0"] = "3", ["VolumeExpirationReminderEnabled"] = "true",
                ["BroadcastDelayMs"] = "50", ["UserActivityLogEnabled"] = "false"
            }).Build();
            _plans = new XuiV3PurchaseService(_config, _files.Users);
            _registry = new BotRegistry(_config);
            _bots = new BotClientProvider(_registry, bot => new TelegramBotClient(
                new TelegramBotClientOptions(bot.Token) { RetryCount = 0 }, new HttpClient(this, disposeHandler: false)));
            await new CredentialsStore(_files.Credentials).AddEmptyUser(42);
            await using var db = _files.Users.CreateDbContext();
            db.BotUserStates.Add(new BotUserState { BotId = "shop", TelegramUserId = 42 });
            await db.SaveChangesAsync();
        }

        /// <summary>Appends a synthetic account with exact integer byte ratios and a three-day Tehran expiry.</summary>
        /// <param name="id">Test-only positive panel client id, unique per list.</param>
        /// <param name="used">Consumed percentage from zero to one hundred.</param>
        /// <returns>The mutable list row, used only by the simulated panel.</returns>
        /// <remarks>No account creation HTTP request or wallet state is involved.</remarks>
        public XuiV3Client Add(int id, int used)
        {
            var row = new XuiV3Client
            {
                Id = id, Uuid = Guid.NewGuid().ToString(), Email = $"test-{id}", TgId = 42, TotalGB = 100_000,
                Enable = true, ExpiryTime = DateTimeOffset.UtcNow.AddDays(3).ToUnixTimeMilliseconds(),
                InboundIds = _plans.GetEnabledServices().First().InboundIds,
                Traffic = new XuiV3ClientTraffic { Down = used * 1000, Enable = true }
            };
            Clients.Add(row);
            return row;
        }

        /// <summary>Runs a fresh volume worker using only committed state from prior scans.</summary>
        /// <returns>Completes after the actual cycle, recipient checks and any fake Telegram acknowledgement.</returns>
        /// <remarks>Reconstructing both store and worker prevents in-memory flags from satisfying restart assertions.</remarks>
        public async Task VolumeAsync()
        {
            using var worker = new XuiV3VolumeExpirationReminderService(_config, _bots, _registry, _contexts,
                new CredentialsStore(_files.Credentials), _plans,
                new XuiV3VolumeReminderStateStore(_files.Users, _config, NullLogger<XuiV3VolumeReminderStateStore>.Instance),
                NullLogger<XuiV3VolumeExpirationReminderService>.Instance);
            await worker.RunScanAsync(_config.Get<AppConfig>()!, default);
        }

        /// <summary>Starts one daily scan without starting the real timer.</summary>
        /// <returns>Completes after the current synthetic owner groups have been handled.</returns>
        /// <remarks>A fresh worker and journal share only the committed SQLite barrier.</remarks>
        public async Task DailyAsync()
        {
            using var worker = new XuiV3AccountExpiryReminderService(_config, _bots, _registry, _contexts,
                new CredentialsStore(_files.Credentials), _plans, new DailyReminderJournal(_files.Users.CreateDbContext));
            await worker.RunReminderAsync(default);
        }

        /// <summary>Constructs the real broadcast adapter with the fixture's pinned bot clients and disposable store.</summary>
        /// <param name="clock">Clock advanced between individual broadcast turns, never used for live scheduling.</param>
        /// <returns>An unstarted worker owned and disposed by the test.</returns>
        /// <remarks>Every call receives an independent durable store and no background timer.</remarks>
        public BroadcastManager Broadcast(BackgroundTestClock clock) => new(_bots, _config,
            NullLogger<BroadcastManager>.Instance, _registry, new BroadcastOutbox(_files.Users.CreateDbContext, clock));

        /// <summary>Captures the SDK request and returns a deterministic acknowledgement or rejection.</summary>
        /// <param name="request">Synthetic bot request intercepted in memory, never sent to a remote Telegram server.</param>
        /// <param name="cancellationToken">Test worker shutdown signal for reading JSON.</param>
        /// <returns>A local HTTP response with a valid message id or the injected error.</returns>
        /// <remarks>Records only a symbolic destination and test-only payload. No token is recorded.</remarks>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var payload = JObject.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var route = request.RequestUri!.AbsolutePath.Contains("456:", StringComparison.Ordinal) ? "shop" : "owned";
            Sends.Add((route, payload));
            int status = Failure;
            Failure = 0;
            var result = status == 0
                ? new { ok = true, result = new { message_id = Sends.Count, date = 1, chat = new { id = 42, type = "private" } } } as object
                : new { ok = false, error_code = status, description = "synthetic parse failure", parameters = new { retry_after = 0 } };
            return new HttpResponseMessage(status == 0 ? HttpStatusCode.OK : (HttpStatusCode)status)
            {
                Content = new StringContent(JsonConvert.SerializeObject(result), Encoding.UTF8, "application/json")
            };
        }

        /// <summary>Releases clients and closes only this test's loopback listener.</summary>
        /// <returns>Completes after all local HTTP resources have been disposed.</returns>
        public async ValueTask DisposeAsync()
        {
            _bots?.Dispose();
            await _panel.DisposeAsync();
            Dispose();
        }
    }

    /// <summary>A store transfer must not authorize sending an old owner's content from the new owner's bot.</summary>
    /// <returns>Completes after the stale recipient turn is rejected without a Telegram call.</returns>
    /// <remarks>Matching token identity alone cannot prove the sender still belongs to the requesting tenant.</remarks>
    [Fact]
    public async Task Broadcast_resumed_after_store_transfer_rejects_the_old_audience()
    {
        using var files = new Databases();
        await using var host = new ReminderHost(files);
        await host.StartAsync();
        var clock = new BackgroundTestClock();
        using var first = host.Broadcast(clock);
        var job = await first.EnqueueAsync([21], new BroadcastManager.BroadcastItem { Text = "synthetic" },
            42, 12, 42, 11, senderBotId: "shop");
        host.TransferShop();
        using var other = host.Broadcast(clock);
        Assert.True(await other.ProcessNextAsync(default));
        Assert.Empty(host.Sends);
        Assert.Equal(1, (await other.GetJobAsync(job.Id, default)).Failed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => other.EnqueueAsync([21],
            new BroadcastManager.BroadcastItem { Text = "synthetic" }, 42, 14, 42, 13, senderBotId: "shop"));
    }

    /// <summary>Competing panel snapshots may move an account between recipients without resetting its quota cycle.</summary>
    /// <returns>Completes after proving only the new owner can acquire the outstanding threshold.</returns>
    /// <remarks>The earlier candidate was eligible when scanned, not when Telegram delivery was attempted.</remarks>
    [Fact]
    public async Task Reminder_claim_refuses_a_superseded_recipient_in_the_same_cycle()
    {
        using var files = new Databases();
        var store = new XuiV3VolumeReminderStateStore(files.Users, new ConfigurationBuilder().Build(),
            NullLogger<XuiV3VolumeReminderStateStore>.Instance);
        var now = DateTime.UtcNow;
        var old = Assert.Single(await store.ReconcileAsync("test", [new XuiV3VolumeReminderObservation
        {
            ClientId = 1, Email = "same", TelegramUserId = 42, TotalBytes = 100, UsedBytes = 90,
            HighestReachedThreshold = 90, IsEligible = true
        }], now, default));
        var current = Assert.Single(await store.ReconcileAsync("test", [new XuiV3VolumeReminderObservation
        {
            ClientId = 1, Email = "same", TelegramUserId = 83, TotalBytes = 100, UsedBytes = 90,
            HighestReachedThreshold = 90, IsEligible = true
        }], now, default));
        Assert.Equal(current.CycleNumber, old.CycleNumber);
        Assert.False(await store.TryClaimAsync(old, now, default));
        Assert.True(await store.TryClaimAsync(current, now, default));
    }

    /// <summary>A contradictory panel list must not select a duplicate identity or block unrelated deliveries.</summary>
    /// <param name="daily">True for calendar expiry; false for a usage warning in the same simulated tenant.</param>
    /// <returns>Completes after verifying the single unambiguous account was enriched and delivered.</returns>
    /// <remarks>Both duplicated rows share an id and disagree on email and UUID. Neither may win by list order.</remarks>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reminder_ignores_conflicting_list_id_but_sends_healthy_peer(bool daily)
    {
        using var files = new Databases();
        await using var host = new ReminderHost(files);
        await host.StartAsync();
        host.Add(1, 90);
        host.Add(1, 90).Email = "conflict";
        host.Add(2, 90);
        if (daily) await host.DailyAsync();
        else await host.VolumeAsync();
        var body = Assert.Single(host.Sends).Body.Value<string>("text");
        Assert.Contains("test-2", body);
        Assert.DoesNotContain("test-1", body);
        Assert.DoesNotContain("conflict", body);
        Assert.Equal(1, host.Reads);
    }

    /// <summary>A 79-to-99 jump with failed detail and a cold restart sends just the verified final threshold to the correct store.</summary>
    /// <returns>Completes after checking the real nested detail contract, escaped comment, renewal callback and stored suppression.</returns>
    /// <remarks>No customer comment is persisted and no failed enrichment consumes a threshold.</remarks>
    [Fact]
    public async Task Reminder_missing_detail_then_final_after_restart_stays_on_original_route()
    {
        using var files = new Databases();
        await using var host = new ReminderHost(files);
        await host.StartAsync();
        var account = host.Add(12, 79);
        await host.VolumeAsync();
        Assert.Equal(0, host.Reads);
        account.Traffic!.Down = 99_000;
        account.Enable = false;
        host.Missing = 12;
        await host.VolumeAsync();
        Assert.Empty(host.Sends);
        await using var db = files.Users.CreateDbContext();
        Assert.Equal(0, (await db.XuiV3VolumeReminderStates.AsNoTracking().SingleAsync()).HighestHandledThreshold);
        host.Missing = 0;
        await host.VolumeAsync();
        await host.VolumeAsync();
        var sent = Assert.Single(host.Sends);
        Assert.Equal("shop", sent.Route);
        Assert.Contains("پایان حجم اکانت", sent.Body.Value<string>("text"));
        Assert.Contains("حساب 12 &lt;خانه&gt; &amp; ⭐", sent.Body.Value<string>("text"));
        Assert.Equal(XuiV3PurchaseCallbacks.AccountRenew(12, 0),
            sent.Body.SelectToken("reply_markup.inline_keyboard[0][0].callback_data")!.ToString());
        Assert.Equal(99, (await db.XuiV3VolumeReminderStates.AsNoTracking().SingleAsync()).HighestHandledThreshold);
        Assert.Equal(0, host.Mutations);
    }

    /// <summary>The daily job defers a missing comment, does not use a default bot for a missing tenant, and deduplicates across restarts.</summary>
    /// <returns>Completes after a grouped delivery followed by the one recovered detail in a separate message.</returns>
    /// <remarks>One failed detail must not prevent other accounts of the same customer receiving the right comments.</remarks>
    [Fact]
    public async Task Reminder_daily_groups_only_enriched_accounts_and_preserves_durable_suppression()
    {
        using var files = new Databases();
        await using var host = new ReminderHost(files);
        await host.StartAsync();
        host.Add(10, 40);
        host.Add(11, 50);
        host.Add(12, 79);
        host.Add(13, 100);
        host.Add(14, 5).ExpiryTime = long.MaxValue;
        host.Missing = 12;
        host.Origin = "missing";
        await host.DailyAsync();
        Assert.Empty(host.Sends);
        host.Origin = "shop";
        await host.DailyAsync();
        var first = Assert.Single(host.Sends);
        Assert.Equal("shop", first.Route);
        var message = first.Body.Value<string>("text")!;
        Assert.Contains("اکانت‌های زیر", message);
        Assert.Contains("حساب 10 &lt;خانه&gt; &amp; ⭐", message);
        Assert.Contains("حساب 11 &lt;خانه&gt; &amp; ⭐", message);
        Assert.DoesNotContain("test-12", message);
        Assert.DoesNotContain("test-13", message);
        host.Missing = 0;
        await host.DailyAsync();
        await host.DailyAsync();
        Assert.Equal(2, host.Sends.Count);
        Assert.Contains("حساب 12", host.Sends[1].Body.Value<string>("text"));
        Assert.DoesNotContain("test-10", host.Sends[1].Body.Value<string>("text"));
        await using var db = files.Users.CreateDbContext();
        Assert.Equal(3, await db.Set<DailyReminderReceipt>().CountAsync());
        Assert.Equal(0, host.Mutations);
    }

    /// <summary>Telegram server errors can follow an accepted send; only a definite rate rejection authorizes another attempt.</summary>
    /// <param name="daily">True exercises the time worker and false the volume worker.</param>
    /// <param name="error">One synthetic HTTP error before all subsequent operations would succeed.</param>
    /// <param name="requests">Expected total transport requests across two freshly constructed workers.</param>
    /// <returns>Completes after checking that no retry is triggered by restart or by an ambiguous response.</returns>
    /// <remarks>Neither a temporary API rejection nor an acknowledgement loss ever changes a panel account.</remarks>
    [Theory]
    [InlineData(true, 500, 1)]
    [InlineData(false, 500, 1)]
    [InlineData(true, 429, 2)]
    [InlineData(false, 429, 2)]
    public async Task Reminder_only_an_explicit_flood_wait_allows_repeat(bool daily, int error, int requests)
    {
        using var files = new Databases();
        await using var host = new ReminderHost(files) { Failure = error };
        await host.StartAsync();
        host.Add(15, 80);
        for (var i = 0; i < 2; i++)
        {
            if (daily) await host.DailyAsync();
            else await host.VolumeAsync();
        }
        Assert.Equal(requests, host.Sends.Count);
        Assert.All(host.Sends, attempt => Assert.Equal("shop", attempt.Route));
        Assert.Equal(0, host.Mutations);
    }

    /// <summary>Actual bot adapters preserve the pin across restarts and only fall back after explicit markup rejection.</summary>
    /// <param name="error">Synthetic Telegram error for the first attempt; zero means an acknowledgement.</param>
    /// <param name="attempts">Expected recipient requests before the separate owner status edit and summary.</param>
    /// <returns>Completes after checking routes, counters and an idle third restart.</returns>
    /// <remarks>Repeated confirmation cannot substitute another audience or double-send to the same chat.</remarks>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(400, 2)]
    [InlineData(500, 1)]
    [InlineData(403, 1)]
    [InlineData(429, 2)]
    public async Task Broadcast_transport_uses_tenant_once_and_reports_to_owned_bot(int error, int attempts)
    {
        using var files = new Databases();
        var clock = new BackgroundTestClock();
        await using var host = new ReminderHost(files) { Failure = error };
        await host.StartAsync();
        using var initial = host.Broadcast(clock);
        var template = new BroadcastManager.BroadcastItem { Text = "synthetic" };
        var job = await initial.EnqueueAsync([21, 21, -1], template, 42, 12, 42, 11, senderBotId: "shop");
        var duplicate = await initial.EnqueueAsync([22], template, 42, 12, 42, 11, senderBotId: "shop");
        Assert.Equal(job.Id, duplicate.Id);
        Assert.True(await initial.ProcessNextAsync(default));
        clock.Advance(TimeSpan.FromSeconds(5));
        using var other = host.Broadcast(clock);
        if (error == 429)
        {
            Assert.True(await other.ProcessNextAsync(default));
            clock.Advance(TimeSpan.FromSeconds(5));
        }
        Assert.True(await other.ProcessNextAsync(default));
        Assert.False(await other.ProcessNextAsync(default));
        var result = await other.GetJobAsync(job.Id, default);
        Assert.Equal(1, result.Processed);
        Assert.Equal(error == 500 ? 1 : 0, result.Uncertain);
        Assert.Equal(error == 403 ? 1 : 0, result.Blocked);
        Assert.Equal(error == 400 ? 1 : 0, result.MarkdownFallbackSent);
        Assert.Equal(error is 500 or 403 ? 0 : 1, result.Sent);
        Assert.NotNull(result.CompletedAtUtc);
        Assert.Equal(attempts + 2, host.Sends.Count);
        Assert.All(host.Sends.Take(attempts), request =>
        {
            Assert.Equal("shop", request.Route);
            Assert.Equal(21, request.Body.Value<long>("chat_id"));
        });
        Assert.All(host.Sends.Skip(attempts), request => Assert.Equal("owned", request.Route));
    }
}
