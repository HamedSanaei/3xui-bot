using System.Text;
using Adminbot.Domain;
using Adminbot.Telegram.Catalog;
using Adminbot.Telegram.Formatting;

namespace Adminbot.Telegram.Tariffs;

/// <summary>Authoritative metered price-breakdown values rendered for an owned-bot confirmation or zero-markup tenant preview.</summary>
/// <param name="TrafficGb">Purchased traffic in whole GB.</param>
/// <param name="PricePerGbToman">Authoritative role rate per GB in whole toman.</param>
/// <param name="TrafficSubtotalToman">Traffic subtotal in whole toman.</param>
/// <param name="DurationDays">Duration in whole days; zero means lifetime.</param>
/// <param name="PricePerDayToman">Authoritative role rate per day in whole toman.</param>
/// <param name="DurationSubtotalToman">Duration subtotal in whole toman.</param>
/// <param name="LifetimePriceMultiplier">Catalog lifetime multiplier applied when <paramref name="IsLifetime"/> is true.</param>
/// <param name="IsLifetime"><c>true</c> for a lifetime duration; <c>false</c> for a finite day count.</param>
/// <param name="RawTotalToman">Exact pre-rounding total in toman, used only to display the upward-rounding indicator.</param>
/// <param name="TotalPriceToman">Authoritative rounded whole-toman unit price.</param>
public sealed record MeteredBreakdownView(
    int TrafficGb,
    long PricePerGbToman,
    long TrafficSubtotalToman,
    int DurationDays,
    long PricePerDayToman,
    long DurationSubtotalToman,
    double LifetimePriceMultiplier,
    bool IsLifetime,
    decimal RawTotalToman,
    long TotalPriceToman);

/// <summary>Authoritative storefront metered price-breakdown values for manual or positive-markup tenant previews.</summary>
/// <param name="TrafficGb">Purchased traffic in whole GB.</param>
/// <param name="EffectivePricePerGbToman">Effective storefront display rate per GB in toman (may be fractional).</param>
/// <param name="TrafficSubtotalToman">Unrounded display traffic subtotal in toman.</param>
/// <param name="DurationDays">Duration in whole days; zero means lifetime.</param>
/// <param name="EffectivePricePerDayToman">Effective storefront display rate per day in toman.</param>
/// <param name="DurationSubtotalToman">Unrounded display duration subtotal in toman.</param>
/// <param name="LifetimePriceMultiplier">Catalog lifetime multiplier applied when <paramref name="IsLifetime"/> is true.</param>
/// <param name="IsLifetime"><c>true</c> for a lifetime duration; <c>false</c> for a finite day count.</param>
/// <param name="RawTotalToman">Exact unrounded total in toman for checking whether upward rounding occurred.</param>
/// <param name="SalePriceToman">Authoritative final whole-toman storefront sale price.</param>
public sealed record TenantMeteredBreakdownView(
    int TrafficGb,
    decimal EffectivePricePerGbToman,
    decimal TrafficSubtotalToman,
    int DurationDays,
    decimal EffectivePricePerDayToman,
    decimal DurationSubtotalToman,
    double LifetimePriceMultiplier,
    bool IsLifetime,
    decimal RawTotalToman,
    long SalePriceToman);

/// <summary>Immutable view model for an owned-bot purchase confirmation summary.</summary>
/// <param name="Category">Commercial service family of the selected offering.</param>
/// <param name="AccountCount">Normalized account count (1–10).</param>
/// <param name="IsUnlimited"><c>true</c> for a fair-usage unlimited package; <c>false</c> for a metered plan.</param>
/// <param name="TrafficBytes">Quota in bytes.</param>
/// <param name="TrafficGb">Whole-GB fallback when <paramref name="TrafficBytes"/> is non-positive.</param>
/// <param name="DurationDays">Term in days; zero or negative means lifetime.</param>
/// <param name="LimitIp">Allowed concurrent users for unlimited packages.</param>
/// <param name="UnitPriceToman">Authoritative whole-toman price per account.</param>
/// <param name="TotalPriceToman">Authoritative whole-toman batch total.</param>
/// <param name="UserComment">Optional customer comment displayed verbatim as plain text.</param>
/// <param name="MeteredBreakdown">Optional metered component breakdown; omitted for unlimited packages.</param>
public sealed record PurchaseSummaryView(
    ServiceSalesCategory Category,
    int AccountCount,
    bool IsUnlimited,
    long TrafficBytes,
    int TrafficGb,
    int DurationDays,
    int LimitIp,
    long UnitPriceToman,
    long TotalPriceToman,
    string? UserComment,
    MeteredBreakdownView? MeteredBreakdown);

