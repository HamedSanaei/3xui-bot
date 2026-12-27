using Adminbot.Application.ClientDownloads;
using Adminbot.Domain;
using Adminbot.Telegram.Downloads;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace Adminbot.Services;

/// <summary>
/// Shared customer-facing transport adapter for the latest-client-software download menu.
/// </summary>
/// <remarks>
/// <para>
/// Owned and tenant bots both delegate here so a customer sees identical wording, identical inline buttons, and identical
/// release-selection results no matter which storefront they are using. All Persian wording, URLs, and inline keyboards
/// are produced by <see cref="ClientDownloadPresenter"/> inside <c>Adminbot.Telegram</c>; this adapter reads the live
/// global switch and sends through the authorized bot transport without touching orders, payments, wallets, or state.
/// </para>
/// </remarks>
internal static class ClientDownloadFlow
{
    /// <summary>
    /// Reports whether a message text is the download-menu reply-keyboard label.
    /// </summary>
    /// <param name="text">Incoming message text; may be null for non-text updates.</param>
    /// <returns><c>true</c> only for the exact menu label.</returns>
    internal static bool IsMenuRequest(string text) => ClientDownloadPresenter.IsMenuRequest(text);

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

        var content = ClientDownloadPresenter.BuildMenu(page);
        await botClient.SendMessage(chatId, content.Text,
            parseMode: content.ParseMode,
            replyMarkup: content.ReplyMarkup,
            cancellationToken: cancellationToken);
        return true;
    }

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
    /// sent. A provider outage is caught locally and rendered as temporarily unavailable without escaping into the
    /// update pipeline.
    /// </remarks>
    internal static async Task SendPlatformResultAsync(
        ITelegramBotClient botClient,
        ChatId chatId,
        IClientReleaseService releases,
        ClientDownloadPlatform platform,
        CancellationToken cancellationToken)
    {
        ClientReleaseResolution resolution = null;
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
        }

        var content = ClientDownloadPresenter.BuildPlatformResult(platform, resolution);
        await botClient.SendMessage(
            chatId,
            content.Text,
            parseMode: content.ParseMode,
            replyMarkup: content.ReplyMarkup,
            cancellationToken: cancellationToken);
    }
}
