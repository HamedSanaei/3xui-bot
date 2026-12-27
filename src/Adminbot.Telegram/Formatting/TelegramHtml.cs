using System.Globalization;
using System.Net;

namespace Adminbot.Telegram.Formatting;

/// <summary>
/// Shared Telegram HTML escaping, numeric formatting, support-link, user-link, and wallet-credit text helpers.
/// </summary>
/// <remarks>
/// All helpers are stateless and presentation-only: they perform no database queries, network requests, or balance
/// mutations, and preserve the exact Persian labels, culture rules, and HTML escaping used across owned and tenant bots.
/// </remarks>
public static class TelegramHtml
{
    private static readonly CultureInfo PersianIranCulture = new("fa-IR");

    /// <summary>
    /// Encodes dynamic text for safe interpolation into a Telegram <c>ParseMode.Html</c> message.
    /// </summary>
    /// <param name="value">Optional raw text to escape; <c>null</c> produces an empty string.</param>
    /// <returns>HTML-encoded text safe for Telegram HTML parse mode.</returns>
    /// <example><code>var safe = TelegramHtml.Encode(userInput);</code></example>
    public static string Encode(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

    /// <summary>
    /// Formats a whole-toman monetary value using the existing Persian (<c>fa-IR</c>) currency grouping.
    /// </summary>
    /// <param name="amountToman">Monetary value in whole Iranian toman.</param>
    /// <returns>Formatted amount followed by <c> تومان</c>.</returns>
    /// <remarks>Matches <c>DateHelper.FormatCurrency</c> byte-for-byte without recalculating any price.</remarks>
    /// <example><code>var label = TelegramHtml.FormatTomanFa(65_000);</code></example>
    public static string FormatTomanFa(long amountToman) =>
        amountToman.ToString("N0", PersianIranCulture) + " تومان";

    /// <summary>
    /// Formats a potentially fractional storefront display rate or subtotal without rounding its arithmetic.
    /// </summary>
    /// <param name="amountToman">Non-negative rate or subtotal in Iranian toman; up to four fractional digits are shown.</param>
    /// <returns>Culture-invariant grouped numeric text followed by <c> تومان</c>.</returns>
    /// <remarks>Presentation-only helper for tenant tariff and breakdown explanations; never alters payable order totals.</remarks>
    /// <example><code>var text = TelegramHtml.FormatDecimalTomanInvariant(4025.5m);</code></example>
    public static string FormatDecimalTomanInvariant(decimal amountToman)
    {
        var format = amountToman == decimal.Truncate(amountToman) ? "#,0" : "#,0.####";
        return amountToman.ToString(format, CultureInfo.InvariantCulture) + " تومان";
    }

    /// <summary>
    /// Formats a catalog lifetime multiplier for customer tariff and breakdown displays.
    /// </summary>
    /// <param name="multiplier">Positive lifetime price multiplier from the validated catalog.</param>
    /// <returns>Culture-invariant numeric text with up to four fractional digits.</returns>
    /// <example><code>var text = TelegramHtml.FormatLifetimeMultiplier(1.125);</code></example>
    public static string FormatLifetimeMultiplier(double multiplier) =>
        multiplier.ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>
    /// Formats a client traffic quota in binary GB or MB for customer summaries and account delivery messages.
    /// </summary>
    /// <param name="trafficBytes">Quota in bytes; when non-positive, <paramref name="fallbackTrafficGb"/> is converted.</param>
    /// <param name="fallbackTrafficGb">Optional whole-GB fallback used when <paramref name="trafficBytes"/> is non-positive.</param>
    /// <returns>Readable GB or MB text, or <c>نامشخص</c> when neither value is positive.</returns>
    /// <remarks>Uses binary GiB/MiB thresholds (<c>1024^3</c> and <c>1024^2</c>) to match XUI quota presentation.</remarks>
    /// <example><code>var size = TelegramHtml.FormatTrafficSize(10L * 1024 * 1024 * 1024);</code></example>
    public static string FormatTrafficSize(long trafficBytes, int fallbackTrafficGb = 0)
    {
        if (trafficBytes <= 0 && fallbackTrafficGb > 0)
            trafficBytes = fallbackTrafficGb * 1024L * 1024L * 1024L;

        if (trafficBytes <= 0)
            return "نامشخص";

        const decimal gb = 1024m * 1024m * 1024m;
        const decimal mb = 1024m * 1024m;
        if (trafficBytes >= (long)gb)
            return $"{trafficBytes / gb:0.##} GB";

        return $"{trafficBytes / mb:0.##} MB";
    }

    /// <summary>
    /// Builds a clickable HTML support link for an owned bot's configured public Telegram username.
    /// </summary>
    /// <param name="supportAccount">
    /// Owned-bot support account as <c>username</c>, <c>@username</c>, <c>t.me/username</c>, or <c>https://t.me/username</c>.
    /// </param>
    /// <returns>
    /// Clickable HTML anchor showing <c>@username</c>, or an empty string when no valid public username is configured.
    /// </returns>
    /// <remarks>
    /// Preserves owned-bot support formatting rules separately from tenant storefront support normalization so invalid
    /// values never render broken HTML or leak another brand's contact.
    /// </remarks>
    /// <example><code>var html = TelegramHtml.BuildOwnedSupportContactHtml("@support_team");</code></example>
    public static string BuildOwnedSupportContactHtml(string? supportAccount)
    {
        if (string.IsNullOrWhiteSpace(supportAccount))
            return string.Empty;

        var normalized = StripLeadingAtUrlPrefix(supportAccount.Trim());
        normalized = EnsureTelegramUrlScheme(normalized);

        if (Uri.TryCreate(normalized, UriKind.Absolute, out var uri) &&
            IsTelegramLinkHost(uri.Host))
        {
            normalized = uri.AbsolutePath.Trim('/');
        }

        normalized = normalized.Trim().TrimStart('@');
        if (string.IsNullOrWhiteSpace(normalized) ||
            normalized.Any(character => !(char.IsLetterOrDigit(character) || character == '_')))
        {
            return string.Empty;
        }

        var safeUsername = Encode(normalized);
        return $"<a href=\"https://t.me/{safeUsername}\">@{safeUsername}</a>";
    }

    /// <summary>
    /// Normalizes a tenant storefront owner's support contact into a canonical <c>@username</c> when valid.
    /// </summary>
    /// <param name="supportAccount">
    /// Owner-provided support text (<c>@username</c>, <c>username</c>, <c>t.me/username</c>, <c>telegram.me/username</c>,
    /// or an HTTPS Telegram link).
    /// </param>
    /// <returns>A canonical <c>@username</c> when valid for a public Telegram username; otherwise <c>null</c>.</returns>
    /// <remarks>Enforces Telegram's 5–32 ASCII letter/digit/underscore username rule.</remarks>
    /// <example><code>var normalized = TelegramHtml.NormalizeTenantSupportAccount("https://t.me/shop_support");</code></example>
    public static string? NormalizeTenantSupportAccount(string? supportAccount)
    {
        if (string.IsNullOrWhiteSpace(supportAccount))
            return null;

        var normalized = StripLeadingAtUrlPrefix(supportAccount.Trim());
        normalized = EnsureTelegramUrlScheme(normalized);

        if (Uri.TryCreate(normalized, UriKind.Absolute, out var uri) &&
            IsTelegramLinkHost(uri.Host))
        {
            normalized = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        }

        var username = normalized.Trim().TrimStart('@');
        return IsTelegramUsername(username) ? "@" + username : null;
    }

    /// <summary>
    /// Checks whether a bare username (without leading <c>@</c>) satisfies Telegram's public username shape.
    /// </summary>
    /// <param name="username">Candidate Telegram username without <c>@</c>.</param>
    /// <returns><c>true</c> when 5 to 32 ASCII letters, digits, or underscores; otherwise <c>false</c>.</returns>
    public static bool IsTelegramUsername(string? username) =>
        !string.IsNullOrWhiteSpace(username) &&
        username.Length is >= 5 and <= 32 &&
        username.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_');

    /// <summary>
    /// Builds HTML-safe support text for a tenant storefront customer message.
    /// </summary>
    /// <param name="supportAccount">Tenant-scoped support setting configured by the storefront owner; may be empty.</param>
    /// <returns>
    /// <c>ثبت نشده</c> when absent, a clickable <c>https://t.me/...</c> anchor for a valid username, or HTML-escaped
    /// trimmed plain text for non-username values.
    /// </returns>
    /// <example><code>var html = TelegramHtml.BuildTenantSupportContactHtml(tenant.SupportAccount);</code></example>
    public static string BuildTenantSupportContactHtml(string? supportAccount)
    {
        if (string.IsNullOrWhiteSpace(supportAccount))
            return "ثبت نشده";

        var normalized = NormalizeTenantSupportAccount(supportAccount);
        if (string.IsNullOrWhiteSpace(normalized))
            return Encode(supportAccount.Trim());

        var safeUsername = Encode(normalized.TrimStart('@'));
        return $"<a href=\"https://t.me/{safeUsername}\">@{safeUsername}</a>";
    }

    /// <summary>
    /// Builds an HTML <c>tg://user?id=...</c> profile link for a Telegram user without depending on ORM entities.
    /// </summary>
    /// <param name="telegramUserId">Numeric Telegram user id of the referenced account.</param>
    /// <param name="firstName">Optional Telegram first name.</param>
    /// <param name="lastName">Optional Telegram last name.</param>
    /// <param name="username">Optional Telegram username, with or without leading <c>@</c>.</param>
    /// <returns>An HTML anchor tag with an escaped display name, username, or numeric id fallback.</returns>
    /// <example><code>var link = TelegramHtml.BuildUserProfileLinkHtml(42, "Ali", null, "ali_user");</code></example>
    public static string BuildUserProfileLinkHtml(long telegramUserId, string? firstName, string? lastName, string? username)
    {
        var label = BuildUserDisplayName(telegramUserId, firstName, lastName, username);
        var href = $"tg://user?id={telegramUserId}";
        return $"<a href=\"{Encode(href)}\">{Encode(label)}</a>";
    }

    /// <summary>
    /// Formats a Telegram username as HTML-safe <c>@username</c> text or <c>ندارد</c> when missing.
    /// </summary>
    /// <param name="username">Optional Telegram username, with or without leading <c>@</c>.</param>
    /// <returns>HTML-safe username display text.</returns>
    public static string BuildUsernameHtml(string? username)
    {
        if (string.IsNullOrWhiteSpace(username))
            return "ندارد";

        var cleaned = username.Trim().TrimStart('@');
        return $"@{Encode(cleaned)}";
    }

    /// <summary>
    /// Builds the four-line HTML identity summary shown in administrative and financial Telegram audit notices.
    /// </summary>
    /// <param name="telegramUserId">Numeric Telegram user id.</param>
    /// <param name="firstName">Optional Telegram first name.</param>
    /// <param name="lastName">Optional Telegram last name.</param>
    /// <param name="username">Optional Telegram username.</param>
    /// <param name="isColleague"><c>true</c> for colleague role; <c>false</c> for ordinary customer role.</param>
    /// <returns>Multi-line HTML summary safe for <c>ParseMode.Html</c>.</returns>
    public static string BuildUserSummaryHtml(
        long telegramUserId,
        string? firstName,
        string? lastName,
        string? username,
        bool isColleague)
    {
        return $"👤 نام: {BuildUserProfileLinkHtml(telegramUserId, firstName, lastName, username)}\n" +
               $"🔹 یوزرنیم: {BuildUsernameHtml(username)}\n" +
               $"🆔 آیدی عددی: <code>{telegramUserId}</code>\n" +
               $"👥 نوع: <code>{Encode(isColleague ? "همکار" : "کاربر عادی")}</code>";
    }

    /// <summary>
    /// Combines one successful wallet top-up confirmation with its committed post-credit balance and activation guidance.
    /// </summary>
    /// <param name="confirmationText">Safe plain-text provider or administrator confirmation without a duplicate balance footer.</param>
    /// <param name="balanceAfter">Authoritative post-credit wallet balance in whole Iranian toman; may remain negative after debt repayment.</param>
    /// <returns>Plain-text Persian confirmation explaining that wallet funding alone never activates or renews an account.</returns>
    /// <remarks>
    /// Shared by owned wallet credits and approved tenant customer wallet top-ups. Presentation-only; performs no ledger
    /// or balance mutation.
    /// </remarks>
    /// <example><code>var body = TelegramHtml.BuildWalletCreditMessage("✅ واریز شما تایید شد.", 150_000);</code></example>
    public static string BuildWalletCreditMessage(string confirmationText, long balanceAfter) =>
        $"{confirmationText}\n\n💰 موجودی حساب شما پس از شارژ: {balanceAfter:N0} تومان\n\nمی‌توانید از این اعتبار برای خرید یا تمدید اکانت استفاده کنید.\n⚠️ تا زمانی که خرید یا تمدید را انجام ندهید، وضعیت اکانت شما مانند قبل باقی می‌ماند. شارژ حساب به‌تنهایی به معنی فعال شدن اکانت نیست.";

    /// <summary>Selects the customer-visible display label for a user profile link.</summary>
    /// <param name="telegramUserId">Numeric Telegram user id fallback.</param>
    /// <param name="firstName">Optional Telegram first name.</param>
    /// <param name="lastName">Optional Telegram last name.</param>
    /// <param name="username">Optional Telegram username fallback when no name parts are present.</param>
    /// <returns>Non-empty unescaped display text.</returns>
    private static string BuildUserDisplayName(long telegramUserId, string? firstName, string? lastName, string? username)
    {
        var fullName = string.Join(" ", new[] { firstName, lastName }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!.Trim()));

        if (!string.IsNullOrWhiteSpace(fullName))
            return fullName;

        if (!string.IsNullOrWhiteSpace(username))
            return "@" + username.Trim().TrimStart('@');

        return telegramUserId.ToString();
    }