/// <summary>One visible unlimited plan row in an owned or tenant tariff listing.</summary>
/// <param name="DisplayName">Catalog display title of the package.</param>
/// <param name="Days">Duration in days.</param>
/// <param name="FairUsageGb">Fair-usage volume in GB.</param>
/// <param name="MaxUsers">Maximum simultaneous users.</param>
/// <param name="PriceToman">Authoritative whole-toman role or storefront sale price.</param>
public sealed record TariffUnlimitedPlanView(
    string DisplayName,
    int Days,
    int FairUsageGb,
    int MaxUsers,
    long PriceToman);

/// <summary>One visible enabled service section in an owned-bot tariff message.</summary>
/// <param name="ServiceKey">Stable catalog key (used only to pick the national vs normal icon).</param>
/// <param name="DisplayName">Catalog display title of the service.</param>
/// <param name="IsUnlimited"><c>true</c> for an unlimited package catalog; <c>false</c> for a metered service.</param>
/// <param name="UnlimitedPlans">Ordered visible unlimited plans when <paramref name="IsUnlimited"/> is true.</param>
/// <param name="PricePerGbToman">Role per-GB rate in whole toman for metered services.</param>
/// <param name="VisibleTrafficOptionsGb">Visible traffic presets in GB for metered services.</param>
/// <param name="ShowDailyPrice"><c>true</c> when a positive daily rate and at least one finite duration exist.</param>
/// <param name="PricePerDayToman">Role per-day rate in whole toman when <paramref name="ShowDailyPrice"/> is true.</param>
/// <param name="ShowLifetimeMultiplier"><c>true</c> when lifetime pricing uses a daily rate or non-unit multiplier.</param>
/// <param name="LifetimePriceMultiplier">Catalog lifetime price multiplier.</param>
/// <param name="DurationLabels">Pre-ordered formatted duration labels for metered services.</param>
public sealed record OwnedTariffServiceView(
    string ServiceKey,
    string DisplayName,
    bool IsUnlimited,
    IReadOnlyList<TariffUnlimitedPlanView> UnlimitedPlans,
    long PricePerGbToman,
    IReadOnlyList<int> VisibleTrafficOptionsGb,
    bool ShowDailyPrice,
    long PricePerDayToman,
    bool ShowLifetimeMultiplier,
    double LifetimePriceMultiplier,
    IReadOnlyList<string> DurationLabels);

