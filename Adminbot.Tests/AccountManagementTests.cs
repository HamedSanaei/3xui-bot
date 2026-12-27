using System.Net;
using System.Text;
using Adminbot.Application.Accounts;
using Adminbot.Domain;
using Adminbot.Domain.Access;
using Adminbot.Domain.Accounts;
using Adminbot.Domain.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.ReplyMarkups;
using Xunit;

/// <summary>Exercises management rights independently of a customer's ability to pay for another account.</summary>
public sealed class AccountManagementTests
{
    /// <summary>Either legacy owner source works, but contradictions, missing scopes and other stores cannot grant access.</summary>
    [Fact]
    public void Only_the_customer_in_the_current_scope_can_manage()
    {
        var tenant = new AccountAccess(new("store-a", 42), BotOwnershipKind.Tenant);
        var owned = tenant with { Kind = BotOwnershipKind.Owned };
        Assert.True(owned.CanManage(new(42, null, "store-b")));
        Assert.True(tenant.CanManage(new(0, 42, "STORE-A")));
        Assert.True(tenant.CanManage(new(42, null, null)));
        Assert.False(tenant.CanManage(new(42, null, "store-b")));
        Assert.False(owned.CanManage(new(42, 99, "store-a")));
        Assert.False(tenant.CanManage(new(99, 42, "store-a")));
        Assert.False(default(AccountAccess).CanManage(new(42, null, null)));
        Assert.False((owned with { Kind = BotOwnershipKind.SalesAssistant }).CanManage(new(42, null, null)));
    }

    /// <summary>A restart preserves the binding but another panel, actor, action or incarnation must not.</summary>
    [Fact]
    public void Button_binds_exact_route_owner_bot_and_panel_identity()
    {
        var proof = Proof();
        var signed = proof.Bind("x3:asacct:dis:2147483647:2147483647")!;
        Assert.InRange(Encoding.UTF8.GetByteCount(signed), 1, 64);
        Assert.DoesNotContain("secret", signed);
        Assert.True(Proof().Accepts(signed));
        Assert.False(Proof(panel: "other").Accepts(signed));
        Assert.False(Proof(sender: 45).Accepts(signed));
        Assert.False(Proof(bot: "other").Accepts(signed));
        Assert.False(Proof(id: 15).Accepts(signed));
        Assert.False(Proof(uuid: "other").Accepts(signed));
        Assert.False(Proof(created: 234).Accepts(signed));
        Assert.False(Proof(email: "other").Accepts(signed));
        Assert.False(proof.Accepts(signed.Replace(":dis:", ":en:", StringComparison.Ordinal)));
        Assert.False(proof.Accepts(signed + ":more"));
        Assert.False(proof.Accepts(null));
        Assert.False(proof.Accepts("x3:asacct:dis:2147483647:2147483647"));
        Assert.Null(proof.Bind(new string('x', 42)));
        Assert.Null(Proof(secret: "").Bind("x3:acfg:14"));
        Assert.Null(Proof(sender: 42, owner: 19).Bind("x3:acfg:14"));
        Assert.Null(Proof(uuid: "", created: 0).Bind("x3:acfg:14"));
        var legacy = Proof(uuid: "", created: 0, credential: "private");
        Assert.True(legacy.Accepts(legacy.Bind("x3:acfg:14")));
        Assert.False(Proof(uuid: "", created: 0, credential: "new").Accepts(legacy.Bind("x3:acfg:14")));
    }

