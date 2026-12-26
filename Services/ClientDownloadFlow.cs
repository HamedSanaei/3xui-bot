using Adminbot.Application.ClientDownloads;
using Adminbot.Domain;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace Adminbot.Services;

/// <summary>
/// Shared customer-facing user experience for the latest-client-software download menu.
/// </summary>
/// <remarks>
/// <para>
/// Owned and tenant bots both delegate here so a customer sees identical wording, identical inline buttons, and identical
/// release-selection results no matter which storefront they are using. The helper is stateless: it renders text and links
/// only, and never touches orders, payments, wallets, tenants, panel state, or conversation state.
/// </para>
/// <para>
/// Each menu query reads the live global switch; platform callbacks are gated by the dispatcher. Nothing
/// here can unblock a purchase, renewal, or settlement path.
/// </para>
/// </remarks>
internal static class ClientDownloadFlow
{
    /// <summary>
    /// Reports whether a message text is the download-menu reply-keyboard label.
    /// </summary>
    /// <param name="text">Incoming message text; may be null for non-text updates.</param>
    /// <returns><c>true</c> only for the exact menu label.</returns>
    /// <remarks>
    /// Matched as an exact high-level navigation label so a partially typed customer message can never be mistaken for it.
    /// </remarks>
    internal static bool IsMenuRequest(string text)
        => !string.IsNullOrWhiteSpace(text) && text.Trim() == ClientDownloadCallbacks.OpenCommand;

    /// <summary>Applies the shared download query and presents the requested page only if still enabled.</summary>
    /// <param name="botClient">Required client of the authorized owned or tenant bot, never a default fallback.</param>
    /// <param name="chatId">Telegram chat of the incoming message or acknowledged callback.</param>
    /// <param name="menu">Validated destination; the reply button always requests the platform selector.</param>
    /// <param name="availability">Live global switch shared by all storefronts, read once for this render.</param>
    /// <param name="cancellationToken">Current update lifetime for the Telegram send.</param>
    /// <returns>True after sending one new message; false if disabled and no message was sent.</returns>
    /// <remarks>Text handlers provide the bot-specific disabled keyboard. After acknowledging a callback, a disabled
    /// result is silent. No release lookup, download, state mutation or financial action occurs here.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">An enabled request used an unknown menu.</exception>
    /// <example><code>await ClientDownloadFlow.TrySendMenuAsync(client, chat, menu, availability, token);</code></example>
    internal static async Task<bool> TrySendMenuAsync(ITelegramBotClient botClient, ChatId chatId,
        ClientDownloadMenu menu, IClientDownloadAvailability availability, CancellationToken cancellationToken)
    {
        var page = GetClientDownloadMenu.Execute(menu, availability.Snapshot.Enabled);
        if (page is null) return false;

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
                throw new ArgumentOutOfRangeException(nameof(menu));
        }

        await botClient.SendMessage(chatId, text,
            replyMarkup: new InlineKeyboardMarkup(buttons.Select(button => new[] { button })),
            cancellationToken: cancellationToken);
        return true;
    }

    /// <summary>Maps an approved Happ device to its fixed localized Telegram link.</summary>
    /// <param name="device">Device from the application catalog, never a raw URL or a platform callback.</param>
    /// <returns>A direct URL button with no release-provider request.</returns>
    /// <remarks>Vendor latest/download links remain unmodified and are opened only by the customer.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The device has no reviewed destination.</exception>
    /// <example><code>var button = BuildHappButton(HappDevice.Android);</code></example>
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

    /// <summary>
    /// Resolves one platform and sends the customer the official download link.
    /// </summary>
    /// <param name="botClient">Telegram client of the bot that received the customer's request.</param>
    /// <param name="chatId">Chat that should receive the result.</param>
    /// <param name="releases">Shared release resolver used identically by owned and tenant bots.</param>
    /// <param name="platform">Platform selected by an inline button.</param>
    /// <param name="cancellationToken">Cancellation token for provider and Telegram work.</param>
    /// <returns>A task that completes after a link or a friendly unavailability notice is sent.</returns>
    /// <remarks>
    /// The archive and APK are never uploaded or proxied through Telegram: only the vendor's own absolute HTTPS URL is
    /// sent, which keeps server bandwidth and Telegram file-size limits out of the picture. A resolution failure is
    /// reported as temporarily unavailable rather than as a guessed or partially reconstructed link.
    /// </remarks>
    internal static async Task SendPlatformResultAsync(
        ITelegramBotClient botClient,
        ChatId chatId,
        IClientReleaseService releases,
        ClientDownloadPlatform platform,
        CancellationToken cancellationToken)
    {
        ClientReleaseResolution resolution;
        try
        {
            resolution = await releases.GetLatestAsync(platform, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // A provider outage must never escape into the Telegram update pipeline.
            await botClient.SendMessage(
                chatId,
                BuildUnavailableMessage(platform),
                cancellationToken: cancellationToken);
            return;
        }

        if (!resolution.Success || resolution.Link == null)
        {
            await botClient.SendMessage(
                chatId,
                BuildUnavailableMessage(platform),
                cancellationToken: cancellationToken);
            return;
        }

        var link = resolution.Link;
        var builder = new System.Text.StringBuilder();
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

        await botClient.SendMessage(
            chatId,
            builder.ToString(),
            replyMarkup: new InlineKeyboardMarkup(new[]
            {
                new[] { InlineKeyboardButton.WithUrl(buttonLabel, link.DownloadUrl) }
            }),
            cancellationToken: cancellationToken);
    }

    /// <summary>Builds the friendly notice used when a platform's download cannot be resolved right now.</summary>
    /// <param name="platform">Platform that failed to resolve.</param>
    /// <returns>Customer-safe Persian text with no provider detail, URL, or exception text.</returns>
    private static string BuildUnavailableMessage(ClientDownloadPlatform platform)
        => platform == ClientDownloadPlatform.Ios
            ? "در حال حاضر لینک دریافت در دسترس نیست. لطفاً کمی بعد دوباره تلاش کنید."
            : "در حال حاضر امکان دریافت آخرین نسخه از GitHub وجود ندارد. لطفاً کمی بعد دوباره تلاش کنید.";
}