/// <summary>One visible priced service section in a tenant storefront tariff message.</summary>
/// <param name="ServiceKey">Stable catalog key (used only to pick the national vs normal icon).</param>
/// <param name="DisplayName">Catalog display title of the service.</param>
/// <param name="IsUnlimited"><c>true</c> for an unlimited package section; <c>false</c> for a metered service.</param>
/// <param name="UnlimitedPlans">Ordered priced unlimited plans when <paramref name="IsUnlimited"/> is true.</param>
/// <param name="VisibleTrafficOptionsGb">Visible traffic presets in GB for metered services.</param>
/// <param name="DurationNames">Ordered enabled duration display names.</param>
/// <param name="CustomDurationRange">Optional inclusive custom-day range when enabled for this service.</param>
/// <param name="EffectivePricePerGbToman">Effective storefront rate per GB in toman.</param>
/// <param name="ShowDailyPrice"><c>true</c> when the service configures a positive daily rate.</param>
/// <param name="EffectivePricePerDayToman">Effective storefront rate per day in toman.</param>
/// <param name="ShowLifetimeMultiplier"><c>true</c> when a lifetime option uses a daily rate or non-unit multiplier.</param>
/// <param name="LifetimePriceMultiplier">Catalog lifetime price multiplier.</param>
/// <param name="SampleFormula">Optional pre-built sample calculation formula (without the final <c>= price</c>).</param>
/// <param name="SamplePriceToman">Optional authoritative sample sale total in whole toman.</param>
public sealed record TenantTariffServiceView(
    string ServiceKey,
    string DisplayName,
    bool IsUnlimited,
    IReadOnlyList<TariffUnlimitedPlanView> UnlimitedPlans,
    IReadOnlyList<int> VisibleTrafficOptionsGb,
    IReadOnlyList<string> DurationNames,
    (int MinDays, int MaxDays)? CustomDurationRange,
    decimal EffectivePricePerGbToman,
    bool ShowDailyPrice,
    decimal EffectivePricePerDayToman,
    bool ShowLifetimeMultiplier,
    double LifetimePriceMultiplier,
    string? SampleFormula,
    long? SamplePriceToman);

/// <summary>Immutable presentation view for a newly created XUI v3 account delivery message.</summary>
/// <param name="Success"><c>true</c> when creation succeeded; <c>false</c> to render the safe error fallback.</param>
/// <param name="SafeFailureMessage">User-safe Persian failure description when <paramref name="Success"/> is false.</param>
/// <param name="IsUnlimited"><c>true</c> when the created account uses fair-usage unlimited labeling.</param>
/// <param name="Email">Panel client email/account name.</param>
/// <param name="TrafficBytes">Provisioned quota in bytes.</param>
/// <param name="TrafficGb">Whole-GB fallback when <paramref name="TrafficBytes"/> is non-positive.</param>
/// <param name="FormattedExpiry">Pre-formatted Persian expiry string (first-use days, lifetime, or Solar Hijri timestamp).</param>
/// <param name="SubLink">Optional subscription link shown inside a code block with QR instructions.</param>
public sealed record CreatedAccountView(
    bool Success,
    string? SafeFailureMessage,
    bool IsUnlimited,
    string? Email,
    long TrafficBytes,
    int TrafficGb,
    string FormattedExpiry,
    string? SubLink);

/// <summary>
/// Pure Persian presenters for owned and tenant tariffs, metered price breakdowns, purchase summaries, duration
/// prompts, and created-account delivery cards.
/// </summary>
/// <remarks>
/// These builders perform no pricing arithmetic, catalog I/O, wallet mutations, or Telegram delivery. Callers resolve
/// authoritative prices and permissions first, then pass immutable view models here.
/// </remarks>
public static class TariffPresenter
{
    /// <summary>Appends custom-day instructions and inclusive range to a duration-selection prompt when supported.</summary>
    /// <param name="heading">Existing Persian prompt or validation message.</param>
    /// <param name="supportsCustomDuration"><c>true</c> only when custom day entry is currently enabled for the service.</param>
    /// <param name="minimumDays">Inclusive minimum custom day count.</param>
    /// <param name="maximumDays">Inclusive maximum custom day count.</param>
    /// <returns>Plain Persian text safe for both plain and HTML messages.</returns>
    public static string BuildDurationSelectionText(
        string? heading,
        bool supportsCustomDuration,
        int minimumDays,
        int maximumDays)
    {
        var prompt = heading?.TrimEnd() ?? string.Empty;
        if (!supportsCustomDuration)
            return prompt;

        return prompt +
               "\n\nیا تعداد روز دلخواه را فقط به‌صورت عدد بفرستید." +
               "\nمثلاً عدد 3 یعنی 3 روز." +
               $"\nبازه مجاز: {minimumDays} تا {maximumDays} روز.";
    }

