using Adminbot.Domain;
using Adminbot.Telegram.Downloads;
using Adminbot.Telegram.Formatting;
using Telegram.Bot.Types.ReplyMarkups;

namespace Adminbot.Telegram.Guides;

/// <summary>Closed parsed result of a connection-guide callback suffix.</summary>
/// <remarks>Only open, exact platform, and exact lesson actions are accepted; arbitrary paths fail closed.</remarks>
public abstract record ConnectionGuideAction
{
    /// <summary>Restricts guide actions to the nested variants recognized by the callback parser.</summary>
    private ConnectionGuideAction() { }

    /// <summary>Opens or returns to the three-platform connection guide chooser.</summary>
    public sealed record Open : ConnectionGuideAction;

    /// <summary>Displays the download and lesson actions for one validated platform.</summary>
    /// <param name="PlatformValue">Validated software platform for this tutorial, not an arbitrary callback value.</param>
    /// <param name="Kind">Exact tutorial kind token (<c>android</c>, <c>ios</c>, or <c>windows</c>).</param>
    public sealed record Platform(ClientDownloadPlatform PlatformValue, string Kind) : ConnectionGuideAction;

    /// <summary>Requests delivery of the built-in installation photo album for one validated platform.</summary>
    /// <param name="PlatformValue">Validated software platform for this tutorial, not an arbitrary callback value.</param>
    /// <param name="Kind">Exact tutorial kind token (<c>android</c>, <c>ios</c>, or <c>windows</c>).</param>
    public sealed record Lesson(ClientDownloadPlatform PlatformValue, string Kind) : ConnectionGuideAction;
}

/// <summary>
/// Pure Telegram presenter and closed callback contract for the shared owned and tenant connection guide and
/// installation tutorials.
/// </summary>
/// <remarks>
/// Builds identical menus, purchase-delivery rows, platform submenus, captions, and owned tutorial keyboards for both
/// bot families without reading files, writing conversation state, or sending Telegram requests.
/// </remarks>
public static class ConnectionGuidePresenter
{
    /// <summary>Reply action available from both customer home menus even when downloads are disabled.</summary>
    public const string MenuCommand = "📲 راهنمای اتصال";

    /// <summary>Owned-bot connection-guide callback prefix.</summary>
    public const string OwnedPrefix = "owned:tutorial:guide:";

    /// <summary>Tenant-storefront connection-guide callback prefix.</summary>
    public const string TenantPrefix = "TN:guide:";

    /// <summary>Owned account-management action opening the miscellaneous tutorials submenu.</summary>
    public const string OwnedTutorialsAction = "📚 آموزش‌های متفرقه";

    /// <summary>Installation guide entry shown inside owned miscellaneous tutorials.</summary>
    public const string OwnedInstallationGuideAction = "💡راهنما نصب";

    /// <summary>Legacy installation guide reply label still accepted in owned bots.</summary>
    public const string LegacyOwnedInstallationGuideAction = "راهنما نصب";

    /// <summary>Owned-only closed tutorial callback namespace.</summary>
    public const string OwnedTutorialCallbackPrefix = "owned:tutorial:";

    /// <summary>Notice displayed when built-in tutorial image assets are missing or empty.</summary>
    public const string AssetsUnavailableMessage =
        "در حال حاضر فایل‌های آموزش در دسترس نیستند. لطفاً کمی بعد دوباره تلاش کنید.";

    /// <summary>Notice displayed when an owned user presses a connection-guide callback before joining mandatory channels.</summary>
    public const string MandatoryJoinRequiredMessage =
        "برای دیدن راهنمای اتصال، ابتدا با /start عضویت در کانال‌های اجباری را بررسی کنید.";

    private const string OpenToken = "open";
    private const string LessonPrefix = "lesson:";

