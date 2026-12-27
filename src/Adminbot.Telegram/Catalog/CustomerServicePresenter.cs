using Adminbot.Domain;
using Telegram.Bot.Types.ReplyMarkups;

namespace Adminbot.Telegram.Catalog;

/// <summary>
/// Shared customer-facing Persian labels, descriptions, and renewal keyboards for the three XUI service families.
/// </summary>
/// <remarks>
/// Presentation-only. Catalog keys, persisted metadata, role visibility, and financial pricing remain independent of
/// these labels. Both owned bots and tenant storefronts render the same wording through this presenter.
/// </remarks>
public static class CustomerServicePresenter
{
    /// <summary>Reply action for continuing a renewal in its verified current service family.</summary>
    public const string RenewSame = "تمدید همین نوع سرویس";

    /// <summary>Offers same-family continuation and cancellation after presenting the verified service.</summary>
    /// <returns>Reply keyboard without any target identifiers or authorization data.</returns>
    public static ReplyKeyboardMarkup SameServiceKeyboard() => new(new[]
    {
        new[] { new KeyboardButton(RenewSame) },
        new[] { new KeyboardButton("انصراف") }
    }) { ResizeKeyboard = true };

    /// <summary>Gets the customer-facing presentation label for one commercial service family.</summary>
    /// <param name="category">Closed global service family classified from the catalog.</param>
    /// <returns>Fixed Persian customer label distinguishing metered normal, national, and fair-usage unlimited plans.</returns>
    /// <example><code>var title = CustomerServicePresenter.Label(ServiceSalesCategory.Unlimited);</code></example>
    public static string Label(ServiceSalesCategory category) => category switch
    {
        ServiceSalesCategory.Unlimited => "بسته نامحدود با سقف مصرف",
        ServiceSalesCategory.National => "نت ملی",
        _ => "بسته حجمی عادی"
    };

    /// <summary>Explains the distinct service families present in a customer purchase keyboard.</summary>
    /// <param name="heading">Plain Persian prompt supplied by the active flow.</param>
    /// <param name="categories">Service categories already filtered by live availability and storefront pricing.</param>
    /// <returns>The prompt followed by one short explanation line per distinct available family.</returns>
    /// <example><code>var text = CustomerServicePresenter.ExplainChoices(prompt, categories);</code></example>
    public static string ExplainChoices(string heading, IEnumerable<ServiceSalesCategory> categories) =>
        heading + "\n\n" + string.Join("\n", categories.Distinct().Select(category =>
            $"{Label(category)} — " + (category switch
            {
                ServiceSalesCategory.Unlimited => "بستهٔ آماده با حجم و مدت مشخص و سقف مصرف.",
                ServiceSalesCategory.National => "برای زمانی که دسترسی به اینترنت بین‌الملل به‌شدت محدود است.",
                _ => "حجم و مدت را خودتان انتخاب می‌کنید."
            })));

    /// <summary>Builds a purchase or renewal ready-package label with family, title, fair-usage quota, duration, and price.</summary>
    /// <param name="category">Service family owning the package.</param>
    /// <param name="planDisplayName">Catalog display title of the ready package.</param>
    /// <param name="fairUsageGb">Fair-usage volume in gigabytes.</param>
    /// <param name="days">Package duration in days.</param>
    /// <param name="formattedPrice">Already formatted authoritative price from the active owned role or storefront policy.</param>
    /// <param name="replyKey">Optional catalog key appended in square brackets for reply-keyboard parsers.</param>
    /// <returns>Plain Telegram option text.</returns>
    /// <example><code>var caption = CustomerServicePresenter.PackageOption(ServiceSalesCategory.Unlimited, "اکو", 50, 31, price, "eco-m1");</code></example>
    public static string PackageOption(
        ServiceSalesCategory category,
        string planDisplayName,
        int fairUsageGb,
        int days,
        string formattedPrice,
        string? replyKey = null) =>
        $"{Label(category)} · {planDisplayName} · {fairUsageGb} گیگ · {days} روز · {formattedPrice}" +
        (string.IsNullOrEmpty(replyKey) ? string.Empty : $" [{replyKey}]");

    /// <summary>Builds an unambiguous reply button label for a compatible legacy renewal service.</summary>
    /// <param name="category">Service family of the compatible catalog candidate.</param>
    /// <param name="serviceKey">Stable catalog service key placed in square brackets.</param>
    /// <returns>Display label followed by the bracketed stable service key.</returns>
    public static string CategoryOption(ServiceSalesCategory category, string serviceKey) =>
        $"{Label(category)} [{serviceKey}]";

    /// <summary>Checks whether trimmed customer reply text matches one compatible catalog service candidate.</summary>
    /// <param name="normalizedInput">Trimmed non-empty customer reply text.</param>
    /// <param name="category">Commercial family of the candidate service.</param>
    /// <param name="serviceKey">Stable catalog service key.</param>
    /// <param name="displayName">Catalog display name preserved for legacy replies.</param>
    /// <returns><c>true</c> for an exact case-insensitive match against current or legacy labels; otherwise <c>false</c>.</returns>
    public static bool MatchesCategoryInput(
        string normalizedInput,
        ServiceSalesCategory category,
        string serviceKey,
        string displayName) =>
        string.Equals(normalizedInput, CategoryOption(category, serviceKey), StringComparison.OrdinalIgnoreCase) ||
        string.Equals(normalizedInput, serviceKey, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(normalizedInput, displayName, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(normalizedInput, Label(category), StringComparison.OrdinalIgnoreCase) ||
        string.Equals(normalizedInput, $"{displayName} [{serviceKey}]", StringComparison.OrdinalIgnoreCase);
}