    /// <summary>Constructs a synthetic proof with one independently replaceable identity component.</summary>
    /// <param name="panel">Synthetic server fingerprint.</param>
    /// <param name="bot">Internal bot id.</param>
    /// <param name="sender">Authenticated Telegram id.</param>
    /// <param name="id">Positive XUI client number.</param>
    /// <param name="uuid">Synthetic private client identity or empty for legacy.</param>
    /// <param name="created">Panel creation marker in milliseconds.</param>
    /// <param name="email">Synthetic account name.</param>
    /// <param name="secret">Fixture credential, empty for the unavailable-key case.</param>
    /// <param name="owner">Optional explicit panel owner id, otherwise the sender.</param>
    /// <param name="credential">Optional legacy protocol credential.</param>
    /// <returns>Detached verifier for a single test target.</returns>
    /// <remarks>No real credentials or external services are used.</remarks>
    private static AccountActionProof Proof(string panel = "panel", string bot = "owned", long sender = 42,
        int id = 14, string uuid = "secret-uuid", long created = 123, string email = "secret-name",
        string secret = "secret-key", long? owner = null, string? credential = null) =>
        new(new(new(bot, sender), BotOwnershipKind.Owned), new AccountOwnership(owner ?? sender, null, null),
            panel, secret, id, email, uuid, created, credential, null);

    /// <summary>The real list and search keyboards lead to the same authorized operations in both bot families.</summary>
    /// <param name="tenant">True for the creating storefront, false for the platform bot.</param>
    /// <param name="search">True for a search page, false for the full list.</param>
    /// <returns>Completes after exercising the Telegram dispatcher and loopback panel.</returns>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Both_sources_share_the_same_live_management_boundary(bool tenant, bool search)
    {
        await using var fixture = new PanelFixture();
        await fixture.StartAsync();
        using var scope = fixture.Enter(tenant ? "store-a" : "owned", tenant);
        var view = fixture.Flow.BuildAccountListKeyboard([fixture.Client], 42, 1, 3, search)
            .InlineKeyboard.First().Single().CallbackData!;
        await fixture.ClickAsync(view);
        var card = fixture.Buttons();
        var prefix = search ? "x3:as" : "x3:a";
        var config = card.Single(x => x.StartsWith("x3:acfg:", StringComparison.Ordinal));
        var ask = card.Single(x => x.StartsWith(prefix + "delask:", StringComparison.Ordinal));
        Assert.Contains(card, x => x.StartsWith(prefix + "ch:", StringComparison.Ordinal));
        Assert.Contains(card, x => x.StartsWith(prefix + "com:", StringComparison.Ordinal));
        var toggle = card.Single(x => x.StartsWith(search ? "x3:asacct:dis:" : "x3:acct:dis:", StringComparison.Ordinal));
        Assert.All(card, x => Assert.InRange(Encoding.UTF8.GetByteCount(x), 1, 64));

        await fixture.ClickAsync(config);
        Assert.Equal(1, fixture.ConfigReads);
        Assert.Contains("fixture-config", fixture.LastText);
        await fixture.ClickAsync(ask);
        var confirm = fixture.Buttons().Single(x => x.StartsWith(prefix + "del:", StringComparison.Ordinal));

        // Neither rewriting the first click nor forwarding an otherwise valid button may reach a mutation.
        await fixture.ClickAsync(ask.Replace("delask", "del", StringComparison.Ordinal));
        await fixture.ClickAsync(toggle.Replace(":dis:", ":en:", StringComparison.Ordinal));
        await fixture.ClickAsync("x3:adel:14:1");
        await fixture.ClickAsync(XuiV3PurchaseCallbacks.AccountConfigs(14));
        await fixture.ClickAsync(config + ":more");
        await fixture.ClickAsync(config, sender: 55);
        await fixture.ClickAsync(config, chat: 55);
        using (fixture.Enter("other", tenant))
            await fixture.ClickAsync(config);
        if (tenant)
        {
            fixture.DetailOrigin = "other";
            await fixture.ClickAsync(config);
            fixture.DetailOrigin = "store-a";
        }

        fixture.DetailUuid = "replacement";
        await fixture.ClickAsync(config);
        await fixture.ClickAsync(confirm);
        fixture.DetailUuid = null;
        fixture.Client.Uuid = "replacement";
        await fixture.ClickAsync(config);
        await fixture.ClickAsync(confirm);
        fixture.Client.Uuid = "fixture-uuid";
        fixture.Client.Extra!["createdAt"] = 456;
        await fixture.ClickAsync(confirm);
        await fixture.ClickAsync(config);
        fixture.Client.Extra["createdAt"] = 123;
        fixture.Client.TgId = 99;
        await fixture.ClickAsync(config);
        await fixture.ClickAsync(confirm);
        Assert.Equal(1, fixture.ConfigReads);
        Assert.Equal(0, fixture.Posts);

        // The original, untampered toggle still works after restoring exactly the selected identity.
        fixture.Client.TgId = 42;
        await fixture.ClickAsync(toggle);
        Assert.Equal(1, fixture.Posts);
        Assert.Contains(fixture.Buttons(), x => x.StartsWith(search ? "x3:asacct:en:14:1:" : "x3:acct:en:14:1:", StringComparison.Ordinal));
    }

