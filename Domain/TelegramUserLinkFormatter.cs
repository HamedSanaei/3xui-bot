using Adminbot.Telegram.Formatting;

namespace Adminbot.Domain
{
    /// <summary>Adapter that formats <see cref="CredUser"/> identities through <see cref="TelegramHtml"/>.</summary>
    /// <remarks>Preserves existing root-host callers while keeping Telegram HTML presentation inside <c>Adminbot.Telegram</c>.</remarks>
    public static class TelegramUserLinkFormatter
    {
        /// <summary>Builds a clickable HTML <c>tg://user?id=...</c> profile link for a credentials profile.</summary>
        /// <param name="user">Optional global credentials row; <c>null</c> produces an empty string.</param>
        /// <returns>HTML anchor tag safe for <c>ParseMode.Html</c>, or empty when <paramref name="user"/> is <c>null</c>.</returns>
        public static string HtmlUserLink(CredUser user) =>
            user == null
                ? string.Empty
                : TelegramHtml.BuildUserProfileLinkHtml(user.TelegramUserId, user.FirstName, user.LastName, user.Username);

        /// <summary>Formats a credentials profile username as HTML-safe <c>@username</c> or <c>ندارد</c>.</summary>
        /// <param name="user">Optional global credentials row.</param>
        /// <returns>HTML-safe username display string.</returns>
        public static string HtmlUsername(CredUser user) =>
            TelegramHtml.BuildUsernameHtml(user?.Username);

        /// <summary>Builds the four-line HTML user summary for administrative and financial Telegram audit notices.</summary>
        /// <param name="user">Optional global credentials row; <c>null</c> produces an empty string.</param>
        /// <returns>Multi-line HTML summary safe for <c>ParseMode.Html</c>.</returns>
        public static string HtmlSummary(CredUser user) =>
            user == null
                ? string.Empty
                : TelegramHtml.BuildUserSummaryHtml(
                    user.TelegramUserId,
                    user.FirstName,
                    user.LastName,
                    user.Username,
                    user.IsColleague);
    }
}
