using System.Text.Json;
using Adminbot.Application.Pricing;
using Adminbot.Domain;
using Adminbot.Domain.Pricing;

namespace Adminbot.Services;

/// <summary>Identifies an unavailable storefront price without masking catalog, database, or provider failures.</summary>
public sealed class TenantPriceUnavailableException : InvalidOperationException
{
    /// <summary>Describes a missing, corrupt, or below-cost tenant price.</summary>
    /// <param name="message">Safe diagnostic for an owner; never includes credentials or customer identity.</param>
    public TenantPriceUnavailableException(string message) : base(message) { }
}

/// <summary>Validates tenant-owned whole-toman prices against the current colleague catalog before sale.</summary>
/// <remarks>Manual prices belong to one BotInstance; no method here writes a wallet, order, or catalog.</remarks>
public static class TenantStorefrontPricing
{
    /// <summary>Adapts one authorized catalog pair and the selected storefront to a pre-discount quote.</summary>
    /// <param name="tenant">Required live store, scoped by bot id rather than the owner's Telegram id.</param>
    /// <param name="customer">Public role resolved by the global tenant audience check.</param>
    /// <param name="cost">Colleague role from the same selection and catalog generation.</param>
    /// <param name="unlimitedPrices">Optional pre-parsed prices for this store only; metered sales ignore the map.</param>
    /// <returns>Immutable whole-toman sale, cost and profit. Do not expose cost or profit to customers.</returns>
    /// <remarks>Only new previews and admission use current settings. No database, wallet, provider or XUI effects.</remarks>
    /// <exception cref="TenantPriceUnavailableException">Unknown mode, corrupt, unavailable or overflowing manual rate.</exception>
    /// <exception cref="OverflowException">The percentage-based gross exceeds signed 64-bit toman.</exception>
    /// <example><code>var quote = TenantStorefrontPricing.Quote(store, customer, cost, prices);</code></example>
    internal static StorefrontQuote Quote(BotInstance tenant, XuiV3ResolvedPurchase customer,
        XuiV3ResolvedPurchase cost, IReadOnlyDictionary<string, Dictionary<string, long>> unlimitedPrices)
    {
        if (tenant?.TenantPricingMode == TenantPricingModes.Percent)
            return StorefrontQuote.Percentage(customer.PriceToman, cost.PriceToman, tenant.TenantPriceMarkupPercent,
                customer.UnlimitedPlan?.TenantUsesUserPrice == true);
        if (tenant?.TenantPricingMode != TenantPricingModes.Manual)
            throw new TenantPriceUnavailableException("حالت قیمت‌گذاری این فروشگاه معتبر نیست.");

        // A missing manual price must never activate the alternative percentage strategy.
        if (cost.IsUnlimited)
            unlimitedPrices ??= ParseUnlimitedPlanPrices(tenant.TenantUnlimitedPlanPricesJson);
        try { return ManualQuote(tenant, cost, unlimitedPrices); }
        catch (OverflowException) { throw new TenantPriceUnavailableException("مبلغ قیمت دستی از محدوده قابل پشتیبانی بیشتر است."); }
    }

    /// <summary>Reads the same eligible manual unit pair for catalog availability and checkout.</summary>
    /// <param name="tenant">Required storefront whose persisted or staged prices are being checked.</param>
    /// <param name="service">Enabled metered offering from the global catalog.</param>
    /// <param name="gb">Store sale per GB in whole toman; zero on failure.</param>
    /// <param name="day">Daily sale in whole toman; zero if free or unavailable.</param>
    /// <returns>True for complete, supported rates covering current colleague costs, without checking the active mode.</returns>
    /// <remarks>National has no manual daily setting. Its daily component always equals the current colleague rate.</remarks>
    /// <example><code>var priced = TryGetManualRates(store, service, out _, out _);</code></example>
    internal static bool TryGetManualRates(BotInstance tenant, XuiV3ServiceDefinition service, out long gb, out long day)
    {
        gb = day = 0;
        var normal = string.Equals(service.Key, "normal", StringComparison.OrdinalIgnoreCase);
        if (!normal && !string.Equals(service.Key, "national", StringComparison.OrdinalIgnoreCase)) return false;
        var volume = normal ? tenant.TenantNormalPricePerGbToman : tenant.TenantNationalPricePerGbToman;
        var daily = normal ? tenant.TenantNormalPricePerDayToman : service.GetPricePerDay(true);
        if (!PricePolicy.CoversCost(volume, service.GetPricePerGb(true)) ||
            !PricePolicy.CoversCost(daily, service.GetPricePerDay(true), allowZero: true)) return false;
        gb = volume.Value;
        day = daily.Value;
        return true;
    }