    /// <summary>Both callback sources report an ambiguous toggle and offer navigation without repeating the write.</summary>
    /// <param name="search">True for the search menu, false for the account list.</param>
    /// <returns>Completes after checking the request count and the safe user response.</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Uncertain_toggle_is_never_replayed(bool search)
    {
        await using var fixture = new PanelFixture { InterruptUpdate = true };
        await fixture.StartAsync();
        using var scope = fixture.Enter("owned", false);
        var toggle = fixture.Flow.BuildAccountDetailsKeyboard(fixture.Client, 42, 0, false, search)
            .InlineKeyboard.SelectMany(x => x).Single(x => x.CallbackData!.Contains(":dis:", StringComparison.Ordinal));
        await fixture.ClickAsync(toggle.CallbackData!);
        Assert.Equal(1, fixture.Posts);
        Assert.Contains("نتیجهٔ تغییر وضعیت مشخص نیست", fixture.LastText);
        Assert.DoesNotContain(fixture.Buttons(), x => x.Contains(":dis:", StringComparison.Ordinal));
    }

    /// <summary>Direct lookup by UUID permits renewal without exposing subscription or management actions.</summary>
    /// <returns>Completes after testing both owner and non-owner with the same search term.</returns>
    [Fact]
    public async Task Exact_external_search_is_renewal_only_even_for_a_colleague()
    {
        await using var fixture = new PanelFixture();
        await fixture.StartAsync();
        using var scope = fixture.Enter("store-a", true);
        fixture.Client.Uuid = Guid.NewGuid().ToString();
        fixture.Owner.IsColleague = true;
        var input = new Message { Chat = new Chat { Id = 42 }, From = new() { Id = 42, FirstName = "actor" }, Text = fixture.Client.Uuid };
        var search = new global::User { Id = 42, Flow = "xui-v3-account-search", LastStep = "account-search-query" };
        Assert.True(await fixture.Flow.TryHandleAccountSearchAsync(fixture.Bot, input, fixture.Owner, search, null!, default));
        var config = fixture.Buttons().Single(x => x.StartsWith("x3:acfg:", StringComparison.Ordinal));
        fixture.Client.TgId = 99;
        Assert.True(await fixture.Flow.TryHandleAccountSearchAsync(fixture.Bot, input, fixture.Owner, search, null!, default));
        Assert.Contains("x3:auren:14", fixture.Buttons());
        Assert.All(fixture.Buttons(), data => Assert.Contains(data, new[] { "x3:auren:14", "x3:asrch", "x3:alist:0", "x3:home" }));
        Assert.DoesNotContain(fixture.Client.Uuid, fixture.LastText);
        Assert.DoesNotContain(fixture.Client.SubId!, fixture.LastText);
        await fixture.ClickAsync(config);
        Assert.Equal(0, fixture.ConfigReads);
        Assert.Equal(0, fixture.Posts);
    }

