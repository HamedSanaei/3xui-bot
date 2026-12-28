using System.Text;
using Adminbot.Application.ClientDownloads;
using Adminbot.Domain;
using Adminbot.Telegram.Formatting;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace Adminbot.Telegram.Downloads;

/// <summary>
/// Pure Telegram presenter for the shared latest-client-software download menus, resolved platform links, and
/// super-admin global toggle panel.
/// </summary>
/// <remarks>
/// Performs no HTTP calls, release lookups, configuration writes, or Telegram sends. Owned and tenant adapters invoke
/// these builders after their own live availability and authorization checks.
/// </remarks>
public static class ClientDownloadPresenter
{
    /// <summary>Reports whether incoming message text is the exact download-menu reply-keyboard label.</summary>
    /// <param name="text">Incoming message text; may be <c>null</c> for non-text updates.</param>
    /// <returns><c>true</c> only for the exact trimmed menu command label.</returns>
    public static bool IsMenuRequest(string? text) =>
        !string.IsNullOrWhiteSpace(text) && text.Trim() == ClientDownloadCallbacks.OpenCommand;

    /// <summary>Renders an application-approved download menu page into Persian text and an inline keyboard.</summary>
    /// <param name="page">Immutable page produced by <see cref="GetClientDownloadMenu.Execute"/>.</param>
    /// <returns>Message payload ready to send as a new Telegram message.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="page"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="page"/> is an unrecognized subtype.</exception>
    /// <example><code>var content = ClientDownloadPresenter.BuildMenu(page);</code></example>
    public static TelegramMessageContent BuildMenu(DownloadMenuContent page)
    {
        ArgumentNullException.ThrowIfNull(page);

        string text;
        IEnumerable<InlineKeyboardButton> buttons;
        switch (page)
        {
            case DownloadMenuContent.Platforms platforms:
                text = "📲 دریافت آخرین نسخه نرم‌افزار\nنرم‌افزار یا سیستم‌عامل موردنظر را انتخاب کنید:";
                buttons = platforms.Options.Select(platform => InlineKeyboardButton.WithCallbackData(
                        ClientDownloadCallbacks.GetButtonLabel(platform), ClientDownloadCallbacks.Build(platform)))
                    .Append(InlineKeyboardButton.WithCallbackData("📲 Happ", ClientDownloadCallbacks.HappMenuCallback));
                break;
            case DownloadMenuContent.Happ happ:
                text = "📲 دریافت Happ\nنسخه مناسب دستگاه خود را انتخاب کنید:";
                buttons = happ.Options.Select(BuildHappButton)
                    .Append(InlineKeyboardButton.WithCallbackData("↩️ بازگشت به نرم‌افزارها", ClientDownloadCallbacks.PlatformMenuCallback));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(page));
        }