    /// <summary>Reads one unrounded customer rate for tariffs and previews, never a final payable total.</summary>
    /// <param name="tenant">Required active store, with manual or percentage pricing.</param>
    /// <param name="service">Authorized global metered service, including both role prices.</param>
    /// <param name="isDailyRate">True for one finite day; false for one GB.</param>
    /// <returns>Decimal toman per unit for customer display. Use Quote for whole-account pricing.</returns>
    /// <remarks>No JSON parsing, order, wallet, or panel operations. Reject unavailable manual rates.</remarks>
    /// <exception cref="ArgumentNullException">The catalog service is missing.</exception>
    /// <exception cref="TenantPriceUnavailableException">The store mode or manual rates are unavailable.</exception>
    /// <exception cref="InvalidOperationException">A selected percentage rate is negative.</exception>
    /// <example><code>var perGb = TenantStorefrontPricing.EffectiveRate(store, service, false);</code></example>
    internal static decimal EffectiveRate(BotInstance tenant, XuiV3ServiceDefinition service, bool isDailyRate)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (tenant?.TenantPricingMode == TenantPricingModes.Manual)
        {
            if (!TryGetManualRates(tenant, service, out var gb, out var day))
                throw new TenantPriceUnavailableException("قیمت این گزینه در حال تنظیم است.");
            return isDailyRate ? day : gb;
        }
        if (tenant?.TenantPricingMode != TenantPricingModes.Percent)
            throw new TenantPriceUnavailableException("حالت قیمت‌گذاری فروشگاه معتبر نیست.");
        var rates = isDailyRate
            ? new RoleRates(service.GetPricePerDay(false), service.GetPricePerDay(true))
            : new RoleRates(service.GetPricePerGb(false), service.GetPricePerGb(true));
        var rate = rates.WithMarkup(tenant.TenantPriceMarkupPercent);
        if (rate < 0M)
            throw new InvalidOperationException($"Service '{service.Key}' cannot have a negative effective metered rate.");
        return rate;
    }

    /// <summary>Decodes saved service-key/plan-key prices using case-insensitive catalog identities.</summary>
    /// <param name="json">Storefront-owned JSON; null or empty means no configured plans.</param>
    /// <returns>A mutable nested map of nonnegative whole-toman fixed prices; it may be empty.</returns>
    /// <exception cref="TenantPriceUnavailableException">Malformed JSON, case-colliding keys, or invalid amounts.</exception>
    /// <remarks>Keys are exact catalog identities, not customer-facing names. Never deserialize owner callback data as pricing JSON.</remarks>
    /// <example><code>var prices = TenantStorefrontPricing.ParseUnlimitedPlanPrices(tenant.TenantUnlimitedPlanPricesJson);</code></example>
    public static Dictionary<string, Dictionary<string, long>> ParseUnlimitedPlanPrices(string json)
    {
        var prices = new Dictionary<string, Dictionary<string, long>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json)) return prices;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new TenantPriceUnavailableException("قیمت پلن‌های نامحدود قالب معتبری ندارد.");
            foreach (var service in document.RootElement.EnumerateObject())
            {
                if (string.IsNullOrWhiteSpace(service.Name) || service.Value.ValueKind != JsonValueKind.Object ||
                    !prices.TryAdd(service.Name, new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)))
                    throw new TenantPriceUnavailableException("کلید سرویس نامحدود تکراری یا نامعتبر است.");
                var plans = prices[service.Name];
                foreach (var plan in service.Value.EnumerateObject())
                {
                    if (string.IsNullOrWhiteSpace(plan.Name) || plan.Value.ValueKind != JsonValueKind.Number ||
                        !plan.Value.TryGetInt64(out var amount) || amount < 0 || !plans.TryAdd(plan.Name, amount))
                        throw new TenantPriceUnavailableException("کلید یا مبلغ پلن نامحدود تکراری یا نامعتبر است.");
                }
            }
            return prices;
        }
        catch (JsonException exception)
        {
            throw new TenantPriceUnavailableException("قیمت پلن‌های نامحدود قالب معتبری ندارد: " + exception.Message);
        }
    }

    /// <summary>Checks whether the selected colleague offering has complete, at-least-cost manual rates.</summary>
    /// <param name="tenant">Storefront owner row containing nullable manual whole-toman rates.</param>
    /// <param name="colleague">Current tenant-authorized colleague selection and its current cost.</param>
    /// <param name="unlimitedPrices">Previously decoded service/plan map; unused for metered selections.</param>
    /// <param name="perGbToman">Manual per-GB rate, or zero on failure/unlimited plans.</param>
    /// <param name="perDayToman">Manual daily rate (national uses current colleague daily rate), or zero on failure.</param>
    /// <param name="fixedPriceToman">Stored fixed rate in toman, zero for metered plans. Ignore this output if the rate fails its floor.</param>
    /// <returns>True only when all applicable rates are configured and meet their current colleague floors.</returns>
    /// <remarks>A false result is a pricing-availability decision, not catalog authorization. No JSON parse or database read occurs.</remarks>
    /// <example><code>if (!TenantStorefrontPricing.TryResolveManualPrice(tenant, colleague, prices, out var gb, out var day, out var fixedPrice)) return;</code></example>
    public static bool TryResolveManualPrice(BotInstance tenant, XuiV3ResolvedPurchase colleague,
        IReadOnlyDictionary<string, Dictionary<string, long>> unlimitedPrices,
        out long perGbToman, out long perDayToman, out long fixedPriceToman)
    {
        perGbToman = perDayToman = fixedPriceToman = 0;
        if (tenant == null || colleague?.Service == null) return false;
        var service = colleague.Service;
        if (colleague.IsUnlimited)
        {
            return unlimitedPrices != null && colleague.UnlimitedPlan != null &&
                unlimitedPrices.TryGetValue(service.Key, out var plans) &&
                plans.TryGetValue(colleague.UnlimitedPlan.Key, out fixedPriceToman) &&
                PricePolicy.CoversCost(fixedPriceToman, colleague.PriceToman);
        }
        return TryGetManualRates(tenant, service, out perGbToman, out perDayToman);
    }

    /// <summary>Lists enabled tenant offerings whose manual prices are missing, invalid, or below current cost.</summary>
    /// <param name="tenant">Exact storefront whose saved or staged prices are checked.</param>
    /// <param name="catalog">Current validated global catalog; disabled services and hidden plans are retained but not mandatory.</param>
    /// <param name="unlimitedPrices">Decoded prices keyed by service and plan, including any inactive saved keys.</param>
    /// <returns>Owner-readable diagnostics, empty only when manual mode can be activated now.</returns>
    /// <remarks>Uses checkout's unit floors before whole-order calculations; an unknown metered service fails closed.</remarks>
    /// <example><code>var errors = TenantStorefrontPricing.ValidateManualCompleteness(tenant, purchaseService.LoadCatalog(), prices);</code></example>
    public static IReadOnlyList<string> ValidateManualCompleteness(BotInstance tenant, XuiV3ServicePlanCatalog catalog,
        IReadOnlyDictionary<string, Dictionary<string, long>> unlimitedPrices)
    {
        var errors = new List<string>();
        foreach (var service in catalog.Services.Where(x => x.IsEnabled))
        {
            if (service.IsUnlimited)
            {
                foreach (var plan in XuiV3PurchaseService.GetUnlimitedPlansForTenant(service))
                {
                    var rate = unlimitedPrices != null && unlimitedPrices.TryGetValue(service.Key, out var plans) &&
                        plans.TryGetValue(plan.Key, out var saved) ? saved : 0;
                    if (!PricePolicy.CoversCost(rate, plan.Price.Colleague))
                        errors.Add($"{service.DisplayName} / {plan.DisplayName}: قیمت مشتری برای پلن ثبت نشده یا از قیمت همکار {plan.Price.Colleague} تومان کمتر است.");
                }
                continue;
            }
            if (string.Equals(service.Key, "normal", StringComparison.OrdinalIgnoreCase))
            {
                CheckRate(errors, service.DisplayName, "هر GB", tenant.TenantNormalPricePerGbToman, service.GetPricePerGb(true), true);
                CheckRate(errors, service.DisplayName, "هر روز", tenant.TenantNormalPricePerDayToman, service.GetPricePerDay(true), false);
            }
            else if (string.Equals(service.Key, "national", StringComparison.OrdinalIgnoreCase))
                CheckRate(errors, service.DisplayName, "هر GB", tenant.TenantNationalPricePerGbToman, service.GetPricePerGb(true), true);
            else errors.Add($"سرویس {service.DisplayName}: قیمت‌گذاری دستی برای این نوع سرویس پشتیبانی نمی‌شود.");
        }
        return errors;
    }

    /// <summary>Calculates the final manual sale once, preserving whole-order ceiling and the colleague floor.</summary>
    /// <param name="tenant">Storefront with active manual prices, scoped to this tenant only.</param>
    /// <param name="colleague">Current authorized offering with original colleague whole-order cost.</param>
    /// <param name="unlimitedPrices">Decoded map for unlimited plans; may be null for a metered selection.</param>
    /// <returns>Positive whole-toman sale price; never a fallback to public or percentage pricing.</returns>
    /// <exception cref="TenantPriceUnavailableException">Missing or under-cost rate/plan, or sale below current colleague total.</exception>
    /// <exception cref="OverflowException">A component or final total exceeds the whole-toman long range.</exception>
    /// <exception cref="InvalidOperationException">The metered term or applicable multiplier is invalid.</exception>
    /// <remarks>Returns only the gross from the shared manual quote. Lifetime multiplies only traffic. No financial effects.</remarks>
    /// <example><code>var sale = TenantStorefrontPricing.CalculateManualSale(tenant, colleague, prices);</code></example>
    public static long CalculateManualSale(BotInstance tenant, XuiV3ResolvedPurchase colleague,
        IReadOnlyDictionary<string, Dictionary<string, long>> unlimitedPrices)
        => ManualQuote(tenant, colleague, unlimitedPrices).SalePriceToman;

    /// <summary>Maps exact store rates to a manual quote; never substitutes percentage or public pricing.</summary>
    /// <param name="tenant">Required current store, not a different bot belonging to the same owner.</param>
    /// <param name="colleague">Authorized account with the current whole-toman wholesale cost.</param>
    /// <param name="unlimitedPrices">This store's validated fixed prices, optional for metered accounts.</param>
    /// <returns>A detached gross price and cost; no persistence or debit.</returns>
    /// <exception cref="TenantPriceUnavailableException">A required rate or total is absent or below cost.</exception>
    /// <exception cref="OverflowException">The charge exceeds the supported toman range.</exception>
    /// <example><code>var quote = ManualQuote(store, cost, prices);</code></example>
    private static StorefrontQuote ManualQuote(BotInstance tenant, XuiV3ResolvedPurchase colleague,
        IReadOnlyDictionary<string, Dictionary<string, long>> unlimitedPrices)
    {
        if (!TryResolveManualPrice(tenant, colleague, unlimitedPrices, out var gb, out var day, out var fixedPrice))
            throw new TenantPriceUnavailableException($"قیمت {colleague?.Service?.DisplayName ?? "سرویس"} / {colleague?.UnlimitedPlan?.DisplayName ?? "نرخ"} ثبت نشده یا از قیمت همکار کمتر است.");
        var quote = colleague.IsUnlimited
            ? StorefrontQuote.Manual(fixedPrice, colleague.PriceToman)
            : StorefrontQuote.ManualMetered(colleague.PriceToman, colleague.TrafficGb, colleague.DurationDays,
                gb, day, colleague.Service.LifetimePriceMultiplier);
        return quote ?? throw new TenantPriceUnavailableException("قیمت کل مشتری از قیمت همکار کمتر است.");
    }

    /// <summary>Appends a precise active unit-rate violation for owner review.</summary>
    /// <param name="errors">Current mutable owner diagnostics.</param>
    /// <param name="service">Catalog service display label.</param>
    /// <param name="unit">GB or day, in whole units.</param>
    /// <param name="sale">Nullable tenant-owned whole-toman rate.</param>
    /// <param name="cost">Current colleague whole-toman rate.</param>
    /// <param name="positive">Whether zero is prohibited even when the colleague rate is zero.</param>
    /// <remarks>Used only in completeness validation; does not modify the storefront.</remarks>
    /// <example><code>CheckRate(errors, service.DisplayName, "GB", proposed, cost, positive: true);</code></example>
    private static void CheckRate(List<string> errors, string service, string unit, long? sale, long cost, bool positive)
    {
        if (!PricePolicy.CoversCost(sale, cost, allowZero: !positive))
            errors.Add($"{service} / {unit}: قیمت مشتری ثبت نشده یا از قیمت همکار {cost} تومان کمتر است.");
    }
}
