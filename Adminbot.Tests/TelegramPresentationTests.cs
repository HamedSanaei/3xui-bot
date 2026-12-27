using System.Reflection;
using System.Text;
using Adminbot.Application.ClientDownloads;
using Adminbot.Application.Releases;
using Adminbot.Domain;
using Adminbot.Domain.Releases;
using Adminbot.Services;
using Adminbot.Services.AppleMobileConfig;
using Adminbot.Telegram.Catalog;
using Adminbot.Telegram.Downloads;
using Adminbot.Telegram.Formatting;
using Adminbot.Telegram.Guides;
using Adminbot.Telegram.Menus;
using Adminbot.Telegram.Payments;
using Adminbot.Telegram.Releases;
using Adminbot.Telegram.Tariffs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;
using Xunit;
using TelegramUser = Telegram.Bot.Types.User;

/// <summary>
/// Unit, snapshot, and cross-storefront regression coverage for Phase 5 Telegram presentation extraction.
/// </summary>
/// <remarks>
/// Verifies readable Persian strings, emoji, HTML escaping, callback byte limits, and exact parity across owned and
/// tenant bots without contacting Telegram, XUI, or external release providers.
/// </remarks>
public sealed class TelegramPresentationTests
{
    /// <summary>Protects HTML escaping, support-link normalization, user identity links, traffic sizes, and wallet-credit copy.</summary>
    [Fact]
    public void Formatting_helpers_escape_html_and_preserve_persian_contracts()
    {
        Assert.Equal("&lt;b&gt;a &amp; b&lt;/b&gt;", TelegramHtml.Encode("<b>a & b</b>"));
        Assert.Equal(string.Empty, TelegramHtml.Encode(null));

        Assert.Equal("4,025.5 تومان", TelegramHtml.FormatDecimalTomanInvariant(4025.5m));
        Assert.Equal("5,000 تومان", TelegramHtml.FormatDecimalTomanInvariant(5000m));
        Assert.Equal("1.125", TelegramHtml.FormatLifetimeMultiplier(1.125));
        Assert.Equal("نامشخص", TelegramHtml.FormatTrafficSize(0));
        Assert.Equal("10 GB", TelegramHtml.FormatTrafficSize(0, fallbackTrafficGb: 10));
        Assert.Equal("512 MB", TelegramHtml.FormatTrafficSize(512L * 1024 * 1024));

        // Owned support links accept valid public usernames and reject paths with extra segments or invalid characters.
        Assert.Equal(string.Empty, TelegramHtml.BuildOwnedSupportContactHtml("   "));
        Assert.Equal("<a href=\"https://t.me/my_support\">@my_support</a>", TelegramHtml.BuildOwnedSupportContactHtml("@https://t.me/my_support"));
        Assert.Equal("<a href=\"https://t.me/my_support\">@my_support</a>", TelegramHtml.BuildOwnedSupportContactHtml("t.me/my_support"));
        Assert.Equal("<a href=\"https://t.me/my_support\">@my_support</a>", TelegramHtml.BuildOwnedSupportContactHtml("telegram.me/my_support"));
        Assert.Equal(string.Empty, TelegramHtml.BuildOwnedSupportContactHtml("t.me/my_support/extra"));
        Assert.Equal(string.Empty, TelegramHtml.BuildOwnedSupportContactHtml("<script>bad</script>"));

        // Tenant support links enforce 5-32 ASCII usernames and fall back to HTML-escaped text for custom instructions.
        Assert.Equal("ثبت نشده", TelegramHtml.BuildTenantSupportContactHtml(null));
        Assert.Equal("@shop_help", TelegramHtml.NormalizeTenantSupportAccount("@t.me/shop_help/123"));
        Assert.Equal("<a href=\"https://t.me/shop_help\">@shop_help</a>", TelegramHtml.BuildTenantSupportContactHtml("https://telegram.me/shop_help"));
        Assert.Null(TelegramHtml.NormalizeTenantSupportAccount("ab"));
        Assert.Equal("&lt;admin&gt;", TelegramHtml.BuildTenantSupportContactHtml("<admin>"));

        // User identity summaries escape dynamic display names and fall back from full name -> username -> numeric id.
        Assert.Equal("<a href=\"tg://user?id=77\">Ali &amp; Co</a>", TelegramHtml.BuildUserProfileLinkHtml(77, "Ali", "& Co", "ali"));
        Assert.Equal("<a href=\"tg://user?id=77\">@ali_u</a>", TelegramHtml.BuildUserProfileLinkHtml(77, null, null, "@ali_u"));
        Assert.Equal("<a href=\"tg://user?id=77\">77</a>", TelegramHtml.BuildUserProfileLinkHtml(77, "", " ", ""));
        Assert.Equal("ندارد", TelegramHtml.BuildUsernameHtml(" "));
        var summary = TelegramHtml.BuildUserSummaryHtml(77, "سارا", null, "sara_test", isColleague: true);
        Assert.Contains("👤 نام: <a href=\"tg://user?id=77\">سارا</a>", summary);
        Assert.Contains("🔹 یوزرنیم: @sara_test", summary);
        Assert.Contains("🆔 آیدی عددی: <code>77</code>", summary);
        Assert.Contains("👥 نوع: <code>همکار</code>", summary);

        var regularSummary = TelegramHtml.BuildUserSummaryHtml(88, null, null, null, isColleague: false);
        Assert.Contains("👥 نوع: <code>کاربر عادی</code>", regularSummary);

        var credit = TelegramHtml.BuildWalletCreditMessage("✅ واریز تایید شد.", 250_000);
        Assert.Contains("💰 موجودی حساب شما پس از شارژ:", credit);
        Assert.Contains("شارژ حساب به‌تنهایی به معنی فعال شدن اکانت نیست.", credit);
    }