    /// <summary>Formats a persisted duration key for user-visible order details without exposing raw custom keys.</summary>
    /// <param name="durationKey">Original duration key stored in state or an order.</param>
    /// <param name="customDays">Parsed custom day count when <paramref name="durationKey"/> is a canonical <c>days-N</c> key; otherwise <c>null</c>.</param>
    /// <returns>Persian custom-day label or the original key (empty string for null).</returns>
    public static string FormatDurationSelectionKey(string? durationKey, int? customDays) =>
        customDays.HasValue ? $"{customDays.Value} روز (دلخواه)" : durationKey ?? string.Empty;

    /// <summary>Formats an authoritative metered unit-price breakdown for an owned-bot confirmation message.</summary>
    /// <param name="breakdown">Authoritative breakdown view; <c>null</c> produces an empty string.</param>
    /// <returns>Plain Persian text without Telegram markup.</returns>
    public static string BuildMeteredPriceBreakdownText(MeteredBreakdownView? breakdown)
    {
        if (breakdown == null)
            return string.Empty;

        var builder = new StringBuilder();
        builder.AppendLine("جزئیات محاسبه قیمت هر اکانت:");
        builder.AppendLine(
            $"• حجم: {breakdown.TrafficGb} GB × نرخ هر گیگ {TelegramHtml.FormatTomanFa(breakdown.PricePerGbToman)} " +
            $"= جمع حجم {TelegramHtml.FormatTomanFa(breakdown.TrafficSubtotalToman)}");

        if (breakdown.IsLifetime)
        {
            var roundingText = breakdown.RawTotalToman == breakdown.TotalPriceToman
                ? string.Empty
                : " (گرد شده رو به بالا)";
            builder.AppendLine(
                $"• زمان نامحدود: جمع حجم × ضریب {TelegramHtml.FormatLifetimeMultiplier(breakdown.LifetimePriceMultiplier)} " +
                $"= {TelegramHtml.FormatTomanFa(breakdown.TotalPriceToman)}{roundingText}");
        }
        else
        {
            builder.AppendLine(
                $"• زمان: {breakdown.DurationDays} روز × نرخ هر روز {TelegramHtml.FormatTomanFa(breakdown.PricePerDayToman)} " +
                $"= جمع زمان {TelegramHtml.FormatTomanFa(breakdown.DurationSubtotalToman)}");
        }

        builder.Append($"• جمع قیمت هر اکانت: {TelegramHtml.FormatTomanFa(breakdown.TotalPriceToman)}");
        return builder.ToString();
    }

    /// <summary>Formats a storefront metered price breakdown for positive-markup or manual-mode tenant previews.</summary>
    /// <param name="breakdown">Authoritative storefront display breakdown; never exposes colleague cost or owner profit.</param>
    /// <returns>Plain Persian text explaining the storefront sale price.</returns>
    public static string BuildTenantMeteredPriceBreakdownText(TenantMeteredBreakdownView breakdown)
    {
        ArgumentNullException.ThrowIfNull(breakdown);

        var builder = new StringBuilder();
        builder.AppendLine("جزئیات محاسبه قیمت:");
        builder.AppendLine(
            $"• حجم: {breakdown.TrafficGb} GB × نرخ هر گیگ {TelegramHtml.FormatDecimalTomanInvariant(breakdown.EffectivePricePerGbToman)} " +
            $"= جمع حجم {TelegramHtml.FormatDecimalTomanInvariant(breakdown.TrafficSubtotalToman)}");

        if (breakdown.IsLifetime)
        {
            builder.AppendLine(
                $"• زمان نامحدود: جمع حجم × ضریب {TelegramHtml.FormatLifetimeMultiplier(breakdown.LifetimePriceMultiplier)} " +
                $"= {TelegramHtml.FormatTomanFa(breakdown.SalePriceToman)}");
        }
        else
        {
            builder.AppendLine(
                $"• زمان: {breakdown.DurationDays} روز × نرخ هر روز {TelegramHtml.FormatDecimalTomanInvariant(breakdown.EffectivePricePerDayToman)} " +
                $"= جمع زمان {TelegramHtml.FormatDecimalTomanInvariant(breakdown.DurationSubtotalToman)}");
        }

        var roundingText = breakdown.RawTotalToman == breakdown.SalePriceToman ? string.Empty : " (گرد شده رو به بالا)";
        builder.Append($"• جمع قیمت: {TelegramHtml.FormatTomanFa(breakdown.SalePriceToman)}{roundingText}");
        return builder.ToString();
    }