    private static readonly (string Kind, ClientDownloadPlatform Platform)[] OrderedPlatforms =
    [
        ("android", ClientDownloadPlatform.Android),
        ("ios", ClientDownloadPlatform.Ios),
        ("windows", ClientDownloadPlatform.Windows)
    ];

    /// <summary>Parses a connection-guide callback suffix into a closed navigation action.</summary>
    /// <param name="action">Untrusted suffix stripped of <see cref="OwnedPrefix"/> or <see cref="TenantPrefix"/>.</param>
    /// <param name="parsed">Parsed closed action when valid; otherwise <c>null</c>.</param>
    /// <returns><c>true</c> only for <c>open</c>, a supported platform kind, or <c>lesson:&lt;kind&gt;</c>.</returns>
    public static bool TryParseAction(string? action, out ConnectionGuideAction? parsed)
    {
        parsed = null;
        if (string.IsNullOrEmpty(action))
            return false;

        if (action == OpenToken)
        {
            parsed = new ConnectionGuideAction.Open();
            return true;
        }

        if (TryMapPlatform(action, out var platform))
        {
            parsed = new ConnectionGuideAction.Platform(platform, action);
            return true;
        }

        if (!action.StartsWith(LessonPrefix, StringComparison.Ordinal))
            return false;

        var kind = action[LessonPrefix.Length..];
        if (!TryMapPlatform(kind, out var lessonPlatform))
            return false;

        parsed = new ConnectionGuideAction.Lesson(lessonPlatform, kind);
        return true;
    }

    /// <summary>Maps an exact case-sensitive tutorial kind token to its download platform.</summary>
    /// <param name="kind">Exact candidate token (<c>android</c>, <c>ios</c>, or <c>windows</c>).</param>
    /// <param name="platform">Resolved download platform when valid.</param>
    /// <returns><c>true</c> only for one of the three exact lowercase tutorial kinds.</returns>
    public static bool TryMapPlatform(string? kind, out ClientDownloadPlatform platform)
    {
        switch (kind)
        {
            case "android":
                platform = ClientDownloadPlatform.Android;
                return true;
            case "ios":
                platform = ClientDownloadPlatform.Ios;
                return true;
            case "windows":
                platform = ClientDownloadPlatform.Windows;
                return true;
            default:
                platform = default;
                return false;
        }
    }

    /// <summary>Gets the customer-facing album caption for one built-in installation tutorial.</summary>
    /// <param name="platform">Validated tutorial platform.</param>
    /// <returns>Persian caption placed on the first photo of the first album.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="platform"/> is not supported.</exception>
    public static string GetTutorialCaption(ClientDownloadPlatform platform) => platform switch
    {
        ClientDownloadPlatform.Android => "🤖 آموزش نصب Android با v2rayNG",
        ClientDownloadPlatform.Ios => "🍎 آموزش نصب با V2Box\nاین نرم‌افزار برای iOS و Android قابل استفاده است.",
        ClientDownloadPlatform.Windows => "🪟 آموزش نصب ویندوز با v2rayN",
        _ => throw new ArgumentOutOfRangeException(nameof(platform), platform, "Unsupported tutorial platform.")
    };

    /// <summary>Builds the single-row inline keyboard attached to a successful new-purchase delivery message or QR photo.</summary>
    /// <param name="callbackPrefix">Fixed <see cref="OwnedPrefix"/> or <see cref="TenantPrefix"/> chosen by the sender.</param>
    /// <param name="downloadsEnabled">Live global download switch at send time.</param>
    /// <returns>One row with the connection guide first and, when enabled, the <c>APPDL:menu</c> download button beside it.</returns>
    /// <example><code>var markup = ConnectionGuidePresenter.BuildPurchaseMarkup(ConnectionGuidePresenter.OwnedPrefix, true);</code></example>
    public static InlineKeyboardMarkup BuildPurchaseMarkup(string callbackPrefix, bool downloadsEnabled)
    {
        var guide = InlineKeyboardButton.WithCallbackData(MenuCommand, callbackPrefix + OpenToken);
        var row = downloadsEnabled
            ? new[] { guide, InlineKeyboardButton.WithCallbackData("📥 دانلود آخرین نسخه", ClientDownloadCallbacks.PlatformMenuCallback) }
            : new[] { guide };
        return new InlineKeyboardMarkup(new[] { row });
    }