    /// <summary>Verifies owned and tenant reply menus, tenant welcome HTML escaping, and owned capabilities sections.</summary>
    [Fact]
    public void Storefront_menus_preserve_exact_labels_layouts_and_welcome_escaping()
    {
        var tenantFallback = StorefrontMenus.BuildOwnedHomeKeyboard(true, "🔄 تمدید اکانت", "📲 راهنمای اتصال", "🆕 تغییرات ربات");
        Assert.Equal(["/start"], tenantFallback.Keyboard.SelectMany(row => row).Select(button => button.Text));

        var ownedHome = StorefrontMenus.BuildOwnedHomeKeyboard(false, "🔄 تمدید اکانت", "📲 راهنمای اتصال", "🆕 تغییرات ربات");
        var ownedRows = ownedHome.Keyboard.Select(row => row.Select(button => button.Text).ToArray()).ToArray();
        Assert.Equal(6, ownedRows.Length);
        Assert.Equal(["💳خرید اکانت جدید", "💰شارژ حساب کاربری"], ownedRows[0]);
        Assert.Equal(["📋 تعرفه‌ها", "📒 تراکنش‌های من"], ownedRows[1]);
        Assert.Equal(["⚙️ مدیریت اکانت", "🔄 تمدید اکانت"], ownedRows[2]);
        Assert.Equal(["🌟اکانت تست", "🎁 دعوت از دوستان"], ownedRows[3]);
        Assert.Equal(["💻 ارتباط با ادمین", "🏠منو"], ownedRows[4]);
        Assert.Equal(["📲 راهنمای اتصال", "🆕 تغییرات ربات"], ownedRows[5]);

        var adminHome = StorefrontMenus.BuildOwnedAdminHomeKeyboard("🆕 تغییرات ربات");
        var adminLabels = adminHome.Keyboard.SelectMany(row => row).Select(button => button.Text).ToArray();
        Assert.Equal(["➕ Create New Account", "🔄 Renew Existing Account", "ℹ️ Get Account Info", "🗽 Admin", "📑 Menu", "🆕 تغییرات ربات"], adminLabels);

        var tenantFull = StorefrontMenus.BuildTenantHomeKeyboard(
            walletApproved: true,
            downloadsEnabled: true,
            connectionGuideCommand: ConnectionGuidePresenter.MenuCommand,
            versionMenuCommand: ReleaseHistoryPresenter.MenuCommand,
            appleApnCommand: AppleMobileConfigText.MenuCommand,
            downloadCommand: ClientDownloadCallbacks.OpenCommand);
        var tenantLabels = tenantFull.Keyboard.SelectMany(row => row).Select(button => button.Text).ToArray();
        Assert.Contains("💳 خرید اکانت", tenantLabels);
        Assert.Contains("💰 کیف پول", tenantLabels);
        Assert.Contains("📒 تراکنش‌های من", tenantLabels);
        Assert.Contains(ClientDownloadCallbacks.OpenCommand, tenantLabels);
        Assert.Contains(ReleaseHistoryPresenter.MenuCommand, tenantLabels);

        var escapedWelcome = StorefrontMenus.BuildTenantWelcomeHtml("خوش آمدید <به> فروشگاه & تست", "Shop", "shop_bot");
        Assert.StartsWith("خوش آمدید &lt;به&gt; فروشگاه &amp; تست\n\nبرای خرید اکانت یا دیدن تعرفه‌ها", escapedWelcome);
        Assert.StartsWith("به فروشگاه MyBrand خوش آمدید.", StorefrontMenus.BuildTenantWelcomeHtml(null, "MyBrand", "shop_bot"));
        Assert.StartsWith("به فروشگاه shop_bot خوش آمدید.", StorefrontMenus.BuildTenantWelcomeHtml(" ", null, "shop_bot"));

        var regularCapabilities = StorefrontMenus.BuildOwnedCapabilitiesHtml(isColleague: false);
        Assert.Contains("<code>کاربر عادی</code>", regularCapabilities);
        Assert.Contains("🤝 <b>درخواست همکاری</b>", regularCapabilities);
        Assert.DoesNotContain("💎 <b>امکانات همکاران</b>", regularCapabilities);

        var colleagueCapabilities = StorefrontMenus.BuildOwnedCapabilitiesHtml(isColleague: true);
        Assert.Contains("<code>همکار</code>", colleagueCapabilities);
        Assert.Contains("💎 <b>امکانات همکاران</b>", colleagueCapabilities);
    }