    /// <summary>Builds the plain-text owned-bot purchase confirmation summary from an already resolved price snapshot.</summary>
    /// <param name="view">Authoritative summary view model.</param>
    /// <returns>Plain Persian Telegram summary ready for preview confirmation.</returns>
    public static string BuildPurchaseSummaryText(PurchaseSummaryView view)
    {
        ArgumentNullException.ThrowIfNull(view);

        var text = "سفارش جدید\n";
        text += $"نوع سرویس: {CustomerServicePresenter.Label(view.Category)}\n";
        text += $"تعداد اکانت: {view.AccountCount}\n";
        text += view.IsUnlimited
            ? $"حد مصرف منصفانه هر اکانت: {TelegramHtml.FormatTrafficSize(view.TrafficBytes, view.TrafficGb)}\n"
            : $"حجم هر اکانت: {TelegramHtml.FormatTrafficSize(view.TrafficBytes, view.TrafficGb)}\n";

        text += view.DurationDays <= 0
            ? "مدت: نامحدود\n"
            : $"مدت: {view.DurationDays} روز\n";

        if (view.IsUnlimited)
            text += $"تعداد کاربر مجاز: {view.LimitIp}\n";

        var priceBreakdownText = BuildMeteredPriceBreakdownText(view.MeteredBreakdown);
        if (!string.IsNullOrWhiteSpace(priceBreakdownText))
            text += $"\n{priceBreakdownText}\n";

        text += $"قیمت هر اکانت: {TelegramHtml.FormatTomanFa(view.UnitPriceToman)}\n";
        text += $"قیمت کل: {TelegramHtml.FormatTomanFa(view.TotalPriceToman)}\n";
        if (!string.IsNullOrWhiteSpace(view.UserComment))
            text += $"کامنت: {view.UserComment}\n";

        text += "\nبرای ساخت اکانت، تایید نهایی را بزنید.";
        return text;
    }

