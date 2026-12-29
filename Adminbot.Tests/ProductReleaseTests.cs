using Adminbot.Application.Releases;
using Adminbot.Domain;
using Adminbot.Domain.Releases;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;
using Xunit;

public sealed partial class ConcurrencyTests
{
    /// <summary>Protects the visible Persian contract and prevents internal or other-storefront notes leaking.</summary>
    /// <remarks>A non-customer build remains queryable but must not prompt users about old releases.</remarks>
    [Fact]
    public void ProductHistorySeparatesAudienceFromBuildIdentity()
    {
        var current = BotVersionFlow.Load();
        Assert.Equal(BuildInfo.ProductVersion, current.Current.Version.ToString());
        Assert.Contains(current.Pages(true, false), page => page.Contains("🆕 تغییرات ربات"));
        Assert.True(BotVersionFlow.IsRequest("/version@SHOP", "shop"));
        Assert.False(BotVersionFlow.IsRequest("/version@elsewhere", "shop"));
        Assert.False(BotVersionFlow.IsRequest("/version payment_success", "shop"));
        var old = new ProductRelease(new Version(1, 9, 0),
            [new("owned", "fix", "اصلی"), new("tenant", "fix", "فروشگاه")]);
        var next = new ProductRelease(new Version(1, 10, 0), [new("internal", "fix", "داخلی")]);
        var history = new ReleaseHistory(next.Version, [old, next]);
        Assert.True(string.CompareOrdinal(next.SortKey, old.SortKey) > 0);
        Assert.Empty(history.Pages(true, true));
        Assert.Contains("فروشگاه", history.Pages(true, false).Last());
        Assert.DoesNotContain("اصلی", string.Join(" ", history.Pages(true, false)));
        Assert.DoesNotContain("داخلی", string.Join(" ", history.Pages(false, false)));
        Assert.Contains("اصلی", history.Pages(false, false).Last());
    }

    /// <summary>Only one concurrent claimant can send. An interrupted send is not replayed on restart or rollback.</summary>
    /// <returns>Completes after independent SQLite connections race and re-upgrade, retry and silent receipts are checked.</returns>
    /// <remarks>Two bots share the same sender, not the same receipt. Only a known refusal can reopen a claim.</remarks>
    [Fact]
    public async Task ProductNoticeClaimsSurviveCrashRollbackAndConcurrentInteractions()
    {
        using var db = new Databases();
        var key = BotVersionFlow.Load().Current.SortKey;
        var older = new ProductRelease(new Version(1, 0, 0), []).SortKey;
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            new ReleaseNoticeStore(db.Users).ClaimAsync("one", 17, key, true, default))));
        Assert.Single(results, allowed => allowed);
        var restarted = new ReleaseNoticeStore(db.Users);
        Assert.False(await restarted.ClaimAsync("one", 17, older, true, default));
        Assert.False(await restarted.ClaimAsync("one", 17, key, true, default));
        Assert.True(await restarted.ClaimAsync("two", 17, key, true, default));
        await restarted.CompleteAsync("two", 17, key, false, default);
        Assert.True(await restarted.ClaimAsync("two", 17, key, true, default));
        await restarted.CompleteAsync("two", 17, key, true, default);
        Assert.False(await restarted.ClaimAsync("two", 17, key, true, default));
        Assert.False(await restarted.ClaimAsync("one", 18, key, false, default));
        Assert.False(await restarted.ClaimAsync("one", 18, older, true, default));
    }

    /// <summary>Exercises the actual Telegram presenter with a fake transport and a real migrated users database.</summary>
    /// <param name="tenant">True tests a tenant shop, false an owned bot, using the same synthetic sender.</param>
    /// <returns>Completes after checking receipt, payment-return and data-entry deferral, manual access and deduplication.</returns>
    /// <remarks>No payment or conversation state is consumed by navigation, including after re-opening the database.</remarks>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProductNoticeDefersWithoutDisturbingCheckout(bool tenant)
    {
        using var db = new Databases(initialize: false);
        using var scope = new BotContextAccessor().Push(new BotRuntimeContext
        {
            Config = new BotInstanceConfig { Id = "test", Username = "test", Type = tenant ? "tenant" : "owned" }
        });
        await using var context = db.Users.CreateDbContext();
        await context.Database.MigrateAsync();
        var state = new BotUserState { BotId = "test", TelegramUserId = 17, Flow = "payment", LastStep = "receipt" };
        context.BotUserStates.Add(state);
        await context.SaveChangesAsync();
        var client = new GatewayTelegramClient();
        var sessions = new XuiV3PurchaseSessionStore();
        // A release with internal notes only must not change this public-notice receipt scenario.
        var version = Version.Parse(BuildInfo.ProductVersion);
        var visible = new ReleaseHistory(version, [new ProductRelease(version, [new("all", "feature", "نسخهٔ جدید")])]);
        var flow = new BotVersionFlow(visible, new ReleaseNoticeStore(db.Users), sessions, NullLogger<BotVersionFlow>.Instance);
        var message = new Message { Chat = new Chat { Id = 17, Type = ChatType.Private },
            From = new Telegram.Bot.Types.User { Id = 17 }, Text = "📋 تعرفه‌ها" };
        Assert.False(await flow.HandleAsync(client, message, tenant, default));
        state.Flow = state.LastStep = "";
        state.PendingReceiptOrderDbId = 33;
        await context.SaveChangesAsync();
        Assert.False(await flow.HandleAsync(client, message, tenant, default));
        message.Text = "/version";
        Assert.True(await flow.HandleAsync(client, message, tenant, default));
        Assert.Contains(client.Sends, x => x.Text.Contains(BuildInfo.ProductVersion));
        await context.Entry(state).ReloadAsync();
        Assert.Equal(33, state.PendingReceiptOrderDbId);
        Assert.Empty(await context.ReleaseNoticeReceipts.ToListAsync());
        state.PendingReceiptOrderDbId = null;
        await context.SaveChangesAsync();
        client.Sends.Clear();
        var keyboard = new ReplyKeyboardMarkup(new KeyboardButton[] { BotVersionFlow.Menu });
        message.Text = "/start payment_success";
        Assert.False(await flow.HandleAsync(client, message, tenant, default, "خانه", keyboard));
        message.Text = "/start";
        sessions.GetOrCreate(17);
        Assert.False(await flow.HandleAsync(client, message, tenant, default, "خانه", keyboard));
        sessions.Clear(17);
        Assert.Empty(client.Sends);
        Assert.True(await flow.HandleAsync(client, message, tenant, default, "خانه", keyboard));
        Assert.False(await flow.HandleAsync(client, message, tenant, default, "خانه", keyboard));
        var combined = Assert.Single(client.Sends);
        Assert.StartsWith("خانه", combined.Text);
        Assert.Contains(BuildInfo.ProductVersion, combined.Text);
        Assert.Same(keyboard, combined.ReplyMarkup);
        Assert.Equal("delivered", (await context.ReleaseNoticeReceipts.SingleAsync()).Status);
    }
}
