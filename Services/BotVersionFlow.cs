using System.Text.Json;
using Adminbot.Application.Releases;
using Adminbot.Domain;
using Adminbot.Domain.Releases;
using Adminbot.Services;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

/// <summary>Private Telegram navigation shared by owned and tenant storefronts after their normal access checks.</summary>
/// <param name="history">Required immutable history for the running host.</param>
/// <param name="store">Required durable receipt store, independent of conversation and financial state.</param>
/// <param name="sessions">Required bot-scoped purchase sessions, consulted only to defer automatic delivery.</param>
/// <param name="logger">Operational diagnostics; never receives Telegram content or credentials.</param>
public sealed class BotVersionFlow(ReleaseHistory history, ReleaseNoticeStore store,
    XuiV3PurchaseSessionStore sessions, ILogger<BotVersionFlow> logger)
{
    /// <summary>Exact private reply-keyboard action shared across storefronts.</summary>
    public const string Menu = "🆕 تغییرات ربات";

    /// <summary>Reads the compiled, reviewed catalog, never a mutable server checkout or a tariff file.</summary>
    /// <returns>The complete version-matched history, safe for audience filtering, not direct forwarding.</returns>
    /// <exception cref="InvalidDataException">The current product is absent or newer entries were packaged.</exception>
    /// <remarks>Used by the host singleton and the offline artifact identity check.</remarks>
    /// <example><code>var current = BotVersionFlow.Load().Current;</code></example>
    internal static ReleaseHistory Load()
    {
        var assembly = typeof(BuildInfo).Assembly;
        const string prefix = "ProductReleases.";
        var names = assembly.GetManifestResourceNames().Where(name => name.StartsWith(prefix, StringComparison.Ordinal));
        return new ReleaseHistory(Version.Parse(BuildInfo.ProductVersion), names.Select(name =>
        {
            using var stream = assembly.GetManifestResourceStream(name);
            var notes = JsonSerializer.Deserialize<ReleaseNote[]>(stream, JsonSerializerOptions.Web);
            return new ProductRelease(Version.Parse(name[prefix.Length..^5]), notes);
        }));
    }

    /// <summary>Recognizes only exact menu navigation or a command addressed to the active bot.</summary>
    /// <param name="text">Optional incoming text, never a payment payload or a callback.</param>
    /// <param name="username">Optional current bot username, with or without the leading at sign.</param>
    /// <returns>True for an explicit history request; false for another bot or appended data.</returns>
    /// <remarks>No conversation state is read or reset.</remarks>
    internal static bool IsRequest(string text, string username) =>
        text?.Trim() is Menu or "/version" || (!string.IsNullOrWhiteSpace(username) &&
        string.Equals(text?.Trim(), "/version@" + username.TrimStart('@'), StringComparison.OrdinalIgnoreCase));

    /// <summary>Shows history on request or offers a single notice during safe, idle private navigation.</summary>
    /// <param name="client">Required Telegram transport for the current update, never a different tenant.</param>
    /// <param name="message">Authorized message containing the real sender and private chat id.</param>
    /// <param name="tenant">True only in the admitted tenant storefront; false in owned navigation.</param>
    /// <param name="token">Host cancellation for sending and local receipt writes.</param>
    /// <param name="welcome">Existing welcome for plain start/refresh, HTML for tenants and plain text for owned.
    /// Omit for manual requests, payment deep links and non-home navigation.</param>
    /// <param name="keyboard">Required existing bot-specific home keyboard when welcome is supplied.</param>
    /// <returns>True for history or an attempted combined welcome. Never resend the welcome after an uncertain result.</returns>
    /// <remarks>Call after membership checks and before free-text input. No automatic payment return, receipt,
    /// checkout, callback or deep link is eligible. Storage failure before claim leaves normal navigation intact.
    /// A home visit uses one Telegram call, not a separate message competing with the welcome.</remarks>
    /// <example><code>if (await versions.HandleAsync(client, message, true, token)) return;</code></example>
    public async Task<bool> HandleAsync(ITelegramBotClient client, Message message, bool tenant, CancellationToken token,
        string welcome = null, ReplyKeyboardMarkup keyboard = null)
    {
        var manual = IsRequest(message.Text, BotContextAccessor.CurrentBotUsername);
        if (message.Chat.Type != ChatType.Private || message.From is not { Id: > 0 } sender ||
            sender.Id != message.Chat.Id || sender.IsBot)
            return manual;

        if (manual)
        {
            foreach (var page in history.Pages(tenant, automatic: false))
                await client.SendMessage(message.Chat.Id, page, cancellationToken: token);
            return true;
        }

        var home = welcome != null && keyboard != null;
        var plainStart = TelegramNavigationCommandParser.TryParse(message.Text, BotContextAccessor.CurrentBotUsername,
            allowRefresh: !tenant, out var command) && string.IsNullOrEmpty(command.Payload);
        if ((home ? !plainStart : message.Text?.Trim() is not ("🏠منو" or "منوی اصلی" or
                "📋 تعرفه‌ها" or "تعرفه‌ها" or "💬 پشتیبانی" or "پشتیبانی" or "💻 ارتباط با ادمین" or ConnectionGuideFlow.MenuCommand))
            || sessions.TryGet(sender.Id, out _))
            return false;

        var botId = BotContextAccessor.CurrentBotId;
        var key = history.Current.SortKey;
        var attempted = false;
        try
        {
            var notice = history.Pages(tenant, automatic: true).SingleOrDefault();
            var text = home && notice != null
                ? welcome + "\n\n" + (tenant ? System.Net.WebUtility.HtmlEncode(notice) : notice)
                : notice;
            if (text?.Length > 4000)
                return false;
            if (!await store.ClaimAsync(botId, sender.Id, key, notice != null, token))
                return false;

            // A known refusal may be retried on another visit. A crash, 5xx or lost response stays uncertain.
            try
            {
                attempted = true;
                var sent = await client.SendMessage(message.Chat.Id, text,
                    parseMode: home && tenant ? ParseMode.Html : ParseMode.None,
                    replyMarkup: home ? keyboard : null, cancellationToken: token);
                if (sent == null)
                    return home;
            }
            catch (ApiRequestException ex) when (ex.ErrorCode is 400 or 403 or 429)
            {
                await store.CompleteAsync(botId, sender.Id, key, false, token);
                return home;
            }
            await store.CompleteAsync(botId, sender.Id, key, true, token);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            logger.LogDebug("Release notice deferred or uncertain. FailureType={FailureType}", ex.GetType().Name);
        }
        return home && attempted;
    }
}