    /// <summary>Builds the HTML tariff listing shown to owned-bot regular customers and colleagues.</summary>
    /// <param name="isColleague"><c>true</c> for colleague header label; <c>false</c> for ordinary customer label.</param>
    /// <param name="services">Ordered enabled services already filtered for the caller's role.</param>
    /// <returns>HTML-formatted Persian tariff text safe for <c>ParseMode.Html</c>.</returns>
    public static string BuildOwnedTariffsHtml(bool isColleague, IEnumerable<OwnedTariffServiceView> services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var roleText = isColleague ? "همکار" : "کاربر عادی";
        var builder = new StringBuilder();
        builder.AppendLine("📋 <b>تعرفه سرویس‌ها</b>");
        builder.AppendLine($"نوع حساب شما: <code>{TelegramHtml.Encode(roleText)}</code>");
        builder.AppendLine();
        builder.AppendLine("⭐ پیشنهاد ما برای استفاده روزمره، پلن‌های نامحدود با حد مصرف منصفانه است.");
        builder.AppendLine("🛡 برای شرایط قطعی اینترنت، اختلال شدید یا شرایط جنگی، حتماً یک کانفیگ <b>نت ملی</b> با زمان انقضای <b>نامحدود</b> هم داشته باشید.");
        builder.AppendLine("📍 در حال حاضر لوکیشن‌های آلمان، آمریکا و فنلاند فعال هستند و به‌زودی لوکیشن‌های بیشتری مثل ترکیه هم اضافه می‌شود.");

        foreach (var service in services)
        {
            builder.AppendLine();
            builder.AppendLine("━━━━━━━━━━━━");

            if (service.IsUnlimited)
            {
                builder.AppendLine($"♾ <b>{TelegramHtml.Encode(service.DisplayName)}</b>");
                foreach (var plan in service.UnlimitedPlans)
                {
                    builder.AppendLine($"• <b>{TelegramHtml.Encode(plan.DisplayName)}</b>");
                    builder.AppendLine($"  مدت: <code>{plan.Days} روز</code> | حد مصرف منصفانه: <code>{plan.FairUsageGb} GB</code>");
                    builder.AppendLine($"  کاربران مجاز: <code>{plan.MaxUsers}</code> | قیمت: <code>{TelegramHtml.Encode(TelegramHtml.FormatTomanFa(plan.PriceToman))}</code>");
                }
            }
            else
            {
                var titleIcon = string.Equals(service.ServiceKey, "national", StringComparison.OrdinalIgnoreCase) ? "🛡" : "🌐";
                builder.AppendLine($"{titleIcon} <b>{TelegramHtml.Encode(service.DisplayName)}</b>");
                builder.AppendLine($"قیمت هر گیگ: <code>{TelegramHtml.Encode(TelegramHtml.FormatTomanFa(service.PricePerGbToman))}</code>");

                if (service.VisibleTrafficOptionsGb.Count > 0)
                    builder.AppendLine($"حجم‌ها: <code>{TelegramHtml.Encode(string.Join(" / ", service.VisibleTrafficOptionsGb.Select(x => $"{x}GB")))}</code>");

                if (service.ShowDailyPrice)
                    builder.AppendLine($"هزینه هر روز: <code>{TelegramHtml.Encode(TelegramHtml.FormatTomanFa(service.PricePerDayToman))}</code>");
                if (service.ShowLifetimeMultiplier)
                    builder.AppendLine($"ضریب مدت نامحدود: <code>{TelegramHtml.Encode(TelegramHtml.FormatLifetimeMultiplier(service.LifetimePriceMultiplier))}</code>");

                if (service.DurationLabels.Count > 0)
                    builder.AppendLine($"مدت‌ها: <code>{TelegramHtml.Encode(string.Join(" / ", service.DurationLabels))}</code>");
            }
        }

        builder.AppendLine();
        builder.AppendLine("برای خرید از «💳خرید اکانت جدید» و برای افزایش موجودی از «💰شارژ حساب کاربری» استفاده کنید.");
        return builder.ToString();
    }