    /// <summary>Builds the three-platform connection guide chooser with an optional parent return button.</summary>
    /// <param name="callbackPrefix">Fixed <see cref="OwnedPrefix"/> or <see cref="TenantPrefix"/>.</param>
    /// <param name="backButton">Optional parent link used when opened from owned miscellaneous tutorials.</param>
    /// <returns>Plain-text prompt and inline keyboard in Android, iOS, Windows order.</returns>
    public static TelegramMessageContent BuildPlatformMenu(string callbackPrefix, InlineKeyboardButton? backButton = null)
    {
        var rows = OrderedPlatforms.Select(item => new[]
        {
            InlineKeyboardButton.WithCallbackData(
                ClientDownloadCallbacks.GetButtonLabel(item.Platform),
                callbackPrefix + item.Kind)
        });
        if (backButton != null)
            rows = rows.Append(new[] { backButton });

        return new TelegramMessageContent(
            "📲 راهنمای اتصال\n\nسیستم‌عامل یا نرم‌افزار موردنظر خود را انتخاب کنید:",
            new InlineKeyboardMarkup(rows));
    }

    /// <summary>Builds the platform action menu offering optional download, tutorial album, and back navigation.</summary>
    /// <param name="callbackPrefix">Fixed owned or tenant guide callback prefix.</param>
    /// <param name="kind">Exact validated tutorial kind token.</param>
    /// <param name="platform">Validated download platform matching <paramref name="kind"/>.</param>
    /// <param name="downloadsEnabled">Live global download switch at render time.</param>
    /// <returns>Platform title message and inline action rows.</returns>
    public static TelegramMessageContent BuildPlatformActions(
        string callbackPrefix,
        string kind,
        ClientDownloadPlatform platform,
        bool downloadsEnabled)
    {
        var rows = new List<InlineKeyboardButton[]>();
        if (downloadsEnabled)
            rows.Add(new[] { InlineKeyboardButton.WithCallbackData("دانلود آخرین نسخه", ClientDownloadCallbacks.Build(platform)) });
        rows.Add(new[] { InlineKeyboardButton.WithCallbackData("آموزش اتصال", callbackPrefix + LessonPrefix + kind) });
        rows.Add(new[] { InlineKeyboardButton.WithCallbackData("↩️ بازگشت", callbackPrefix + OpenToken) });

        return new TelegramMessageContent(
            ClientDownloadCallbacks.GetButtonLabel(platform),
            new InlineKeyboardMarkup(rows));
    }

    /// <summary>Builds the owned miscellaneous-tutorials submenu message and reply keyboard.</summary>
    /// <returns>Prompt and resized reply keyboard preserving installation, account-management, and home actions.</returns>
    public static TelegramMessageContent BuildOwnedMiscellaneousTutorialsMenu() =>
        new(
            "📚 آموزش‌های متفرقه\n\nآموزش موردنظر خود را انتخاب کنید:",
            new ReplyKeyboardMarkup(new[]
            {
                new KeyboardButton[] { OwnedInstallationGuideAction },
                new KeyboardButton[] { "⚙️ مدیریت اکانت", "🏠منو" }
            }) { ResizeKeyboard = true });

    /// <summary>Builds the inline return button back to the owned miscellaneous-tutorials submenu.</summary>
    /// <returns>Inline button carrying <c>owned:tutorial:back</c>.</returns>
    public static InlineKeyboardButton BuildOwnedTutorialsBackButton() =>
        InlineKeyboardButton.WithCallbackData("⬅️ آموزش‌های متفرقه", OwnedTutorialCallbackPrefix + "back");
}
