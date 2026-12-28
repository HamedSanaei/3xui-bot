using Adminbot.Application.Releases;
using Adminbot.Telegram.Formatting;
using Adminbot.Telegram.Guides;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace Adminbot.Telegram.Releases;

/// <summary>
/// Presentation plan for an automatic release notice during idle private navigation or a plain home welcome.
/// </summary>
/// <param name="HasNotice"><c>true</c> when the running release contains at least one public line for this storefront audience.</param>
/// <param name="ExceedsMessageLimit"><c>true</c> when the composed message exceeds Telegram's safe 4000-character bound and must be deferred without claiming.</param>
/// <param name="Message">Ready-to-send Telegram message when <paramref name="HasNotice"/> is true and within bounds; otherwise <c>null</c>.</param>
public sealed record AutomaticReleaseNoticePlan(
    bool HasNotice,
    bool ExceedsMessageLimit,
    TelegramMessageContent? Message);

/// <summary>
/// Pure Telegram presenter and command matcher for product release history and combined welcome notices.
/// </summary>
/// <remarks>
/// Keeps Persian headings, HTML escaping for tenant welcome combination, command matching, and idle-navigation triggers
/// in the Telegram layer while durable receipt deduplication and purchase-session checks remain in the host flow.
/// </remarks>
public static class ReleaseHistoryPresenter
{
    /// <summary>Exact private reply-keyboard action shared across owned and tenant storefronts.</summary>
    public const string MenuCommand = "🆕 تغییرات ربات";

    /// <summary>Conservative character ceiling below Telegram's 4096-character text message limit.</summary>
    public const int MaxMessageLength = 4000;

    /// <summary>Recognizes only the exact menu label or a <c>/version</c> command addressed to the active bot.</summary>
    /// <param name="text">Optional incoming Telegram message text; payloads and other bot mentions are rejected.</param>
    /// <param name="botUsername">Optional current bot username, with or without a leading <c>@</c>.</param>
    /// <returns><c>true</c> for an explicit history request; <c>false</c> otherwise.</returns>
    /// <remarks>No conversation state is read or reset.</remarks>
    /// <example><code>var ok = ReleaseHistoryPresenter.IsHistoryRequest("/version@ShopBot", "shopbot");</code></example>
    public static bool IsHistoryRequest(string? text, string? botUsername) =>
        text?.Trim() is MenuCommand or "/version" ||
        (!string.IsNullOrWhiteSpace(botUsername) &&
         string.Equals(text?.Trim(), "/version@" + botUsername.TrimStart('@'), StringComparison.OrdinalIgnoreCase));

    /// <summary>Checks whether non-home text is one of the safe idle navigation actions eligible for an automatic notice.</summary>
    /// <param name="text">Incoming private message text.</param>
    /// <returns><c>true</c> for safe read-only home/tariff/support/guide navigation buttons; otherwise <c>false</c>.</returns>
    /// <remarks>Free-text checkout, receipt, or renewal inputs return <c>false</c> so notices never disturb active flows.</remarks>
    public static bool IsSafeIdleNavigationTrigger(string? text) =>
        text?.Trim() is "🏠منو" or "منوی اصلی" or "📋 تعرفه‌ها" or "تعرفه‌ها" or
            "💬 پشتیبانی" or "پشتیبانی" or "💻 ارتباط با ادمین" or ConnectionGuidePresenter.MenuCommand;

    /// <summary>Formats one structured release page into customer-facing plain Persian text.</summary>
    /// <param name="page">Audience-filtered release page produced by <see cref="ReleaseHistory.SelectPages"/>.</param>
    /// <returns>Plain-text page with current or historical version heading and bulleted public outcomes.</returns>
    public static string FormatPage(ReleaseHistoryPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var heading = page.IsCurrent ? "🆕 نسخهٔ فعلی ربات" : "📌 نسخهٔ";
        return $"{heading} {page.Version}" + string.Concat(page.Lines.Select(line => $"\n• {line}"));
    }

    /// <summary>Builds all manual release-history pages visible to the selected storefront family.</summary>
    /// <param name="history">Immutable release history of the running artifact.</param>
    /// <param name="tenant"><c>true</c> for a tenant storefront; <c>false</c> for an owned bot.</param>
    /// <returns>Newest-first plain-text pages; always includes at least the running version header.</returns>
    public static IReadOnlyList<string> BuildHistoryPages(ReleaseHistory history, bool tenant)
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.SelectPages(tenant, automatic: false).Select(FormatPage).ToArray();
    }

    /// <summary>Composes the automatic release notice or combined home welcome message for one private visit.</summary>
    /// <param name="history">Immutable release history of the running artifact.</param>
    /// <param name="tenant"><c>true</c> for a tenant storefront (HTML welcome); <c>false</c> for an owned bot (plain welcome).</param>
    /// <param name="welcome">Optional plain/HTML welcome text when combining with a plain start/refresh visit.</param>
    /// <param name="keyboard">Optional home keyboard paired with <paramref name="welcome"/>.</param>
    /// <returns>
    /// Plan distinguishing no-notice (silent receipt), length-overflow deferral, and a ready-to-send Telegram message.
    /// </returns>
    /// <remarks>
    /// Tenant combined welcomes HTML-encode the plain release notice so user-visible notes can never break HTML parsing.
    /// </remarks>
    public static AutomaticReleaseNoticePlan ComposeAutomaticNotice(
        ReleaseHistory history,
        bool tenant,
        string? welcome = null,
        ReplyKeyboardMarkup? keyboard = null)
    {
        ArgumentNullException.ThrowIfNull(history);

        var page = history.SelectPages(tenant, automatic: true).SingleOrDefault();
        if (page == null)
            return new AutomaticReleaseNoticePlan(HasNotice: false, ExceedsMessageLimit: false, Message: null);

        var notice = FormatPage(page);
        var isHome = welcome != null && keyboard != null;
        var text = isHome
            ? welcome + "\n\n" + (tenant ? TelegramHtml.Encode(notice) : notice)
            : notice;

        if (text.Length > MaxMessageLength)
            return new AutomaticReleaseNoticePlan(HasNotice: true, ExceedsMessageLimit: true, Message: null);

        var message = new TelegramMessageContent(
            text,
            isHome ? keyboard : null,
            isHome && tenant ? ParseMode.Html : ParseMode.None);

        return new AutomaticReleaseNoticePlan(HasNotice: true, ExceedsMessageLimit: false, Message: message);
    }
}