    /// <summary>Verifies customer service family labels, explanations, package captions, and legacy input matching.</summary>
    [Fact]
    public void Customer_service_presenter_renders_all_families_and_matches_legacy_replies()
    {
        Assert.Equal("بسته حجمی عادی", CustomerServicePresenter.Label(ServiceSalesCategory.Normal));
        Assert.Equal("نت ملی", CustomerServicePresenter.Label(ServiceSalesCategory.National));
        Assert.Equal("بسته نامحدود با سقف مصرف", CustomerServicePresenter.Label(ServiceSalesCategory.Unlimited));

        var sameKeyboard = CustomerServicePresenter.SameServiceKeyboard();
        Assert.Equal(["تمدید همین نوع سرویس", "انصراف"], sameKeyboard.Keyboard.SelectMany(r => r).Select(b => b.Text));

        var explained = CustomerServicePresenter.ExplainChoices("انتخاب کنید:", [
            ServiceSalesCategory.Normal, ServiceSalesCategory.Normal,
            ServiceSalesCategory.National, ServiceSalesCategory.Unlimited
        ]);
        Assert.Contains("بسته حجمی عادی — حجم و مدت را خودتان انتخاب می‌کنید.", explained);
        Assert.Contains("نت ملی — برای زمانی که دسترسی به اینترنت بین‌الملل به‌شدت محدود است.", explained);
        Assert.Contains("بسته نامحدود با سقف مصرف — بستهٔ آماده با حجم و مدت مشخص و سقف مصرف.", explained);

        Assert.Equal(
            "بسته نامحدود با سقف مصرف · اکو · 50 گیگ · 31 روز · 100 تومان [eco-m1]",
            CustomerServicePresenter.PackageOption(ServiceSalesCategory.Unlimited, "اکو", 50, 31, "100 تومان", "eco-m1"));
        Assert.Equal(
            "بسته نامحدود با سقف مصرف · اکو · 50 گیگ · 31 روز · 100 تومان",
            CustomerServicePresenter.PackageOption(ServiceSalesCategory.Unlimited, "اکو", 50, 31, "100 تومان"));

        Assert.True(CustomerServicePresenter.MatchesCategoryInput("بسته حجمی عادی [normal]", ServiceSalesCategory.Normal, "normal", "نت عادی"));
        Assert.True(CustomerServicePresenter.MatchesCategoryInput("نت عادی [normal]", ServiceSalesCategory.Normal, "normal", "نت عادی"));
        Assert.True(CustomerServicePresenter.MatchesCategoryInput("normal", ServiceSalesCategory.Normal, "normal", "نت عادی"));
        Assert.False(CustomerServicePresenter.MatchesCategoryInput("unlimited", ServiceSalesCategory.Normal, "normal", "نت عادی"));
    }