    /// <summary>Bulk deletion must not follow a reused account name after the customer saw the preview.</summary>
    /// <returns>Completes after saving, reloading and confirming an expired-account selection.</returns>
    [Fact]
    public async Task Bulk_confirmation_rejects_recreated_expired_account()
    {
        await using var fixture = new PanelFixture();
        await fixture.StartAsync();
        using var scope = fixture.Enter("owned", false);
        fixture.Client.ExpiryTime = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeMilliseconds();
        var input = new Message { Chat = new Chat { Id = 42 }, From = new() { Id = 42, FirstName = "actor" }, Text = "حذف اکانت های منقضی" };
        Assert.True(await fixture.Flow.TryHandleDeleteExpiredAccountsAsync(fixture.Bot, input, fixture.Owner,
            new global::User { Id = 42 }, null!, default));
        var pending = await fixture.State.GetUserStatus(42);
        Assert.Contains("expired:14:", pending.SubLink);
        fixture.Client.Uuid = "replacement";
        input.Text = "تایید حذف اکانت های منقضی";
        Assert.True(await fixture.Flow.TryHandleDeleteExpiredAccountsAsync(fixture.Bot, input, fixture.Owner, pending, null!, default));
        Assert.Equal(0, fixture.Posts);
        Assert.Contains("پیدا نشد", fixture.LastText);
    }

    /// <summary>Changing a stored comment or link target after the prompt must not update a replacement.</summary>
    /// <returns>Completes after reopening the persisted conversation and confirming by text and callback.</returns>
    [Fact]
    public async Task Comment_and_link_confirmation_recheck_the_original_account()
    {
        await using var fixture = new PanelFixture();
        await fixture.StartAsync();
        using var scope = fixture.Enter("store-a", true);
        var buttons = fixture.Flow.BuildAccountDetailsKeyboard(fixture.Client, 42, 0, false)
            .InlineKeyboard.SelectMany(x => x).Select(x => x.CallbackData!).ToList();
        await fixture.ClickAsync(buttons.Single(x => x.StartsWith("x3:acom:", StringComparison.Ordinal)));
        var pending = await fixture.State.GetUserStatus(42);
        Assert.StartsWith("x3:acom:", pending.ConfigLink);
        await fixture.ClickAsync(buttons.Single(x => x.StartsWith("x3:ach:", StringComparison.Ordinal)));
        var confirm = fixture.Buttons().Single(x => x.StartsWith("x3:chok:", StringComparison.Ordinal));
        Assert.InRange(Encoding.UTF8.GetByteCount(confirm), 1, 64);
        var operation = await fixture.Links.GetAsync(confirm.Split(':')[2], default);
        Assert.True(XuiV3BotFlowService.OwnsLinkOperation(operation, 42));
        Assert.True(XuiV3BotFlowService.MatchesLinkTarget(operation, fixture.Client));
        using (fixture.Enter("other", true))
            Assert.False(XuiV3BotFlowService.OwnsLinkOperation(operation, 42));

        fixture.Client.Uuid = "recreated";
        Assert.False(XuiV3BotFlowService.MatchesLinkTarget(operation, fixture.Client));
        await fixture.ClickAsync(confirm);
        Assert.Equal(XuiV3LinkChangeStatuses.AwaitingConfirmation,
            (await fixture.Links.GetAsync(operation.OperationKey, default)).Status);
        Assert.True(await fixture.Flow.TryHandleAccountCommentTextAsync(fixture.Bot,
            new Message { Chat = new Chat { Id = 42 }, From = new() { Id = 42, FirstName = "actor" }, Text = "test comment" },
            fixture.Owner, pending, null!, default));
        Assert.Equal(0, fixture.Posts);
        Assert.NotEqual(pending.ConfigLink, (await fixture.State.GetUserStatus(42)).ConfigLink);
    }

    /// <summary>Loopback panel, in-memory SQLite state and captured Telegram transport; no production services.</summary>
    private sealed class PanelFixture : HttpMessageHandler, IAsyncDisposable
    {
        private readonly SqliteConnection database = new("Data Source=:memory:");
        private readonly BotContextAccessor contexts = new();
        private readonly WebApplication panel;
        private readonly HttpClient http;
        private JObject last = new();