    /// <summary>Builds the HTML tariff listing shown to customers of one tenant storefront.</summary>
    /// <param name="services">Ordered priced storefront services; colleague cost and owner profit are never included.</param>
    /// <returns>HTML-formatted Persian storefront tariff text safe for <c>ParseMode.Html</c>.</returns>
    public static string BuildTenantTariffsHtml(IEnumerable<TenantTariffServiceView> services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var builder = new StringBuilder();
        builder.AppendLine("📋 <b>تعرفه‌های فروشگاه</b>");
        builder.AppendLine();
        builder.AppendLine("✨ برای استفاده روزمره، پلن‌های نامحدود با حد مصرف منصفانه پیشنهاد می‌شوند.");
        builder.AppendLine("🌍 لوکیشن‌های فعال فعلی: آلمان، آمریکا و فنلاند. لوکیشن‌های بیشتری هم به‌زودی اضافه می‌شود.");
        builder.AppendLine();
        var visibleServices = 0;

        foreach (var service in services)
        {
            visibleServices++;
            var serviceIcon = service.IsUnlimited
                ? "🚀"
                : string.Equals(service.ServiceKey, "national", StringComparison.OrdinalIgnoreCase) ? "🌐" : "🌍";
            builder.AppendLine($"{serviceIcon} <b>{TelegramHtml.Encode(service.DisplayName)}</b>");

            if (service.IsUnlimited)
            {
                foreach (var plan in service.UnlimitedPlans)
                {
                    builder.AppendLine(
                        $"• {TelegramHtml.Encode(plan.DisplayName)} | حد مصرف منصفانه <code>{plan.FairUsageGb} GB</code> | کاربر مجاز <code>{plan.MaxUsers}</code> | <b>{TelegramHtml.Encode(TelegramHtml.FormatTomanFa(plan.PriceToman))}</b>");
                }
            }
            else
            {
                var traffic = string.Join("، ", service.VisibleTrafficOptionsGb.Select(x => $"{x}GB"));
                builder.AppendLine($"💾 حجم‌های قابل انتخاب: <code>{TelegramHtml.Encode(traffic)}</code>");

                var durationNames = string.Join("، ", service.DurationNames);
                if (!string.IsNullOrWhiteSpace(durationNames))
                    builder.AppendLine($"⏳ مدت‌های فعال: <code>{TelegramHtml.Encode(durationNames)}</code>");

                if (service.CustomDurationRange is { } range)
                {
                    builder.AppendLine($"🗓 مدت دلخواه: <code>{range.MinDays} تا {range.MaxDays} روز</code>");
                }

                builder.AppendLine($"💰 نرخ هر گیگ: <b>{TelegramHtml.Encode(TelegramHtml.FormatDecimalTomanInvariant(service.EffectivePricePerGbToman))}</b>");
                if (service.ShowDailyPrice)
                    builder.AppendLine($"📅 نرخ هر روز: <b>{TelegramHtml.Encode(TelegramHtml.FormatDecimalTomanInvariant(service.EffectivePricePerDayToman))}</b>");

                if (service.ShowLifetimeMultiplier)
                {
                    builder.AppendLine($"♾ ضریب مدت نامحدود: <code>{TelegramHtml.Encode(TelegramHtml.FormatLifetimeMultiplier(service.LifetimePriceMultiplier))}</code>");
                }

                if (!string.IsNullOrWhiteSpace(service.SampleFormula) && service.SamplePriceToman.HasValue)
                {
                    builder.AppendLine("🧮 <b>یک نمونه محاسبه:</b>");
                    builder.AppendLine(
                        $"<code>{TelegramHtml.Encode(service.SampleFormula)} = {TelegramHtml.Encode(TelegramHtml.FormatTomanFa(service.SamplePriceToman.Value))}</code>");
                }
            }

            builder.AppendLine();
        }

        if (visibleServices == 0)
            builder.AppendLine("قیمت گزینه‌های این فروشگاه در حال تنظیم است.");

        builder.AppendLine("💡 برای شرایط قطعی یا اختلال شدید اینترنت، داشتن یک کانفیگ نت ملی با زمان انقضای نامحدود هم توصیه می‌شود.");
        return builder.ToString();
    }

    /// <summary>Builds the HTML delivery text for a newly provisioned XUI v3 account or its safe failure text.</summary>
    /// <param name="view">Provisioned account summary or safe failure descriptor.</param>
    /// <returns>HTML-formatted Telegram delivery message ready for <c>ParseMode.Html</c>.</returns>
    public static string BuildCreatedAccountHtml(CreatedAccountView view)
    {
        ArgumentNullException.ThrowIfNull(view);

        if (!view.Success)
            return $"ساخت اکانت ناموفق بود.\n{view.SafeFailureMessage}";

        var trafficLabel = view.IsUnlimited ? "حد مصرف منصفانه" : "حجم";
        var text = "✅ اکانت شما با موفقیت ساخته شد.\n\n";
        text += $"👤 نام اکانت: <code>{TelegramHtml.Encode(view.Email)}</code>\n";
        text += $"📦 {trafficLabel}: <b>{TelegramHtml.Encode(TelegramHtml.FormatTrafficSize(view.TrafficBytes, view.TrafficGb))}</b>\n";
        text += $"📅 تاریخ انقضا: <b>{TelegramHtml.Encode(view.FormattedExpiry)}</b>\n\n";

        if (!string.IsNullOrWhiteSpace(view.SubLink))
        {
            text += "🔗 سابلینک:\n";
            text += $"<code>{TelegramHtml.Encode(view.SubLink)}</code>\n\n";
            text += "📌 برای اتصال سریع، QR Code همین پیام را اسکن کنید.";
        }
        else
        {
            text += "⚠️ سابلینک ساخته نشد. مقدار xuiV3SubLinkBaseUrl یا مسیر subscription پنل را بررسی کنید.";
        }

        return text;
    }
}