    /// <summary>Removes an accidental leading <c>@</c> placed before a Telegram URL.</summary>
    /// <param name="value">Trimmed support account string.</param>
    /// <returns>String without the stray leading <c>@</c> on URL inputs.</returns>
    private static string StripLeadingAtUrlPrefix(string value) =>
        value.StartsWith("@http://", StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith("@https://", StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith("@t.me/", StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith("@telegram.me/", StringComparison.OrdinalIgnoreCase)
            ? value[1..]
            : value;

    /// <summary>Prepends <c>https://</c> to scheme-less <c>t.me/</c> or <c>telegram.me/</c> support links.</summary>
    /// <param name="value">Support string after leading <c>@</c> normalization.</param>
    /// <returns>URI-parseable string when it began with a recognized Telegram host.</returns>
    private static string EnsureTelegramUrlScheme(string value) =>
        value.StartsWith("t.me/", StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith("telegram.me/", StringComparison.OrdinalIgnoreCase)
            ? "https://" + value
            : value;

    /// <summary>Checks whether a parsed URI host is an official Telegram username host.</summary>
    /// <param name="host">Parsed URI host name.</param>
    /// <returns><c>true</c> for <c>t.me</c> or <c>telegram.me</c>; otherwise <c>false</c>.</returns>
    private static bool IsTelegramLinkHost(string host) =>
        string.Equals(host, "t.me", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(host, "telegram.me", StringComparison.OrdinalIgnoreCase);
}