        /// <summary>Mutable synthetic list row; tests can replace its identity between clicks.</summary>
        public XuiV3Client Client { get; } = new()
        {
            Id = 14, Email = "account", Uuid = "fixture-uuid", TgId = 42, Enable = true,
            SubId = "fixture-sub", TotalGB = 1024, InboundIds = [1],
            Extra = new Dictionary<string, JToken> { ["createdAt"] = 123 }
        };
        /// <summary>Simulates origin metadata omitted by the list endpoint.</summary>
        public string DetailOrigin { get; set; } = "store-a";
        /// <summary>Optional replacement between list and detail reads.</summary>
        public string? DetailUuid { get; set; }
        /// <summary>Number of protected configuration requests made.</summary>
        public int ConfigReads { get; private set; }
        /// <summary>Number of attempted panel mutations, even when rejected.</summary>
        public int Posts { get; private set; }
        /// <summary>Return an ambiguous gateway response after receiving the panel mutation.</summary>
        public bool InterruptUpdate { get; init; }
        /// <summary>Last message sent through the local transport.</summary>
        public string LastText => last.Value<string>("text") ?? "";
        /// <summary>Shared dispatcher using only fixture services.</summary>
        public XuiV3BotFlowService Flow { get; private set; } = null!;
        /// <summary>Bot-scoped state for the comment step.</summary>
        public UserStateStore State { get; private set; } = null!;
        /// <summary>Persistent operations on this fixture's single SQLite connection.</summary>
        public XuiV3LinkChangeOperationStore Links { get; private set; } = null!;
        /// <summary>Telegram SDK with a recording HTTP handler.</summary>
        public TelegramBotClient Bot { get; }
        /// <summary>Fixture customer; never the storefront owner.</summary>
        public CredUser Owner { get; } = new() { TelegramUserId = 42, ChatID = 42 };

        /// <summary>Configures endpoint counters and Telegram capture before the first request.</summary>
        public PanelFixture()
        {
            http = new HttpClient(this, disposeHandler: false);
            Bot = new TelegramBotClient("123:fixture", http);
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            panel = builder.Build();
            panel.Run(context =>
            {
                var path = context.Request.Path.Value!;
                JToken result;
                if (context.Request.Method != "GET")
                {
                    Posts++;
                    if (InterruptUpdate) context.Response.StatusCode = StatusCodes.Status502BadGateway;
                    result = new JObject();
                }
                else if (path.EndsWith("/list", StringComparison.Ordinal))
                    result = new JArray(JObject.FromObject(Client));
                else if (path.EndsWith("/get/account", StringComparison.Ordinal))
                {
                    var detail = JObject.FromObject(Client);
                    detail["uuid"] = DetailUuid ?? Client.Uuid;
                    detail["comment"] = JsonConvert.SerializeObject(new { TelegramUserId = 42, CreatedByBotId = DetailOrigin });
                    result = new JObject { ["client"] = detail, ["inboundIds"] = new JArray(1) };
                }
                else
                {
                    ConfigReads++;
                    result = new JArray("vless://fixture-config");
                }
                return context.Response.WriteAsync(new JObject { ["success"] = true, ["obj"] = result }.ToString(Formatting.None));
            });
        }