        return new TelegramMessageContent(
            text,
            new InlineKeyboardMarkup(buttons.Select(button => new[] { button })));
    }

    /// <summary>Renders a resolved platform link or a customer-safe unavailability notice.</summary>
    /// <param name="platform">Compile-time closed platform selected by the customer.</param>
    /// <param name="resolution">Release resolution returned by <see cref="IClientReleaseService"/>, or <c>null</c> on provider error.</param>
    /// <returns>Plain-text message with one direct vendor URL button on success, or a safe unavailable notice with no markup.</returns>
    /// <remarks>Cached stale links always include the explicit staleness notice and never claim fresh verification.</remarks>
    /// <example><code>var content = ClientDownloadPresenter.BuildPlatformResult(platform, resolution);</code></example>
    public static TelegramMessageContent BuildPlatformResult(
        ClientDownloadPlatform platform,
        ClientReleaseResolution? resolution)
    {
        if (resolution == null || !resolution.Success || resolution.Link == null)
            return new TelegramMessageContent(BuildUnavailableMessage(platform));

        var link = resolution.Link;
        var builder = new StringBuilder();
        switch (platform)
        {
            case ClientDownloadPlatform.Windows:
                builder.Append("🪟 آخرین نسخه پایدار v2rayN\n\n");
                break;
            case ClientDownloadPlatform.Android:
                builder.Append("🤖 آخرین نسخه پایدار v2rayNG\n\n");
                break;
            default:
                builder.Append("🍎 V2Box برای iOS\n\n");
                break;
        }

        if (link.IsStale)
        {
            // A cached value is never presented as freshly verified.
            builder.Append("ℹ️ آخرین نسخه دریافت‌شده از GitHub\n\n");
        }

        if (platform == ClientDownloadPlatform.Ios)
        {
            builder.Append("این نرم‌افزار برای iOS و Android قابل استفاده است.");
        }
        else
        {
            builder.Append($"نسخه: {link.Version}\n");
            builder.Append($"معماری: {link.Architecture}");
        }

        var buttonLabel = platform == ClientDownloadPlatform.Ios
            ? "📥 دریافت از App Store"
            : $"📥 دانلود {link.FileName}";

        var markup = new InlineKeyboardMarkup(new[]
        {
            new[] { InlineKeyboardButton.WithUrl(buttonLabel, link.DownloadUrl) }
        });

        return new TelegramMessageContent(builder.ToString(), markup);
    }

    /// <summary>Builds the customer-safe notice used when a platform download cannot be resolved.</summary>
    /// <param name="platform">Platform that failed to resolve.</param>
    /// <returns>Friendly Persian text containing no provider detail, URL, or exception text.</returns>
    public static string BuildUnavailableMessage(ClientDownloadPlatform platform) =>
        platform == ClientDownloadPlatform.Ios
            ? "در حال حاضر لینک دریافت در دسترس نیست. لطفاً کمی بعد دوباره تلاش کنید."
            : "در حال حاضر امکان دریافت آخرین نسخه از GitHub وجود ندارد. لطفاً کمی بعد دوباره تلاش کنید.";

    /// <summary>Builds the super-admin HTML status panel and revisioned toggle keyboard for the global download switch.</summary>
    /// <param name="enabled">Current live global switch value.</param>
    /// <param name="revision">Current monotonic revision encoded in callbacks to reject stale clicks.</param>
    /// <param name="issuedAtUnixSeconds">UTC Unix seconds when this panel markup was generated.</param>
    /// <param name="configurationPropertyName">Exact root JSON property name shown inside a code block.</param>
    /// <param name="callbackPrefix">Super-admin callback namespace prefix (for example <c>cdl:</c>).</param>
    /// <returns>HTML message with revisioned enable/disable and refresh inline buttons.</returns>
    public static TelegramMessageContent BuildAdminPanel(
        bool enabled,
        long revision,
        long issuedAtUnixSeconds,
        string configurationPropertyName,
        string callbackPrefix)
    {
        var builder = new StringBuilder("📥 <b>دانلود آخرین نسخه نرم‌افزار</b>\n\n");
        builder.AppendLine(
            $"وضعیت: {(enabled ? "✅ فعال" : "❌ غیرفعال")}\n" +
            $"<code>{TelegramHtml.Encode(configurationPropertyName)}</code>");
        builder.AppendLine();
        builder.Append("این تنظیم سراسری است و روی ربات اصلی و همه فروشگاه‌های tenant اثر می‌گذارد.");

        var desired = !enabled;
        var label = desired ? "✅ فعال کردن" : "❌ غیرفعال کردن";
        var markup = new InlineKeyboardMarkup(new[]
        {
            new[]
            {
                InlineKeyboardButton.WithCallbackData(
                    label,
                    $"{callbackPrefix}{revision}:{issuedAtUnixSeconds}:{(desired ? 1 : 0)}")
            },
            new[]
            {
                InlineKeyboardButton.WithCallbackData(
                    "🔄 تازه‌سازی",
                    $"{callbackPrefix}{revision}:{issuedAtUnixSeconds}:refresh")
            }
        });

        return new TelegramMessageContent(builder.ToString(), markup, ParseMode.Html);
    }

    /// <summary>Maps an approved Happ device to its fixed localized Telegram URL button.</summary>
    /// <param name="device">Device from the application catalog, never a raw URL or platform callback.</param>
    /// <returns>Direct URL button with unmodified official vendor download URL.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="device"/> has no reviewed destination.</exception>
    private static InlineKeyboardButton BuildHappButton(HappDevice device) => device switch
    {
        HappDevice.Android => InlineKeyboardButton.WithUrl("🤖 اندروید", "https://github.com/Happ-proxy/happ-android/releases/latest/download/Happ.apk"),
        HappDevice.Windows => InlineKeyboardButton.WithUrl("🪟 ویندوز — x64", "https://github.com/Happ-proxy/happ-desktop/releases/latest/download/setup-Happ.x64.exe"),
        HappDevice.MacOs => InlineKeyboardButton.WithUrl("🍎 مک‌اواس", "https://apps.apple.com/us/app/happ-proxy-utility/id6504287215?platform=mac"),
        HappDevice.Linux => InlineKeyboardButton.WithUrl("🐧 لینوکس — deb، x64", "https://github.com/Happ-proxy/happ-desktop/releases/latest/download/Happ.linux.x64.deb"),
        HappDevice.AppleTv => InlineKeyboardButton.WithUrl("📺 اپل تی‌وی", "https://apps.apple.com/us/app/happ-proxy-utility-for-tv/id6748297274"),
        HappDevice.AndroidTv => InlineKeyboardButton.WithUrl("📺 اندروید تی‌وی", "https://play.google.com/store/apps/details?id=com.happproxy"),
        _ => throw new ArgumentOutOfRangeException(nameof(device))
    };
}