    /// <summary>Covers client-download callbacks, platform menus, Happ links, fresh/stale results, and admin toggle markup.</summary>
    [Fact]
    public void Client_download_presenter_covers_menus_results_unavailable_notices_and_admin_panel()
    {
        Assert.True(ClientDownloadPresenter.IsMenuRequest($"  {ClientDownloadCallbacks.OpenCommand}  "));
        Assert.False(ClientDownloadPresenter.IsMenuRequest("دریافت نسخه"));
        Assert.Equal("APPDL:android", ClientDownloadCallbacks.Build(ClientDownloadPlatform.Android));
        Assert.Equal("APPDL:ios", ClientDownloadCallbacks.Build(ClientDownloadPlatform.Ios));
        Assert.Equal("APPDL:windows", ClientDownloadCallbacks.Build(ClientDownloadPlatform.Windows));
        Assert.Throws<ArgumentOutOfRangeException>(() => ClientDownloadCallbacks.Build((ClientDownloadPlatform)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => ClientDownloadCallbacks.GetButtonLabel((ClientDownloadPlatform)99));

        Assert.True(ClientDownloadCallbacks.TryParse("APPDL:ANDROID", out var parsedAndroid));
        Assert.Equal(ClientDownloadPlatform.Android, parsedAndroid);
        Assert.True(ClientDownloadCallbacks.TryParse("APPDL:ios", out var parsedIos));
        Assert.Equal(ClientDownloadPlatform.Ios, parsedIos);
        Assert.True(ClientDownloadCallbacks.TryParse("APPDL:windows", out var parsedWindows));
        Assert.Equal(ClientDownloadPlatform.Windows, parsedWindows);
        Assert.False(ClientDownloadCallbacks.TryParse("APPDL:mac", out _));
        Assert.False(ClientDownloadCallbacks.TryParse("other:android", out _));

        var platformsMenu = ClientDownloadPresenter.BuildMenu(GetClientDownloadMenu.Execute(ClientDownloadMenu.Platforms, true)!);
        var platformButtons = Assert.IsType<InlineKeyboardMarkup>(platformsMenu.ReplyMarkup).InlineKeyboard.SelectMany(r => r).ToArray();
        Assert.Equal(["APPDL:android", "APPDL:ios", "APPDL:windows", "APPDL:happ"], platformButtons.Select(b => b.CallbackData));
        AssertCallbacksWithinTelegramLimit(platformButtons);

        var happMenu = ClientDownloadPresenter.BuildMenu(GetClientDownloadMenu.Execute(ClientDownloadMenu.Happ, true)!);
        var happButtons = Assert.IsType<InlineKeyboardMarkup>(happMenu.ReplyMarkup).InlineKeyboard.SelectMany(r => r).ToArray();
        Assert.Equal(7, happButtons.Length);
        Assert.Equal("APPDL:menu", happButtons[^1].CallbackData);
        AssertCallbacksWithinTelegramLimit(happButtons);

        var windowsStale = ClientDownloadPresenter.BuildPlatformResult(
            ClientDownloadPlatform.Windows,
            new ClientReleaseResolution(true, new ClientReleaseLink(ClientDownloadPlatform.Windows, "7.24.9", "x64", "v2rayN-windows-64.zip", "https://github.com/2dust/v2rayN/releases/download/7.24.9/v2rayN-windows-64.zip", IsStale: true), null));
        Assert.Contains("🪟 آخرین نسخه پایدار v2rayN", windowsStale.Text);
        Assert.Contains("ℹ️ آخرین نسخه دریافت‌شده از GitHub", windowsStale.Text);
        Assert.Contains("نسخه: 7.24.9", windowsStale.Text);
        Assert.Equal("📥 دانلود v2rayN-windows-64.zip", Assert.Single(Assert.IsType<InlineKeyboardMarkup>(windowsStale.ReplyMarkup).InlineKeyboard.SelectMany(r => r)).Text);

        var androidFresh = ClientDownloadPresenter.BuildPlatformResult(
            ClientDownloadPlatform.Android,
            new ClientReleaseResolution(true, new ClientReleaseLink(ClientDownloadPlatform.Android, "1.9.10", "arm64-v8a", "v2rayNG_1.9.10_arm64-v8a.apk", "https://github.com/2dust/v2rayNG/releases/download/1.9.10/v2rayNG_1.9.10_arm64-v8a.apk", IsStale: false), null));
        Assert.Contains("🤖 آخرین نسخه پایدار v2rayNG", androidFresh.Text);
        Assert.DoesNotContain("ℹ️ آخرین نسخه دریافت‌شده از GitHub", androidFresh.Text);

        var iosResult = ClientDownloadPresenter.BuildPlatformResult(
            ClientDownloadPlatform.Ios,
            new ClientReleaseResolution(true, new ClientReleaseLink(ClientDownloadPlatform.Ios, "", "iOS / Android", "V2Box", "https://apps.apple.com/us/app/v2box-v2ray-client/id6446814690", IsStale: false), null));
        Assert.Contains("🍎 V2Box برای iOS", iosResult.Text);
        Assert.Equal("📥 دریافت از App Store", Assert.Single(Assert.IsType<InlineKeyboardMarkup>(iosResult.ReplyMarkup).InlineKeyboard.SelectMany(r => r)).Text);

        var unavailableGithub = ClientDownloadPresenter.BuildPlatformResult(ClientDownloadPlatform.Windows, null);
        Assert.Null(unavailableGithub.ReplyMarkup);
        Assert.Contains("GitHub", unavailableGithub.Text);
        var unavailableIos = ClientDownloadPresenter.BuildPlatformResult(ClientDownloadPlatform.Ios, new ClientReleaseResolution(false, null, ClientReleaseErrorCodes.ProviderUnreachable));
        Assert.DoesNotContain("GitHub", unavailableIos.Text);

        var adminOff = ClientDownloadPresenter.BuildAdminPanel(false, revision: 4, issuedAtUnixSeconds: 1700000000, "latestClientDownloadEnabled", "cdl:");
        Assert.Equal(ParseMode.Html, adminOff.ParseMode);
        Assert.Contains("❌ غیرفعال", adminOff.Text);
        Assert.Contains("<code>latestClientDownloadEnabled</code>", adminOff.Text);
        var adminButtons = Assert.IsType<InlineKeyboardMarkup>(adminOff.ReplyMarkup).InlineKeyboard.SelectMany(r => r).ToArray();
        Assert.Equal(["cdl:4:1700000000:1", "cdl:4:1700000000:refresh"], adminButtons.Select(b => b.CallbackData));
        AssertCallbacksWithinTelegramLimit(adminButtons);

        var adminOn = ClientDownloadPresenter.BuildAdminPanel(true, revision: 5, issuedAtUnixSeconds: 1700000001, "latestClientDownloadEnabled", "cdl:");
        Assert.Contains("✅ فعال", adminOn.Text);
        Assert.Contains("cdl:5:1700000001:0", Assert.IsType<InlineKeyboardMarkup>(adminOn.ReplyMarkup).InlineKeyboard.SelectMany(r => r).Select(b => b.CallbackData));
    }

    /// <summary>Covers connection-guide action parsing, purchase rows, submenus, tutorial captions, and callback byte bounds.</summary>
    [Fact]
    public void Connection_guide_presenter_validates_closed_actions_and_renders_both_storefronts()
    {
        Assert.True(ConnectionGuidePresenter.TryParseAction("open", out var openAction));
        Assert.IsType<ConnectionGuideAction.Open>(openAction);

        Assert.True(ConnectionGuidePresenter.TryParseAction("android", out var platformAction));
        var parsedPlatform = Assert.IsType<ConnectionGuideAction.Platform>(platformAction);
        Assert.Equal((ClientDownloadPlatform.Android, "android"), (parsedPlatform.PlatformValue, parsedPlatform.Kind));

        Assert.True(ConnectionGuidePresenter.TryParseAction("lesson:windows", out var lessonAction));
        var parsedLesson = Assert.IsType<ConnectionGuideAction.Lesson>(lessonAction);
        Assert.Equal((ClientDownloadPlatform.Windows, "windows"), (parsedLesson.PlatformValue, parsedLesson.Kind));

        foreach (var bad in new[] { "", null, "ANDROID", "../android", "lesson:", "lesson:../ios", "lesson:mac", "other" })
            Assert.False(ConnectionGuidePresenter.TryParseAction(bad, out _));

        Assert.Contains("v2rayNG", ConnectionGuidePresenter.GetTutorialCaption(ClientDownloadPlatform.Android));
        Assert.Contains("V2Box", ConnectionGuidePresenter.GetTutorialCaption(ClientDownloadPlatform.Ios));
        Assert.Contains("v2rayN", ConnectionGuidePresenter.GetTutorialCaption(ClientDownloadPlatform.Windows));
        Assert.Throws<ArgumentOutOfRangeException>(() => ConnectionGuidePresenter.GetTutorialCaption((ClientDownloadPlatform)99));

        foreach (var prefix in new[] { ConnectionGuidePresenter.OwnedPrefix, ConnectionGuidePresenter.TenantPrefix })
        {
            var menu = ConnectionGuidePresenter.BuildPlatformMenu(prefix, ConnectionGuidePresenter.BuildOwnedTutorialsBackButton());
            var menuButtons = Assert.IsType<InlineKeyboardMarkup>(menu.ReplyMarkup).InlineKeyboard.SelectMany(r => r).ToArray();
            Assert.Equal([prefix + "android", prefix + "ios", prefix + "windows", "owned:tutorial:back"], menuButtons.Select(b => b.CallbackData));
            AssertCallbacksWithinTelegramLimit(menuButtons);

            var withDownload = ConnectionGuidePresenter.BuildPlatformActions(prefix, "ios", ClientDownloadPlatform.Ios, downloadsEnabled: true);
            var actionButtons = Assert.IsType<InlineKeyboardMarkup>(withDownload.ReplyMarkup).InlineKeyboard.SelectMany(r => r).ToArray();
            Assert.Equal(["APPDL:ios", prefix + "lesson:ios", prefix + "open"], actionButtons.Select(b => b.CallbackData));
            AssertCallbacksWithinTelegramLimit(actionButtons);

            var withoutDownload = ConnectionGuidePresenter.BuildPlatformActions(prefix, "ios", ClientDownloadPlatform.Ios, downloadsEnabled: false);
            var noDownloadButtons = Assert.IsType<InlineKeyboardMarkup>(withoutDownload.ReplyMarkup).InlineKeyboard.SelectMany(r => r).ToArray();
            Assert.Equal([prefix + "lesson:ios", prefix + "open"], noDownloadButtons.Select(b => b.CallbackData));

            var purchaseRow = Assert.Single(ConnectionGuidePresenter.BuildPurchaseMarkup(prefix, downloadsEnabled: true).InlineKeyboard);
            AssertCallbacksWithinTelegramLimit(purchaseRow);
        }

        var misc = ConnectionGuidePresenter.BuildOwnedMiscellaneousTutorialsMenu();
        Assert.Contains("📚 آموزش‌های متفرقه", misc.Text);
        var miscLabels = Assert.IsType<ReplyKeyboardMarkup>(misc.ReplyMarkup).Keyboard.SelectMany(r => r).Select(b => b.Text).ToArray();
        Assert.Equal(["💡راهنما نصب", "⚙️ مدیریت اکانت", "🏠منو"], miscLabels);
    }

    /// <summary>Covers release-history command matching, idle triggers, audience separation, HTML escaping, and 4000-char bounds.</summary>
    [Fact]
    public void Release_history_presenter_formats_history_and_escapes_tenant_combined_welcomes()
    {
        Assert.True(ReleaseHistoryPresenter.IsHistoryRequest("🆕 تغییرات ربات", "mybot"));
        Assert.True(ReleaseHistoryPresenter.IsHistoryRequest(" /version ", "mybot"));
        Assert.True(ReleaseHistoryPresenter.IsHistoryRequest("/version@MYBOT", "@mybot"));
        Assert.False(ReleaseHistoryPresenter.IsHistoryRequest("/version@other", "mybot"));
        Assert.False(ReleaseHistoryPresenter.IsHistoryRequest("/version extra", "mybot"));

        Assert.True(ReleaseHistoryPresenter.IsSafeIdleNavigationTrigger("📋 تعرفه‌ها"));
        Assert.True(ReleaseHistoryPresenter.IsSafeIdleNavigationTrigger(ConnectionGuidePresenter.MenuCommand));
        Assert.False(ReleaseHistoryPresenter.IsSafeIdleNavigationTrigger("تایید تمدید"));

        var previous = new ProductRelease(new Version(1, 1, 0), [new("owned", "fix", "رفع خطای اصلی"), new("tenant", "fix", "بهبود فروشگاه")]);
        var current = new ProductRelease(new Version(1, 2, 0), [new("all", "feature", "پشتیبانی از <نسخه> & راهنما"), new("internal", "internal", "داخلی")]);
        var history = new ReleaseHistory(current.Version, [previous, current]);

        var ownedPages = ReleaseHistoryPresenter.BuildHistoryPages(history, tenant: false);
        Assert.Equal(2, ownedPages.Count);
        Assert.StartsWith("🆕 نسخهٔ فعلی ربات 1.2.0", ownedPages[0]);
        Assert.StartsWith("📌 نسخهٔ 1.1.0", ownedPages[1]);
        Assert.Contains("رفع خطای اصلی", ownedPages[1]);
        Assert.DoesNotContain("بهبود فروشگاه", string.Join("\n", ownedPages));
        Assert.DoesNotContain("داخلی", string.Join("\n", ownedPages));

        var keyboard = new ReplyKeyboardMarkup(new KeyboardButton[] { ReleaseHistoryPresenter.MenuCommand });
        var tenantHome = ReleaseHistoryPresenter.ComposeAutomaticNotice(history, tenant: true, "<b>خوش آمدید</b>", keyboard);
        Assert.True(tenantHome.HasNotice);
        Assert.False(tenantHome.ExceedsMessageLimit);
        Assert.NotNull(tenantHome.Message);
        Assert.Equal(ParseMode.Html, tenantHome.Message!.ParseMode);
        Assert.Same(keyboard, tenantHome.Message.ReplyMarkup);
        Assert.Equal("<b>خوش آمدید</b>\n\n" + TelegramHtml.Encode("🆕 نسخهٔ فعلی ربات 1.2.0\n• پشتیبانی از <نسخه> & راهنما"), tenantHome.Message.Text);
        Assert.Contains("&lt;نسخه&gt; &amp; راهنما", tenantHome.Message.Text);
        Assert.DoesNotContain("<نسخه>", tenantHome.Message.Text);

        var ownedHome = ReleaseHistoryPresenter.ComposeAutomaticNotice(history, tenant: false, "به ربات خوش آمدید!", keyboard);
        Assert.Equal(ParseMode.None, ownedHome.Message!.ParseMode);
        Assert.Contains("پشتیبانی از <نسخه> & راهنما", ownedHome.Message.Text);

        var standalone = ReleaseHistoryPresenter.ComposeAutomaticNotice(history, tenant: true);
        Assert.Equal(ParseMode.None, standalone.Message!.ParseMode);
        Assert.Null(standalone.Message.ReplyMarkup);

        var oversized = ReleaseHistoryPresenter.ComposeAutomaticNotice(history, tenant: false, new string('x', 3990), keyboard);
        Assert.True(oversized.HasNotice);
        Assert.True(oversized.ExceedsMessageLimit);
        Assert.Null(oversized.Message);

        var internalOnly = new ReleaseHistory(new Version(1, 3, 0), [new ProductRelease(new Version(1, 3, 0), [new("internal", "internal", "داخلی")])]);
        var noNotice = ReleaseHistoryPresenter.ComposeAutomaticNotice(internalOnly, tenant: true, "خانه", keyboard);
        Assert.False(noNotice.HasNotice);
        Assert.False(noNotice.ExceedsMessageLimit);
        Assert.Null(noNotice.Message);
    }

    /// <summary>Covers owned/tenant tariff HTML, breakdowns, purchase summaries, created accounts, and payment UI builders.</summary>
    [Fact]
    public void Tariff_and_payment_presenters_render_html_breakdowns_and_keyboards_cleanly()
    {
        Assert.Equal("مدت:", TariffPresenter.BuildDurationSelectionText("مدت:  ", false, 0, 0));
        var customPrompt = TariffPresenter.BuildDurationSelectionText("مدت:", true, 1, 365);
        Assert.Contains("بازه مجاز: 1 تا 365 روز.", customPrompt);
        Assert.Equal("3 روز (دلخواه)", TariffPresenter.FormatDurationSelectionKey("days-3", 3));
        Assert.Equal("m1", TariffPresenter.FormatDurationSelectionKey("m1", null));

        var ownedLifetime = new MeteredBreakdownView(10, 5000, 50_000, 0, 0, 0, 1.125, IsLifetime: true, 56_250.5m, 56_251);
        var ownedBreakdownText = TariffPresenter.BuildMeteredPriceBreakdownText(ownedLifetime);
        Assert.Contains("زمان نامحدود: جمع حجم × ضریب 1.125", ownedBreakdownText);
        Assert.Contains("(گرد شده رو به بالا)", ownedBreakdownText);
        Assert.Equal(string.Empty, TariffPresenter.BuildMeteredPriceBreakdownText(null));

        var tenantFinite = new TenantMeteredBreakdownView(10, 4200.5m, 42_005m, 30, 600m, 18_000m, 1, IsLifetime: false, 60_005m, 60_005);
        var tenantBreakdownText = TariffPresenter.BuildTenantMeteredPriceBreakdownText(tenantFinite);
        Assert.Contains("4,200.5 تومان", tenantBreakdownText);
        Assert.DoesNotContain("(گرد شده رو به بالا)", tenantBreakdownText);

        var summaryText = TariffPresenter.BuildPurchaseSummaryText(new PurchaseSummaryView(
            ServiceSalesCategory.Unlimited, 2, IsUnlimited: true, 50L * 1024 * 1024 * 1024, 50, 31, 2, 100_000, 200_000, "یادداشت تست", null));
        Assert.Contains("نوع سرویس: بسته نامحدود با سقف مصرف", summaryText);
        Assert.Contains("تعداد کاربر مجاز: 2", summaryText);
        Assert.Contains("کامنت: یادداشت تست", summaryText);

        var ownedTariffs = TariffPresenter.BuildOwnedTariffsHtml(false, [
            new OwnedTariffServiceView("unlimited", "نامحدود <A>", true, [new TariffUnlimitedPlanView("اکو & 1", 31, 50, 2, 120_000)], 0, [], false, 0, false, 1, []),
            new OwnedTariffServiceView("normal", "عادی", false, [], 5000, [10, 20], true, 500, true, 1.25, ["یک ماهه (30 روز)", "نامحدود"]),
            new OwnedTariffServiceView("national", "نت ملی", false, [], 8000, [5], false, 0, false, 1, ["نامحدود"])
        ]);
        Assert.Contains("♾ <b>نامحدود &lt;A&gt;</b>", ownedTariffs);
        Assert.Contains("• <b>اکو &amp; 1</b>", ownedTariffs);
        Assert.Contains("🌐 <b>عادی</b>", ownedTariffs);
        Assert.Contains("🛡 <b>نت ملی</b>", ownedTariffs);

        var emptyTenantTariffs = TariffPresenter.BuildTenantTariffsHtml([]);
        Assert.Contains("قیمت گزینه‌های این فروشگاه در حال تنظیم است.", emptyTenantTariffs);

        var tenantTariffs = TariffPresenter.BuildTenantTariffsHtml([
            new TenantTariffServiceView("unlimited", "نامحدود", true, [new TariffUnlimitedPlanView("اکو", 31, 50, 2, 150_000)], [], [], null, 0, false, 0, false, 1, null, null),
            new TenantTariffServiceView("normal", "عادی", false, [], [10], ["یک ماهه"], (1, 90), 4200m, true, 600m, true, 1.25, "10GB × 4,200 تومان", 60_000)
        ]);
        Assert.Contains("🚀 <b>نامحدود</b>", tenantTariffs);
        Assert.Contains("🗓 مدت دلخواه: <code>1 تا 90 روز</code>", tenantTariffs);
        Assert.Contains("🧮 <b>یک نمونه محاسبه:</b>", tenantTariffs);

        var createdSuccess = TariffPresenter.BuildCreatedAccountHtml(new CreatedAccountView(
            true, null, IsUnlimited: true, "acc<1>", 10L * 1024 * 1024 * 1024, 10, "31 روز بعد از اولین اتصال", "https://sub.invalid/a&b"));
        Assert.Contains("<code>acc&lt;1&gt;</code>", createdSuccess);
        Assert.Contains("حد مصرف منصفانه", createdSuccess);
        Assert.Contains("<code>https://sub.invalid/a&amp;b</code>", createdSuccess);

        var createdNoLink = TariffPresenter.BuildCreatedAccountHtml(new CreatedAccountView(true, null, false, "acc", 0, 5, "نامحدود", null));
        Assert.Contains("سابلینک ساخته نشد", createdNoLink);

        var createdFail = TariffPresenter.BuildCreatedAccountHtml(new CreatedAccountView(false, "خطای ایمن", false, null, 0, 0, "", null));
        Assert.Equal("ساخت اکانت ناموفق بود.\nخطای ایمن", createdFail);

        var tetra = TetraminatorPresentation.BuildKeyboard(" https://t.me/pay_bot?start=1 ", " https://gw.invalid/1 ", "tmchk_1", "TN:home");
        var tetraButtons = tetra.InlineKeyboard.SelectMany(r => r).ToArray();
        Assert.Equal(4, tetraButtons.Length);
        Assert.Equal("https://t.me/pay_bot?start=1", tetraButtons[0].Url);
        Assert.Equal("https://gw.invalid/1", tetraButtons[1].Url);
        Assert.Equal("tmchk_1", tetraButtons[2].CallbackData);
        Assert.Equal("TN:home", tetraButtons[3].CallbackData);
        AssertCallbacksWithinTelegramLimit(tetraButtons);

        var deadline = new DateTimeOffset(2026, 3, 21, 10, 0, 0, TimeSpan.Zero);
        var atlasDirect = AtlasPayPresentation.BuildDirectPaymentText(new AtlasPayPresentation.DirectPaymentView(
            "6037991234567890", "علی <تست>", "ملی", 112_000, deadline, "TRK&1"));
        Assert.Contains("<code>112000 تومان</code>", atlasDirect);
        Assert.Contains("<code>1120000 ریال</code>", atlasDirect);
        Assert.Contains("<b>علی &lt;تست&gt;</b>", atlasDirect);
        Assert.Contains("<code>TRK&amp;1</code>", atlasDirect);
        Assert.Contains("(ساعت تهران)", atlasDirect);

        var atlasFallback = AtlasPayPresentation.BuildLinkFallbackText(112_000, null, "TRK-2");
        Assert.Contains("<code>نامشخص</code>", atlasFallback);
        Assert.Contains("<code>TRK-2</code>", atlasFallback);

        var atlasDirectKb = AtlasPayPresentation.BuildKeyboard("https://atlas.invalid/1", "apchk_1", directCard: true);
        Assert.Contains("🧾 ارسال رسید / مشکل در تأیید", atlasDirectKb.InlineKeyboard.SelectMany(r => r).Select(b => b.Text));
        var atlasLinkKb = AtlasPayPresentation.BuildKeyboard("https://atlas.invalid/1", "apchk_1", directCard: false);
        Assert.Contains("💳 پرداخت با اطلس‌پی | کارمزد ۱۲٪ | ریالی", atlasLinkKb.InlineKeyboard.SelectMany(r => r).Select(b => b.Text));
        AssertCallbacksWithinTelegramLimit(atlasLinkKb.InlineKeyboard.SelectMany(r => r));
    }

    /// <summary>Ensures every generated callback button stays within Telegram's 64-byte UTF-8 limit.</summary>
    /// <param name="buttons">Inline buttons whose callback payloads are inspected.</param>
    private static void AssertCallbacksWithinTelegramLimit(IEnumerable<InlineKeyboardButton> buttons)
    {
        foreach (var button in buttons)
        {
            if (button.CallbackData != null)
                Assert.InRange(Encoding.UTF8.GetByteCount(button.CallbackData), 1, 64);
        }
    }
}

public sealed partial class ConcurrencyTests
{
    /// <summary>
    /// Proves viewing the connection guide or release history never alters active purchase or renewal state in either
    /// an owned bot or a tenant storefront.
    /// </summary>
    /// <returns>Completes after exercising real owned and tenant handlers against isolated SQLite databases.</returns>
    /// <remarks>
    /// Phase 5 acceptance regression: read-only navigation (connection guide chooser, platform lesson, <c>/version</c>,
    /// and <c>🆕 تغییرات ربات</c>) must preserve bot-scoped conversation fields and active purchase sessions identically
    /// across both bot families without writing orders, wallet entries, or release receipts during manual checks.
    /// </remarks>
    [Fact]
    public async Task Guide_and_version_navigation_preserve_active_purchase_and_renewal_state_in_both_bot_types()
    {
        const long customerId = 735;
        using var databases = new Databases();
        var flag = new ClientDownloadAvailabilityProbe(enabled: true);
        var releases = new CountingReleaseService();
        var ownedClient = new StorefrontClient();
        var ownedService = BuildClientDownloadTelegramService(databases, flag, releases, new GatewayTelegramClient());
        var sessions = new XuiV3PurchaseSessionStore();
        var versionFlow = new BotVersionFlow(
            BotVersionFlow.Load(),
            new ReleaseNoticeStore(databases.Users),
            sessions,
            NullLogger<BotVersionFlow>.Instance);

        // 1. Owned bot: active renewal step + active purchase session must survive guide and version history requests.
        using (new BotContextAccessor().Push(new BotRuntimeContext
        {
            Config = new BotInstanceConfig { Id = "owned-pres-state", Username = "owned_pres_bot", Type = BotInstanceTypes.Owned },
            Client = ownedClient
        }))
        {
            var ownedStateStore = new UserStateStore(databases.Users);
            await ownedStateStore.SaveUserStatus(new global::User
            {
                Id = customerId,
                Flow = "xui-v3-renew",
                LastStep = "renew-traffic",
                ConfigLink = "acct@owned.test",
                SelectedCountry = "normal",
                TotoalGB = "30"
            });
            var session = sessions.GetOrCreate(customerId);
            session.ServiceKey = "normal";
            session.TrafficGb = 20;

            var handleTutorialMsg = typeof(TelegramBotService).GetMethod("TryHandleOwnedTutorialMessageAsync",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            var handleTutorialCb = typeof(TelegramBotService).GetMethod("TryHandleOwnedTutorialCallbackAsync",
                BindingFlags.Instance | BindingFlags.NonPublic)!;

            var guideMsg = new Message { Chat = new Chat { Id = customerId, Type = ChatType.Private }, From = new TelegramUser { Id = customerId }, Text = ConnectionGuidePresenter.MenuCommand };
            Assert.True(await (Task<bool>)handleTutorialMsg.Invoke(ownedService, [ownedClient, guideMsg, CancellationToken.None])!);
            Assert.True(await (Task<bool>)handleTutorialCb.Invoke(ownedService, [ownedClient, ConnectionGuideCallback(customerId, "owned:tutorial:guide:android"), CancellationToken.None])!);

            var versionMenuMsg = new Message { Chat = new Chat { Id = customerId, Type = ChatType.Private }, From = new TelegramUser { Id = customerId }, Text = ReleaseHistoryPresenter.MenuCommand };
            var versionCmdMsg = new Message { Chat = new Chat { Id = customerId, Type = ChatType.Private }, From = new TelegramUser { Id = customerId }, Text = "/version@owned_pres_bot" };
            Assert.True(await versionFlow.HandleAsync(ownedClient, versionMenuMsg, tenant: false, CancellationToken.None));
            Assert.True(await versionFlow.HandleAsync(ownedClient, versionCmdMsg, tenant: false, CancellationToken.None));

            var ownedAfter = await ownedStateStore.GetUserStatus(customerId);
            Assert.Equal("xui-v3-renew", ownedAfter.Flow);
            Assert.Equal("renew-traffic", ownedAfter.LastStep);
            Assert.Equal("acct@owned.test", ownedAfter.ConfigLink);
            Assert.Equal("30", ownedAfter.TotoalGB);
            Assert.True(sessions.TryGet(customerId, out var sessionAfter));
            Assert.Equal(20, sessionAfter!.TrafficGb);
        }

        // 2. Tenant storefront: active renewal input must survive guide, lesson, and version history navigation.
        await using var provider = StorefrontProvider(databases, configureServices: services =>
        {
            services.AddSingleton<IClientDownloadAvailability>(flag);
            services.AddSingleton(BotVersionFlow.Load());
            services.AddSingleton<ReleaseNoticeStore>();
            services.AddSingleton<BotVersionFlow>();
        });
        var tenant = new BotInstance
        {
            Id = "tenant-pres-state",
            Username = "tenant_pres_bot",
            Type = BotInstanceTypes.Tenant,
            Enabled = true,
            OwnerTelegramUserId = 711
        };
        await provider.GetRequiredService<CredentialsStore>().SaveUserStatus(new CredUser { TelegramUserId = 711, IsColleague = true });
        await using (var db = databases.Users.CreateDbContext())
        {
            db.BotInstances.Add(tenant);
            await db.SaveChangesAsync();
        }

        var tenantClient = new StorefrontClient();
        using (provider.GetRequiredService<BotContextAccessor>().Push(new BotRuntimeContext
        {
            Config = new BotInstanceConfig { Id = tenant.Id, Username = tenant.Username, Type = BotInstanceTypes.Tenant },
            Client = tenantClient
        }))
        {
            await using var scope = provider.CreateAsyncScope();
            var tenantService = scope.ServiceProvider.GetRequiredService<TenantBotService>();
            var tenantStateStore = scope.ServiceProvider.GetRequiredService<UserStateStore>();
            var customer = new CredUser { TelegramUserId = customerId };
            await tenantStateStore.SaveUserStatus(new global::User
            {
                Id = customerId,
                Flow = "TENANTBOT-renew",
                LastStep = "renew-duration",
                ConfigLink = "acct@tenant.test",
                SelectedCountry = "normal",
                TotoalGB = "10"
            });

            foreach (var text in new[] { ConnectionGuidePresenter.MenuCommand, ReleaseHistoryPresenter.MenuCommand, "/version@tenant_pres_bot" })
            {
                var incoming = new Message
                {
                    Chat = new Chat { Id = customerId, Type = ChatType.Private },
                    From = new TelegramUser { Id = customerId },
                    Text = text
                };
                Assert.True(await tenantService.TryHandleTenantUpdateAsync(tenantClient, new Update { Message = incoming },
                    customer, await tenantStateStore.GetUserStatus(customerId), CancellationToken.None));
            }

            foreach (var action in new[] { "TN:guide:windows", "TN:guide:lesson:windows" })
            {
                Assert.True(await tenantService.TryHandleTenantUpdateAsync(tenantClient,
                    new Update { CallbackQuery = ConnectionGuideCallback(customerId, action) },
                    customer, await tenantStateStore.GetUserStatus(customerId), CancellationToken.None));
            }

            var tenantAfter = await tenantStateStore.GetUserStatus(customerId);
            Assert.Equal("TENANTBOT-renew", tenantAfter.Flow);
            Assert.Equal("renew-duration", tenantAfter.LastStep);
            Assert.Equal("acct@tenant.test", tenantAfter.ConfigLink);
            Assert.Equal("normal", tenantAfter.SelectedCountry);
            Assert.Equal("10", tenantAfter.TotoalGB);
            Assert.Contains(tenantClient.Texts, text => text.Contains(BuildInfo.ProductVersion));
            Assert.Contains(tenantClient.MediaGroupCaptions, caption => caption.Contains("v2rayN"));
            await using var verifyDb = databases.Users.CreateDbContext();
            Assert.Empty(await verifyDb.TenantBotOrders.ToListAsync());
            Assert.Empty(await verifyDb.ReleaseNoticeReceipts.ToListAsync());
        }
    }
}