        /// <summary>Starts the fake panel and creates the real state stores in empty SQLite.</summary>
        /// <returns>Completes after the host dispatcher can use the loopback endpoints.</returns>
        /// <remarks>Only the checked-in plan catalog is used. No local credentials or database files are read.</remarks>
        public async Task StartAsync()
        {
            await panel.StartAsync();
            await database.OpenAsync();
            var factory = new UserDbContextFactory(new DbContextOptionsBuilder<UserDbContext>().UseSqlite(database).Options);
            await using var db = factory.CreateDbContext();
            await db.Database.EnsureCreatedAsync();
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["XuiApiVersionMode"] = "v3",
                ["XuiV3ApiToken"] = "test-only",
                ["XuiV3ApiBaseUrl"] = panel.Urls.Single(),
                ["UserActivityLogEnabled"] = "false",
                ["XuiV3ServicePlansPath"] = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Data/xui-v3-service-plans.json"))
            }).Build();
            State = new UserStateStore(factory);
            Links = new XuiV3LinkChangeOperationStore(factory, config);
            var purchases = new XuiV3PurchaseService(config, factory);
            Client.InboundIds = purchases.GetEnabledServices().First().InboundIds;
            Flow = new XuiV3BotFlowService(purchases, null!, State, null!, config,
                NullLogger<XuiV3BotFlowService>.Instance, new UserActivityLogService(config), null!, null!, contexts,
                Links, null!, null!, null!, null!, new AppConfig());
        }

        /// <summary>Enters a receiving bot, restoring the previous context on disposal.</summary>
        /// <param name="id">Internal fixture bot identifier.</param>
        /// <param name="tenant">True for tenant, false for owned.</param>
        /// <returns>Scope the test must dispose after the simulated updates.</returns>
        /// <remarks>Nested scopes simulate forwarding a button to a different bot.</remarks>
        public IDisposable Enter(string id, bool tenant) => contexts.Push(new BotRuntimeContext
        {
            Config = new() { Id = id, Type = tenant ? BotInstanceTypes.Tenant : BotInstanceTypes.Owned }
        });

        /// <summary>Reads actual button data delivered by the Telegram SDK.</summary>
        /// <returns>Callback strings from the most recent message; empty for rejection without navigation.</returns>
        /// <remarks>Never fabricates a valid tag in the test.</remarks>
        public string[] Buttons() => last.SelectTokens("reply_markup.inline_keyboard[*][*].callback_data")
            .Select(x => x.Value<string>()!).ToArray();

        /// <summary>Invokes the shared receiver path with the untrusted data as sent.</summary>
        /// <param name="data">Callback data taken from a real fixture keyboard or a forgery.</param>
        /// <param name="sender">Positive Telegram sender id; defaults to the owner.</param>
        /// <param name="chat">Numeric Telegram delivery chat id, normally the sender.</param>
        /// <returns>Completes after dispatch and any panel calls.</returns>
        /// <remarks>No live Telegram calls or payment dependencies.</remarks>
        public async Task ClickAsync(string data, long sender = 42, long chat = 42)
        {
            var query = new CallbackQuery
            {
                Id = "callback", Data = data, ChatInstance = "fixture",
                From = new() { Id = sender, FirstName = "actor" },
                Message = new Message { Chat = new Chat { Id = chat } }
            };
            Assert.True(await Flow.TryHandleCallbackAsync(Bot, query, Owner, new global::User { Id = sender }, null!, default));
        }

        /// <summary>Captures Telegram requests and acknowledges them locally.</summary>
        /// <param name="request">Telegram SDK message or callback acknowledgement.</param>
        /// <param name="cancellationToken">Request lifetime used when reading the JSON body.</param>
        /// <returns>Successful fake Telegram response for the SDK to parse.</returns>
        /// <remarks>Does not forward the request.</remarks>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var answer = request.RequestUri!.AbsolutePath.EndsWith("answerCallbackQuery", StringComparison.OrdinalIgnoreCase);
            if (!answer) last = JObject.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(answer ? """{"ok":true,"result":true}""" :
                    """{"ok":true,"result":{"message_id":1,"date":1,"chat":{"id":42,"type":"private"}}}""",
                    Encoding.UTF8, "application/json")
            };
        }

        /// <summary>Stops both transports and disposes the temporary database.</summary>
        /// <returns>Completes when the fixture holds no external resources.</returns>
        public async ValueTask DisposeAsync()
        {
            await panel.DisposeAsync();
            await database.DisposeAsync();
            http.Dispose();
            Dispose();
        }
    }
}
