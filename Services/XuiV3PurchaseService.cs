using Adminbot.Domain.Orders;
using Microsoft.EntityFrameworkCore;
using Adminbot.Domain;
using Adminbot.Domain.Logging;
using Adminbot.Domain.Pricing;
using Adminbot.Telegram.Formatting;
using Adminbot.Telegram.Tariffs;
using Adminbot.Utils;
using Newtonsoft.Json;
using Microsoft.Extensions.Configuration;
using Telegram.Bot.Types.ReplyMarkups;

/// <summary>Resolves authoritative XUI plans and reserves durable creation identities for owned and tenant flows.</summary>
public class XuiV3PurchaseService
{
    /// <summary>Maximum custom duration that configuration and customer input may request, in whole days.</summary>
    public const int MaxCustomDurationDays = 365;

    /// <summary>Maximum accepted accounts per order, including manually issued batches.</summary>
    public const int MaxBulkAccountCount = PurchaseBatch.MaximumQuantity;

    /// <summary>
    /// Normalizes an optional account comment before it is persisted in XUI metadata.
    /// </summary>
    /// <param name="text">Raw comment text or one of the supported no-comment labels.</param>
    /// <param name="maxLength">Maximum persisted length for this flow.</param>
    /// <returns>A trimmed comment, or <c>null</c> when the input means no comment.</returns>
    /// <remarks>
    /// Empty comments are omitted from the metadata JSON so the 3x-ui user-comment field stays empty. This method is
    /// intentionally independent from presentation text such as «ندارد»; that label must never be persisted.
    /// </remarks>
    public static string NormalizeOptionalUserComment(string text, int maxLength = 300)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var normalized = text.Replace("\r", " ").Replace("\n", " ").Trim();
        if (normalized.Length == 0 ||
            normalized.Equals("ادامه بدون کامنت", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("رد کردن", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("بدون کامنت", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var boundedLength = maxLength <= 0 ? 300 : maxLength;
        return normalized.Length <= boundedLength ? normalized : normalized[..boundedLength];
    }

    /// <summary>Stable catalog key of the only metered service that may accept typed custom durations.</summary>
    private const string NormalServiceKey = "normal";

    /// <summary>Reserved prefix used by canonical custom-duration callback and persisted-state keys.</summary>
    private const string CustomDurationKeyPrefix = "days-";

    private readonly IConfiguration _configuration;
    private readonly AppConfig _appConfig;
    /// <summary>Production's validated catalog owner; isolated tools with plain configuration retain their file reader.</summary>
    private readonly RuntimeConfigurationProvider _runtime;
    private readonly XuiV3CreationOperationStore _creationOperations;

    /// <summary>Shared live global sale/renewal permission, checked explicitly at unpaid admission rather than inside pricing or paid settlement.</summary>
    public IServiceSalesAvailability SalesAvailability { get; }

    /// <summary>Creates the shared catalog and durable provisioning service.</summary>
    /// <param name="configuration">Required private host root with validated settings and catalog, or a standalone tool's configuration.</param>
    /// <param name="contextFactory">Optional factory override for isolated tooling; production injects its configured users.db factory.</param>
    /// <param name="salesAvailability">Optional explicit global policy. Production DI supplies the shared singleton; isolated callers without one receive a real policy initialized from their own configuration flags.</param>
    /// <remarks>Retains catalog configuration and a context factory; no live database context is shared across customer provisioning calls. Pricing/audience resolvers remain independent of sale versus renewal permission so accepted payments can settle.</remarks>
    /// <exception cref="ArgumentNullException">Runtime configuration is missing.</exception>
    /// <example><code>var service = new XuiV3PurchaseService(configuration, factory, availability);</code></example>
    public XuiV3PurchaseService(IConfiguration configuration, UserDbContextFactory contextFactory = null,
        IServiceSalesAvailability salesAvailability = null)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _runtime = (configuration as IConfigurationRoot)?.Providers.OfType<RuntimeConfigurationProvider>().SingleOrDefault();
        _appConfig = configuration.Get<AppConfig>() ?? new AppConfig();
        SalesAvailability = salesAvailability ?? new ServiceSalesAvailabilityService(_appConfig,
            _runtime?.Source.EditorPath(nameof(AppConfig.NormalSaleEnabled)) ?? Path.GetFullPath("./Data/configuration.json"),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ServiceSalesAvailabilityService>.Instance);
        _creationOperations = new(contextFactory ?? new UserDbContextFactory(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<UserDbContext>()
                .UseSqlite(SqliteOperation.ConnectionString(UserDbContext.DatabasePath)).Options));
    }

    /// <summary>
    /// Loads and validates the global XUI v3 service-plan catalog used by owned and tenant bots.
    /// </summary>
    /// <returns>
    /// A detached in-memory catalog loaded from the configured JSON path. The returned catalog is safe for pricing
    /// only after metered rules and opt-in unlimited fixed-tenant-price rules validate successfully.
    /// </returns>
    /// <remarks>
    /// The host detaches one complete validated generation. A rejected reload retains the last good generation.
    /// Isolated callers without a host provider still read and validate their own file on demand.
    /// </remarks>
    /// <exception cref="FileNotFoundException">Thrown when the configured catalog file does not exist.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a metered price/duration policy is invalid or an enabled fixed-user-price unlimited plan lacks the
    /// positive public and colleague rates required for tenant sale and base-cost calculation.
    /// </exception>
    /// <example>
    /// <code>
    /// var catalog = purchaseService.LoadCatalog();
    /// var normalService = catalog.Services.First(service => service.Key == "normal");
    /// </code>
    /// </example>
    public XuiV3ServicePlanCatalog LoadCatalog()
    {
        if (_runtime?.Capture() is { } snapshot) return snapshot.Detached();
        var catalog = XuiV3ServicePlanCatalog.Load(_appConfig.XuiV3ServicePlansPath);
        ValidateCatalogPricingConfiguration(catalog);
        return catalog;
    }

    /// <summary>
    /// Gets services that are globally enabled in the current XUI v3 catalog.
    /// </summary>
    /// <returns>
    /// A detached list of enabled service definitions. The list can be empty and must not be persisted directly.
    /// </returns>
    /// <remarks>
    /// Duration-level availability is handled separately because a metered service can expose some durations while
    /// hiding others. The catalog is reloaded and validated before this list is built.
    /// </remarks>
    /// <example>
    /// <code>
    /// var services = purchaseService.GetEnabledServices();
    /// </code>
    /// </example>
    public IReadOnlyList<XuiV3ServiceDefinition> GetEnabledServices()
    {
        return LoadCatalog().Services
            .Where(s => s.IsEnabled)
            .ToList();
    }

    /// <summary>
    /// Determines whether an unlimited plan may be selected by a customer in an owned-bot storefront.
    /// </summary>
    /// <param name="plan">
    /// Unlimited plan loaded from the global service-plan catalog. A null value is treated as unavailable.
    /// </param>
    /// <param name="isColleague">
    /// Current owned-bot buyer role from <see cref="CredUser.IsColleague" />. Pass <c>true</c> only after the live
    /// credentials profile and any configured colleague-role refresh have been applied.
    /// </param>
    /// <returns>
    /// <c>true</c> when the plan is enabled and either unrestricted or the buyer is a colleague; otherwise <c>false</c>.
    /// </returns>
    /// <remarks>
    /// This is an audience check, not a price selector. Callers must still use the central resolver with the desired
    /// role price. The method has no catalog, database, Telegram, wallet, payment, or XUI side effects.
    /// </remarks>
    /// <example>
    /// <code>
    /// if (XuiV3PurchaseService.IsUnlimitedPlanAvailableForOwnedBot(plan, credUser.IsColleague))
    /// {
    ///     // The owned customer may continue to pricing.
    /// }
    /// </code>
    /// </example>
    public static bool IsUnlimitedPlanAvailableForOwnedBot(XuiV3UnlimitedPlan plan, bool isColleague)
    {
        return plan != null &&
               plan.IsEnabled &&
               (!plan.OwnedColleagueOnly || isColleague);
    }

    /// <summary>
    /// Determines whether an unlimited plan may be selected by a tenant-storefront customer.
    /// </summary>
    /// <param name="plan">
    /// Unlimited plan loaded from the global service-plan catalog. A null value is treated as unavailable.
    /// </param>
    /// <returns><c>true</c> when the plan is enabled and tenant-visible; otherwise <c>false</c>.</returns>
    /// <remarks>
    /// Owned colleague restrictions are intentionally ignored because tenant audience and owned audience are
    /// independent catalog policies. This method performs no I/O and does not calculate or mutate a price.
    /// </remarks>
    /// <example>
    /// <code>
    /// var visible = XuiV3PurchaseService.IsUnlimitedPlanAvailableForTenant(plan);
    /// </code>
    /// </example>
    public static bool IsUnlimitedPlanAvailableForTenant(XuiV3UnlimitedPlan plan)
    {
        return plan != null && plan.IsEnabled && plan.TenantVisible;
    }

    /// <summary>
    /// Gets the enabled unlimited plans available to one owned-bot buyer role.
    /// </summary>
    /// <param name="service">
    /// Unlimited service definition from the global catalog. Null services or null plan collections produce an empty
    /// result and must not be interpreted as authorization.
    /// </param>
    /// <param name="isColleague">Current owned-bot buyer role used only for audience filtering.</param>
    /// <returns>
    /// A detached list in catalog order. The list can be empty and contains no plans forbidden to the supplied role.
    /// </returns>
    /// <remarks>The method is side-effect-free and does not filter by price amount.</remarks>
    /// <example>
    /// <code>
    /// var plans = XuiV3PurchaseService.GetUnlimitedPlansForOwnedBot(service, isColleague: false);
    /// </code>
    /// </example>
    public static IReadOnlyList<XuiV3UnlimitedPlan> GetUnlimitedPlansForOwnedBot(
        XuiV3ServiceDefinition service,
        bool isColleague)
    {
        return service?.UnlimitedPlans?
            .Where(plan => IsUnlimitedPlanAvailableForOwnedBot(plan, isColleague))
            .ToList() ?? new List<XuiV3UnlimitedPlan>();
    }

    /// <summary>
    /// Gets the enabled unlimited plans exposed by one service to tenant storefronts.
    /// </summary>
    /// <param name="service">
    /// Unlimited service definition from the global catalog. Null services or plan collections produce an empty list.
    /// </param>
    /// <returns>A detached tenant-visible list in catalog order; the result can be empty.</returns>
    /// <remarks>The method applies no tenant markup and has no persistence, wallet, Telegram, or XUI side effects.</remarks>
    /// <example>
    /// <code>
    /// var plans = XuiV3PurchaseService.GetUnlimitedPlansForTenant(service);
    /// </code>
    /// </example>
    public static IReadOnlyList<XuiV3UnlimitedPlan> GetUnlimitedPlansForTenant(XuiV3ServiceDefinition service)
    {
        return service?.UnlimitedPlans?
            .Where(IsUnlimitedPlanAvailableForTenant)
            .ToList() ?? new List<XuiV3UnlimitedPlan>();
    }

    /// <summary>
    /// Resolves a raw Telegram purchase or renewal selection into the concrete XUI v3 plan, price, traffic, and duration.
    /// </summary>
    /// <param name="selection">
    /// The selected service and either a metered traffic/duration pair or an unlimited plan key.
    /// Metered traffic is expressed in GB and is validated against the service's configured minimum. Duration keys may
    /// reference an enabled preset or a canonical custom-day value such as <c>days-3</c>.
    /// </param>
    /// <param name="isColleague">
    /// Whether colleague base pricing should be used. Tenant storefronts pass <c>false</c> for public sale
    /// pricing and call the same method again with <c>true</c> when calculating owner base cost.
    /// </param>
    /// <param name="adminActorTelegramUserId">
    /// Optional authenticated Telegram sender id for admin issuance, never the recipient id or callback data.
    /// Must be a positive global configured super-admin id. Null retains customer minimums, including for colleagues.
    /// </param>
    /// <returns>
    /// A normalized purchase result containing the enabled service and plan, traffic bytes, duration days, limit IP,
    /// and whole-toman unit price. Metered results also contain the authoritative component breakdown used to explain
    /// that same unit price. Storefront callers must apply the appropriate owned or tenant audience wrapper before
    /// using the result for account creation, renewal, or invoice totals.
    /// </returns>
    /// <remarks>
    /// This method is the shared role-price resolver for owned bots and tenant bots. Metered finite durations add
    /// role-specific daily cost to traffic cost; zero-day durations multiply only the traffic cost. Custom-day keys are
    /// revalidated against the current normal-service policy. Unlimited storefront audience is deliberately not
    /// inferred from <paramref name="isColleague" />: owned callers use <see cref="ResolveOwnedPurchase" /> and tenant
    /// callers use <see cref="ResolveTenantPurchase" /> before wallet, order, ledger, or XUI side effects.
    /// Admin issuance bypasses only the metered service minimum; positive traffic, duration, service and pricing
    /// validation remain mandatory. Authorization is checked against all configured super-admin ids.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="selection"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the service, unlimited plan, duration, traffic, configured minimum, or financial setting is invalid.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">The supplied admin actor is not a configured super-admin.</exception>
    /// <exception cref="OverflowException">
    /// Thrown when a valid metered formula produces an amount outside the supported signed 64-bit toman range.
    /// </exception>
    /// <example>
    /// <code>
    /// var resolved = purchaseService.ResolvePurchase(
    ///     new XuiV3PurchaseSelection
    ///     {
    ///         ServiceKey = "normal",
    ///         TrafficGb = 10,
    ///         DurationKey = "m2"
    ///     },
    ///     isColleague: false);
    /// </code>
    /// </example>
    public XuiV3ResolvedPurchase ResolvePurchase(XuiV3PurchaseSelection selection, bool isColleague, long? adminActorTelegramUserId = null)
    {
        if (selection == null)
            throw new ArgumentNullException(nameof(selection));

        // Only an explicitly authenticated admin-issuance actor can bypass customer traffic policy.
        // Recipient ownership, colleague pricing and audit metadata never confer this privilege.
        if (adminActorTelegramUserId.HasValue &&
            (adminActorTelegramUserId.Value <= 0 || _appConfig.AdminsUserIds?.Contains(adminActorTelegramUserId.Value) != true))
            throw new UnauthorizedAccessException("Admin issuance requires a configured super-admin.");

        // One authoritative enabled-service lookup for the whole class, so the commercial path and the placement-only
        // path can never disagree about which catalog entries exist or are switched on.
        return ResolveOnService(FindService(selection.ServiceKey), selection, isColleague, adminActorTelegramUserId.HasValue);
    }

    /// <summary>Resolves a single role against a service already selected from a validated generation.</summary>
    /// <param name="service">Detached, enabled global service matched by the caller to the selection.</param>
    /// <param name="selection">Required metered GB and duration or unlimited key, not proof of audience eligibility.</param>
    /// <param name="isColleague">True for the colleague cost in toman; false for the public price.</param>
    /// <param name="adminIssuance">True only after the caller has authenticated a configured administrator; never true during checkout.</param>
    /// <returns>One unit in whole toman with placement and quota, not a settlement or authorization receipt.</returns>
    /// <remarks>No catalog reads or wallet effects. Both tenant roles can reuse the same detached definition.</remarks>
    /// <exception cref="InvalidOperationException">The requested volume, duration or plan is unavailable.</exception>
    private static XuiV3ResolvedPurchase ResolveOnService(XuiV3ServiceDefinition service, XuiV3PurchaseSelection selection,
        bool isColleague, bool adminIssuance)
    {

        if (service.IsUnlimited)
        {
            var unlimitedPlan = service.UnlimitedPlans.FirstOrDefault(p =>
                p.IsEnabled &&
                string.Equals(p.Key, selection.UnlimitedPlanKey, StringComparison.OrdinalIgnoreCase));

            if (unlimitedPlan == null)
                throw new InvalidOperationException($"Unlimited plan '{selection.UnlimitedPlanKey}' was not found or is disabled.");

            return new XuiV3ResolvedPurchase
            {
                Service = service,
                UnlimitedPlan = unlimitedPlan,
                TrafficGb = unlimitedPlan.FairUsageGb,
                TrafficBytes = ApiService.ConvertGBToBytes(unlimitedPlan.FairUsageGb),
                DurationDays = unlimitedPlan.Days,
                LimitIp = unlimitedPlan.MaxUsers,
                PriceToman = unlimitedPlan.Price.GetForRole(isColleague),
                IsUnlimited = true
            };
        }

        if (selection.TrafficGb == null || selection.TrafficGb <= 0)
            throw new InvalidOperationException("TrafficGb is required for metered plans.");

        var minimumTrafficGb = GetMinimumTrafficGb(service);
        if (!adminIssuance && selection.TrafficGb.Value < minimumTrafficGb)
            throw new InvalidOperationException($"Minimum traffic for service '{service.Key}' is {minimumTrafficGb} GB.");

        if (!TryResolveDurationKey(service, selection.DurationKey, out var duration))
            throw new InvalidOperationException($"Duration '{selection.DurationKey}' is not configured or is disabled for service '{service.Key}'.");

        var priceBreakdown = CalculateMeteredPriceBreakdown(
            service,
            duration,
            selection.TrafficGb.Value,
            isColleague);

        return new XuiV3ResolvedPurchase
        {
            Service = service,
            Duration = duration,
            TrafficGb = selection.TrafficGb.Value,
            TrafficBytes = ApiService.ConvertGBToBytes(selection.TrafficGb.Value),
            DurationDays = duration.Days,
            LimitIp = 0,
            PriceToman = priceBreakdown.TotalPriceToman,
            MeteredPriceBreakdown = priceBreakdown,
            IsUnlimited = false
        };
    }

    public InlineKeyboardMarkup BuildServiceKeyboard()
    {
        var rows = GetEnabledServices()
            .Select(service => new[]
            {
                InlineKeyboardButton.WithCallbackData(
                    service.DisplayName,
                    XuiV3PurchaseCallbacks.Service(service.Key))
            })
            .ToArray();

        return new InlineKeyboardMarkup(rows);
    }

    /// <summary>
    /// Builds the metered traffic selection keyboard for an enabled XUI v3 service.
    /// </summary>
    /// <param name="serviceKey">Configured service key from <c>xui-v3-service-plans.json</c>.</param>
    /// <returns>
    /// An inline keyboard containing only configured traffic options that satisfy the service minimum, plus a back button.
    /// </returns>
    /// <remarks>
    /// The minimum filter keeps owned-bot callback options consistent with typed traffic validation and tenant
    /// storefront pricing. Custom typed traffic may still exceed the shown options.
    /// </remarks>
    public InlineKeyboardMarkup BuildTrafficKeyboard(string serviceKey)
    {
        var service = FindService(serviceKey);
        var rows = GetVisibleTrafficOptions(service)
            .Chunk(2)
            .Select(chunk => chunk
                .Select(gb => InlineKeyboardButton.WithCallbackData(
                    $"{gb} GB",
                    XuiV3PurchaseCallbacks.Traffic(service.Key, gb)))
                .ToArray())
            .Append(new[] { InlineKeyboardButton.WithCallbackData("بازگشت", XuiV3PurchaseCallbacks.BackToServices()) })
            .ToArray();

        return new InlineKeyboardMarkup(rows);
    }

    /// <summary>
    /// Gets the effective minimum metered traffic for a service.
    /// </summary>
    /// <param name="service">
    /// Service definition loaded from the plan file. Unlimited services may be passed, but the result is used
    /// only for metered services.
    /// </param>
    /// <returns>
    /// Minimum traffic in GB. Missing, zero, or negative configuration values fall back to <c>1</c> GB.
    /// </returns>
    /// <remarks>
    /// This helper is static so owned-bot and tenant-bot state machines can use the same policy before calling
    /// <see cref="ResolvePurchase"/> and can show a friendly Persian error instead of surfacing an exception.
    /// </remarks>
    public static int GetMinimumTrafficGb(XuiV3ServiceDefinition service)
    {
        return Math.Max(1, service?.MinimumTrafficGb ?? 1);
    }

    /// <summary>
    /// Returns traffic options that should be shown to customers for a metered service.
    /// </summary>
    /// <param name="service">Metered service definition loaded from the plan file.</param>
    /// <returns>
    /// Configured traffic options in ascending order after removing values below the service minimum. The
    /// collection can be empty when the plan file has no visible preset values.
    /// </returns>
    /// <remarks>
    /// The method does not limit custom typed traffic; it only controls preset keyboard buttons.
    /// </remarks>
    public static IReadOnlyList<int> GetVisibleTrafficOptions(XuiV3ServiceDefinition service)
    {
        var minimumTrafficGb = GetMinimumTrafficGb(service);
        return service?.TrafficOptionsGb?
            .Where(gb => gb >= minimumTrafficGb)
            .Distinct()
            .OrderBy(gb => gb)
            .ToList() ?? new List<int>();
    }

    /// <summary>
    /// Returns the metered duration options that can currently be displayed and selected.
    /// </summary>
    /// <param name="service">
    /// Metered service definition loaded from the global XUI v3 catalog. A null service is allowed and produces an
    /// empty collection.
    /// </param>
    /// <returns>
    /// Enabled, non-null duration definitions in their configured order. The collection can be empty and is detached
    /// configuration data that callers must not persist.
    /// </returns>
    /// <remarks>
    /// Owned purchase, owned renewal, super-admin creation, and tenant purchase/renewal flows must use this helper so
    /// a disabled option cannot remain visible in one Telegram surface. <see cref="ResolvePurchase" /> repeats the
    /// check as the final financial policy gate for stale callbacks.
    /// </remarks>
    /// <example>
    /// <code>
    /// foreach (var duration in XuiV3PurchaseService.GetEnabledDurationOptions(service))
    /// {
    ///     // Build one Telegram button for the enabled duration.
    /// }
    /// </code>
    /// </example>
    public static IReadOnlyList<XuiV3DurationOption> GetEnabledDurationOptions(XuiV3ServiceDefinition service)
    {
        return service?.DurationOptions?
            .Where(duration => duration?.IsEnabled == true)
            .ToList() ?? new List<XuiV3DurationOption>();
    }

    /// <summary>
    /// Determines whether the current service policy allows customers to type a custom finite duration.
    /// </summary>
    /// <param name="service">
    /// Service definition loaded from the validated global catalog. Null, national, unlimited, and disabled policies
    /// return <c>false</c>.
    /// </param>
    /// <returns>
    /// <c>true</c> only for the metered <c>normal</c> service when <c>customDurationDays.isEnabled</c> is enabled.
    /// </returns>
    /// <remarks>
    /// Catalog loading validates the configured range separately. This helper only answers whether customer-facing
    /// prompts and parsers should expose the capability; it has no financial or persistence side effects.
    /// </remarks>
    /// <example>
    /// <code>
    /// if (XuiV3PurchaseService.SupportsCustomDurationDays(service))
    ///     prompt = XuiV3PurchaseService.BuildDurationSelectionText(service, prompt);
    /// </code>
    /// </example>
    public static bool SupportsCustomDurationDays(XuiV3ServiceDefinition service)
    {
        return service != null &&
               string.Equals(service.Kind, XuiV3ServiceKinds.Metered, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(service.Key, NormalServiceKey, StringComparison.OrdinalIgnoreCase) &&
               service.CustomDurationDays?.IsEnabled == true;
    }

    /// <summary>
    /// Resolves a configured duration key or canonical <c>days-N</c> key against the current service policy.
    /// </summary>
    /// <param name="service">Enabled metered service loaded from the current global catalog.</param>
    /// <param name="durationKey">
    /// Configured duration key such as <c>m1</c>, or canonical custom key such as <c>days-3</c>. Null and empty values
    /// are invalid.
    /// </param>
    /// <param name="duration">
    /// The enabled configured duration or a detached custom duration when resolution succeeds; otherwise <c>null</c>.
    /// </param>
    /// <returns>
    /// <c>true</c> when the key is currently allowed for the service; otherwise <c>false</c>.
    /// </returns>
    /// <remarks>
    /// Configured keys honor their own <c>isEnabled</c> value. Custom keys are independent of preset availability and
    /// are accepted only when their day count remains inside the current custom-duration range. This method has no
    /// wallet, database, Telegram, tenant-order, ledger, or XUI side effects.
    /// </remarks>
    /// <example>
    /// <code>
    /// var valid = XuiV3PurchaseService.TryResolveDurationKey(service, "days-3", out var duration);
    /// </code>
    /// </example>
    public static bool TryResolveDurationKey(
        XuiV3ServiceDefinition service,
        string durationKey,
        out XuiV3DurationOption duration)
    {
        duration = null;
        if (service == null || string.IsNullOrWhiteSpace(durationKey))
            return false;

        var normalizedKey = durationKey.Trim();
        duration = GetEnabledDurationOptions(service).FirstOrDefault(option =>
            string.Equals(option.Key, normalizedKey, StringComparison.OrdinalIgnoreCase));
        if (duration != null)
            return true;

        if (!TryParseCanonicalCustomDurationKey(normalizedKey, out var customDays) ||
            !SupportsCustomDurationDays(service))
        {
            return false;
        }

        var policy = service.CustomDurationDays;
        if (customDays < policy.MinimumDays || customDays > policy.MaximumDays)
            return false;

        duration = new XuiV3DurationOption
        {
            Key = BuildCustomDurationKey(customDays),
            DisplayName = $"{customDays} روز (دلخواه)",
            Days = customDays,
            IsEnabled = true
        };
        return true;
    }

    /// <summary>
    /// Resolves a Telegram duration reply as either an enabled preset or a custom whole-day number.
    /// </summary>
    /// <param name="service">Enabled metered service that owns the duration selection step.</param>
    /// <param name="text">
    /// Raw Telegram text. Preset keys, labels, bracketed keys, and digit-only Latin, Persian, or Arabic-Indic custom
    /// day values are accepted. Negative, decimal, unit-suffixed, and free-form values are rejected.
    /// </param>
    /// <param name="duration">
    /// The resolved configured or detached custom duration when valid; otherwise <c>null</c>.
    /// </param>
    /// <returns><c>true</c> when the input represents a currently allowed duration; otherwise <c>false</c>.</returns>
    /// <remarks>
    /// A digit-only reply is always interpreted as an independent custom selection, even when the same day count has
    /// a disabled preset. Final purchase resolution repeats the policy check before any financial side effect.
    /// </remarks>
    /// <example>
    /// <code>
    /// var valid = XuiV3PurchaseService.TryResolveDurationInput(service, "۳", out var duration);
    /// // duration.Key == "days-3" and duration.Days == 3
    /// </code>
    /// </example>
    public static bool TryResolveDurationInput(
        XuiV3ServiceDefinition service,
        string text,
        out XuiV3DurationOption duration)
    {
        duration = null;
        var trimmed = text?.Trim();
        if (service == null || string.IsNullOrWhiteSpace(trimmed))
            return false;

        var normalizedDigits = NormalizeUnicodeDigits(trimmed);
        if (normalizedDigits.All(character => character is >= '0' and <= '9') &&
            int.TryParse(
                normalizedDigits,
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var customDays))
        {
            return TryResolveDurationKey(service, BuildCustomDurationKey(customDays), out duration);
        }

        var bracketStart = trimmed.LastIndexOf('[');
        var bracketEnd = trimmed.LastIndexOf(']');
        if (bracketStart >= 0 && bracketEnd > bracketStart + 1)
        {
            var bracketedKey = trimmed.Substring(bracketStart + 1, bracketEnd - bracketStart - 1).Trim();
            if (TryResolveDurationKey(service, bracketedKey, out duration))
                return true;
        }

        if (TryResolveDurationKey(service, trimmed, out duration))
            return true;

        duration = GetEnabledDurationOptions(service).FirstOrDefault(option =>
            string.Equals(option.DisplayName, trimmed, StringComparison.OrdinalIgnoreCase));
        return duration != null;
    }

    /// <summary>
    /// Appends custom-day instructions and the configured range to a duration-selection Telegram prompt.
    /// </summary>
    /// <param name="service">Current service whose validated custom-duration policy controls the guidance.</param>
    /// <param name="heading">Existing Persian prompt or validation message shown before the guidance.</param>
    /// <returns>
    /// The original heading when custom input is disabled; otherwise plain Persian text that explains digit-only input,
    /// includes the example “number 3 means 3 days,” and shows the current inclusive range.
    /// </returns>
    /// <remarks>The returned text contains no Telegram markup and is safe in plain-text or HTML messages.</remarks>
    /// <example>
    /// <code>
    /// var text = XuiV3PurchaseService.BuildDurationSelectionText(service, "مدت را انتخاب کنید:");
    /// </code>
    /// </example>
    public static string BuildDurationSelectionText(XuiV3ServiceDefinition service, string heading)
    {
        var supportsCustom = SupportsCustomDurationDays(service);
        return TariffPresenter.BuildDurationSelectionText(
            heading,
            supportsCustom,
            supportsCustom ? service.CustomDurationDays.MinimumDays : 0,
            supportsCustom ? service.CustomDurationDays.MaximumDays : 0);
    }

    /// <summary>
    /// Formats a persisted duration key for user-visible order details without exposing an internal custom key.
    /// </summary>
    /// <param name="durationKey">Configured duration key or canonical custom key stored in state or an order.</param>
    /// <returns>
    /// A Persian custom-day label such as <c>3 روز (دلخواه)</c> for <c>days-3</c>; otherwise the original key. Null and
    /// empty input returns an empty string.
    /// </returns>
    /// <remarks>This helper only formats persisted data and does not validate current purchase eligibility.</remarks>
    /// <example>
    /// <code>
    /// var label = XuiV3PurchaseService.FormatDurationSelectionKey("days-3");
    /// </code>
    /// </example>
    public static string FormatDurationSelectionKey(string durationKey) =>
        TariffPresenter.FormatDurationSelectionKey(
            durationKey,
            TryParseCanonicalCustomDurationKey(durationKey, out var days) ? days : null);

    /// <summary>
    /// Calculates every authoritative price component for one metered service account.
    /// </summary>
    /// <param name="service">
    /// Enabled metered service loaded from the global catalog. Its prices are Iranian toman major units and must be
    /// non-negative for the selected role.
    /// </param>
    /// <param name="duration">
    /// Enabled duration owned by <paramref name="service" />. Zero days means lifetime; positive values are charged
    /// per day; negative values are invalid.
    /// </param>
    /// <param name="trafficGb">Purchased traffic in whole GB. The value must be greater than zero.</param>
    /// <param name="isColleague">
    /// <c>true</c> to use colleague per-GB and per-day rates; <c>false</c> to use normal-customer rates.
    /// </param>
    /// <returns>
    /// A detached breakdown containing role rates, traffic and duration subtotals, the exact pre-rounding total, and
    /// the final whole-toman unit price. It is safe to expose in owned-bot confirmation messages but must not be
    /// independently persisted as a ledger movement.
    /// </returns>
    /// <remarks>
    /// Finite formula: <c>trafficGb * pricePerGb + durationDays * pricePerDay</c>.
    /// Lifetime formula: <c>trafficGb * pricePerGb * lifetimePriceMultiplier</c>; the shared metered policy
    /// ignores daily rates and rounds only the unit total upward, before account count or storefront markup.
    /// This method has no database, wallet, Telegram, or XUI side effects.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="service" /> or <paramref name="duration" /> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown for an unlimited service, non-positive traffic, negative price, negative duration, or invalid lifetime multiplier.
    /// </exception>
    /// <exception cref="OverflowException">Thrown when the calculated amount cannot fit in a signed 64-bit toman value.</exception>
    /// <example>
    /// <code>
    /// var breakdown = XuiV3PurchaseService.CalculateMeteredPriceBreakdown(
    ///     service,
    ///     duration,
    ///     trafficGb: 10,
    ///     isColleague: false);
    ///
    /// var payableUnitPrice = breakdown.TotalPriceToman;
    /// </code>
    /// </example>
    public static XuiV3MeteredPriceBreakdown CalculateMeteredPriceBreakdown(
        XuiV3ServiceDefinition service,
        XuiV3DurationOption duration,
        int trafficGb,
        bool isColleague)
    {
        if (service == null)
            throw new ArgumentNullException(nameof(service));
        if (duration == null)
            throw new ArgumentNullException(nameof(duration));
        if (service.IsUnlimited)
            throw new InvalidOperationException($"Service '{service.Key}' uses fixed unlimited-plan pricing.");
        if (trafficGb <= 0)
            throw new InvalidOperationException("Metered traffic must be greater than zero GB.");
        if (duration.Days < 0)
            throw new InvalidOperationException($"Duration '{duration.Key}' cannot have negative days.");

        var pricePerGb = service.GetPricePerGb(isColleague);
        if (pricePerGb < 0)
            throw new InvalidOperationException($"Service '{service.Key}' cannot have a negative per-GB price.");

        var isLifetime = duration.Days == 0;
        var pricePerDay = isLifetime ? 0L : service.GetPricePerDay(isColleague);
        var amount = MeteredPrice.Calculate(trafficGb, duration.Days, pricePerGb, pricePerDay, service.LifetimePriceMultiplier);

        return new XuiV3MeteredPriceBreakdown
        {
            TrafficGb = trafficGb,
            PricePerGbToman = pricePerGb,
            TrafficSubtotalToman = (long)amount.TrafficToman,
            DurationDays = duration.Days,
            PricePerDayToman = pricePerDay,
            DurationSubtotalToman = (long)amount.DurationToman,
            LifetimePriceMultiplier = isLifetime ? service.LifetimePriceMultiplier : 1D,
            IsLifetime = isLifetime,
            RawTotalToman = amount.RawToman,
            TotalPriceToman = amount.TotalToman
        };
    }

    /// <summary>
    /// Resolves an owned-bot selection and enforces the selected unlimited plan's owned audience policy.
    /// </summary>
    /// <param name="selection">
    /// Owned customer selection restored from the current callback, reply text, or bot-scoped durable state.
    /// </param>
    /// <param name="isColleague">
    /// Current owned-bot customer role. The same value selects the normal-user or colleague price after authorization.
    /// </param>
    /// <returns>
    /// The authoritative resolved purchase when its service and plan remain enabled and available to the owned buyer.
    /// </returns>
    /// <remarks>
    /// This wrapper keeps audience authorization separate from <see cref="ResolvePurchase" />, which tenant pricing
    /// must call for both public and colleague rates. It performs no financial or XUI mutation.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="selection" /> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when generic resolution fails or an unlimited plan is not available to the current owned buyer role.
    /// </exception>
    /// <example>
    /// <code>
    /// var resolved = purchaseService.ResolveOwnedPurchase(selection, credUser.IsColleague);
    /// </code>
    /// </example>
    public XuiV3ResolvedPurchase ResolveOwnedPurchase(XuiV3PurchaseSelection selection, bool isColleague)
    {
        var resolved = ResolvePurchase(selection, isColleague);
        if (resolved.IsUnlimited && !IsUnlimitedPlanAvailableForOwnedBot(resolved.UnlimitedPlan, isColleague))
            throw new InvalidOperationException($"Unlimited plan '{selection?.UnlimitedPlanKey}' is not available for this owned-bot customer.");

        return resolved;
    }

    /// <summary>
    /// Resolves a tenant-storefront selection and enforces the selected unlimited plan's tenant visibility policy.
    /// </summary>
    /// <param name="selection">
    /// Tenant purchase or renewal selection from live callback data, bot-scoped state, or a persisted tenant order.
    /// </param>
    /// <param name="isColleague">
    /// Price role only: pass <c>false</c> for customer/public price and <c>true</c> for tenant-owner base cost.
    /// </param>
    /// <returns>The authoritative resolved purchase when its unlimited plan remains tenant-visible.</returns>
    /// <remarks>
    /// Owned colleague restrictions are intentionally not evaluated. Calling this method for both role values yields
    /// the two inputs required by authoritative tenant pricing without coupling audience to price role.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="selection" /> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when generic resolution fails or the selected unlimited plan is hidden from tenant storefronts.
    /// </exception>
    /// <example>
    /// <code>
    /// var publicRate = purchaseService.ResolveTenantPurchase(selection, isColleague: false);
    /// </code>
    /// </example>
    public XuiV3ResolvedPurchase ResolveTenantPurchase(XuiV3PurchaseSelection selection, bool isColleague)
    {
        var resolved = ResolvePurchase(selection, isColleague);
        if (resolved.IsUnlimited && !IsUnlimitedPlanAvailableForTenant(resolved.UnlimitedPlan))
            throw new InvalidOperationException($"Unlimited plan '{selection?.UnlimitedPlanKey}' is not available for tenant storefronts.");

        return resolved;
    }

    /// <summary>Resolves both global tenant price inputs against exactly one eligible service generation.</summary>
    /// <param name="selection">Required tenant purchase or renewal selection; no administrative bypass is allowed.</param>
    /// <returns>Detached public and colleague unit prices in toman, sharing one selected service.</returns>
    /// <remarks>The store applies its own manual or percentage policy afterwards. Does not reprice paid orders or touch a wallet.</remarks>
    /// <exception cref="InvalidOperationException">The selection is unavailable or hidden from tenant customers.</exception>
    /// <example><code>var (customer, cost) = purchases.ResolveTenantQuote(selection);</code></example>
    internal (XuiV3ResolvedPurchase Public, XuiV3ResolvedPurchase Cost) ResolveTenantQuote(XuiV3PurchaseSelection selection)
    {
        var customer = ResolveTenantPurchase(selection, false);
        return (customer, ResolveOnService(customer.Service, selection, isColleague: true, adminIssuance: false));
    }

    /// <summary>
    /// Calculates the final whole-toman unit price for a metered service selection.
    /// </summary>
    /// <param name="service">Enabled global metered service containing role-specific rates.</param>
    /// <param name="duration">Enabled configured duration; zero days represents lifetime.</param>
    /// <param name="trafficGb">Purchased traffic in whole GB; must be greater than zero.</param>
    /// <param name="isColleague"><c>true</c> for colleague rates; <c>false</c> for normal-customer rates.</param>
    /// <returns>The final upward-rounded unit price in Iranian toman.</returns>
    /// <remarks>
    /// This compatibility helper delegates to <see cref="CalculateMeteredPriceBreakdown" /> so pricing and displayed
    /// breakdowns cannot diverge. It has no database, wallet, Telegram, ledger, or XUI side effects.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="service" /> or <paramref name="duration" /> is null.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the metered selection or configured rates are invalid.</exception>
    /// <exception cref="OverflowException">Thrown when the price exceeds the supported signed 64-bit toman range.</exception>
    /// <example>
    /// <code>
    /// var unitPrice = XuiV3PurchaseService.CalculateMeteredPriceToman(
    ///     service,
    ///     duration,
    ///     trafficGb: 10,
    ///     isColleague: false);
    /// </code>
    /// </example>
    public static long CalculateMeteredPriceToman(
        XuiV3ServiceDefinition service,
        XuiV3DurationOption duration,
        int trafficGb,
        bool isColleague)
    {
        return CalculateMeteredPriceBreakdown(service, duration, trafficGb, isColleague).TotalPriceToman;
    }

    /// <summary>
    /// Formats an authoritative metered unit-price breakdown for a Telegram confirmation message.
    /// </summary>
    /// <param name="resolved">
    /// Purchase result returned by <see cref="ResolvePurchase" />. Unlimited results and null values are allowed and
    /// produce an empty string.
    /// </param>
    /// <returns>
    /// Plain Persian text listing GB quantity, per-GB rate, traffic subtotal, and either day-rate subtotal or lifetime
    /// multiplier, followed by the unit total. The text contains no Telegram markup and is safe to embed in both plain
    /// messages and HTML messages.
    /// </returns>
    /// <remarks>
    /// This method only formats <see cref="XuiV3ResolvedPurchase.MeteredPriceBreakdown" /> and never recalculates a
    /// payable amount. It has no wallet, database, ledger, Telegram-send, tenant, or XUI side effects.
    /// </remarks>
    /// <example>
    /// <code>
    /// var resolved = purchaseService.ResolvePurchase(selection, isColleague: false);
    /// var details = XuiV3PurchaseService.BuildMeteredPriceBreakdownText(resolved);
    /// </code>
    /// </example>
    public static string BuildMeteredPriceBreakdownText(XuiV3ResolvedPurchase resolved)
    {
        var breakdown = resolved?.MeteredPriceBreakdown;
        return breakdown == null
            ? string.Empty
            : TariffPresenter.BuildMeteredPriceBreakdownText(ToBreakdownView(breakdown));
    }

    /// <summary>Projects a resolved metered breakdown into the immutable presentation view.</summary>
    /// <param name="breakdown">Authoritative breakdown returned by <see cref="CalculateMeteredPriceBreakdown"/>.</param>
    /// <returns>Detached presentation DTO without pricing behavior.</returns>
    private static MeteredBreakdownView ToBreakdownView(XuiV3MeteredPriceBreakdown breakdown) => new(
        breakdown.TrafficGb,
        breakdown.PricePerGbToman,
        breakdown.TrafficSubtotalToman,
        breakdown.DurationDays,
        breakdown.PricePerDayToman,
        breakdown.DurationSubtotalToman,
        breakdown.LifetimePriceMultiplier,
        breakdown.IsLifetime,
        breakdown.RawTotalToman,
        breakdown.TotalPriceToman);

    /// <summary>
    /// Checks whether a metered traffic amount satisfies the configured service minimum.
    /// </summary>
    /// <param name="service">Metered service definition that owns the traffic policy.</param>
    /// <param name="trafficGb">Customer-selected traffic amount in GB.</param>
    /// <returns>
    /// <c>true</c> when <paramref name="trafficGb"/> is greater than or equal to the configured minimum; otherwise <c>false</c>.
    /// </returns>
    public static bool MeetsMinimumTraffic(XuiV3ServiceDefinition service, int trafficGb)
    {
        return trafficGb >= GetMinimumTrafficGb(service);
    }

    /// <summary>
    /// Builds the owned-bot duration keyboard for a metered service and traffic selection.
    /// </summary>
    /// <param name="serviceKey">Global service key from <c>xui-v3-service-plans.json</c>.</param>
    /// <param name="trafficGb">Previously selected traffic in whole GB, encoded into each callback.</param>
    /// <param name="isColleague">Current owned-buyer role used for price display. Null preserves the legacy duration-only view.</param>
    /// <returns>An inline keyboard containing only enabled durations plus a back button.</returns>
    /// <remarks>
    /// Displays the family, volume, term and authoritative role price when the caller supplies the role. The callback
    /// handler and <see cref="ResolvePurchase" /> still revalidate the selection before payment.
    /// </remarks>
    /// <example>
    /// <code>
    /// var keyboard = purchaseService.BuildDurationKeyboard("normal", 30);
    /// </code>
    /// </example>
    public InlineKeyboardMarkup BuildDurationKeyboard(string serviceKey, int trafficGb, bool? isColleague = null)
    {
        var service = FindService(serviceKey);
        var rows = GetEnabledDurationOptions(service)
            .Select(duration => new[]
            {
                InlineKeyboardButton.WithCallbackData(
                    isColleague.HasValue
                        ? $"{XuiCustomerServiceText.Label(service)} · {trafficGb} گیگ · {duration.DisplayName} · {CalculateMeteredPriceBreakdown(service, duration, trafficGb, isColleague.Value).TotalPriceToman.FormatCurrency()}"
                        : duration.DisplayName,
                    XuiV3PurchaseCallbacks.Duration(service.Key, trafficGb, duration.Key))
            })
            .Append(new[] { InlineKeyboardButton.WithCallbackData("بازگشت", XuiV3PurchaseCallbacks.Service(service.Key)) })
            .ToArray();

        return new InlineKeyboardMarkup(rows);
    }

    /// <summary>
    /// Builds the owned-bot unlimited-plan callback keyboard for the current buyer role.
    /// </summary>
    /// <param name="serviceKey">Enabled global unlimited service key encoded into generated callbacks.</param>
    /// <param name="isColleague">Current owned-bot buyer role used for audience filtering and displayed price.</param>
    /// <returns>
    /// An inline keyboard containing only owned-authorized plans with a positive role price, followed by back navigation.
    /// </returns>
    /// <remarks>
    /// Each button uses the customer-facing family title and shows its fair-usage quota, term and role price.
    /// Keyboard visibility is presentation only. Callback, restored state, preview, and confirmation handlers must use
    /// <see cref="ResolveOwnedPurchase" /> or the same central audience predicate before any side effect.
    /// </remarks>
    /// <example>
    /// <code>
    /// var keyboard = purchaseService.BuildUnlimitedPlanKeyboard("unlimited", credUser.IsColleague);
    /// </code>
    /// </example>
    public InlineKeyboardMarkup BuildUnlimitedPlanKeyboard(string serviceKey, bool isColleague)
    {
        var service = FindService(serviceKey);
        var rows = GetUnlimitedPlansForOwnedBot(service, isColleague)
            .Where(p => p.Price.GetForRole(isColleague) > 0)
            .Select(plan => new[]
            {
                InlineKeyboardButton.WithCallbackData(
                    XuiCustomerServiceText.PackageOption(service, plan, plan.Price.GetForRole(isColleague).FormatCurrency()),
                    XuiV3PurchaseCallbacks.UnlimitedPlan(service.Key, plan.Key))
            })
            .Append(new[] { InlineKeyboardButton.WithCallbackData("بازگشت", XuiV3PurchaseCallbacks.BackToServices()) })
            .ToArray();

        return new InlineKeyboardMarkup(rows);
    }

    public InlineKeyboardMarkup BuildConfirmKeyboard(XuiV3PurchaseSelection selection)
    {
        return new InlineKeyboardMarkup(new[]
        {
            new[]
            {
                InlineKeyboardButton.WithCallbackData("تایید نهایی", XuiV3PurchaseCallbacks.Confirm(selection)),
                InlineKeyboardButton.WithCallbackData("انصراف", XuiV3PurchaseCallbacks.Cancel())
            },
            new[]
            {
                InlineKeyboardButton.WithCallbackData("بازگشت", XuiV3PurchaseCallbacks.BackToServices())
            }
        });
    }

    /// <summary>
    /// Builds the final owned-bot purchase confirmation shown before any wallet debit or XUI account creation.
    /// </summary>
    /// <param name="selection">
    /// Current owned-bot purchase selection containing the global service key, metered traffic/duration or unlimited
    /// plan key, account count, and optional user comment.
    /// </param>
    /// <param name="isColleague">
    /// <c>true</c> when the current credentials profile receives colleague rates; otherwise <c>false</c> for public rates.
    /// </param>
    /// <returns>
    /// Plain Persian Telegram text containing the selected plan, authoritative per-account and order totals, and a
    /// detailed metered price breakdown when applicable. Dynamic user comments remain plain text.
    /// </returns>
    /// <remarks>
    /// The message is preview-only. It reads the current global catalog through <see cref="ResolveOwnedPurchase" /> so
    /// role-forbidden unlimited plans fail closed, but it does not debit a wallet, write a ledger row, create an XUI
    /// account, or send Telegram content itself.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Thrown when the selected service, duration, or pricing configuration is invalid.</exception>
    /// <exception cref="OverflowException">Thrown when the configured price exceeds the supported toman range.</exception>
    /// <example>
    /// <code>
    /// var text = purchaseService.BuildSummaryText(selection, credUser.IsColleague);
    /// </code>
    /// </example>
    public string BuildSummaryText(XuiV3PurchaseSelection selection, bool isColleague)
    {
        var resolved = ResolveOwnedPurchase(selection, isColleague);
        return BuildSummaryText(selection, resolved);
    }

    /// <summary>
    /// Builds the final owned-bot purchase confirmation from an already resolved, immutable price snapshot.
    /// </summary>
    /// <param name="selection">
    /// Current owned-bot selection. Its account count and optional comment are presentation values; its plan fields
    /// must be the same values that produced <paramref name="resolved"/>.
    /// </param>
    /// <param name="resolved">
    /// Authoritative result returned by <see cref="ResolveOwnedPurchase" /> for the same selection and buyer role. The
    /// value contains the per-account toman price and metered price breakdown.
    /// </param>
    /// <returns>
    /// Plain Persian Telegram text containing the service family, purchase terms, per-account and total prices, and the detailed
    /// metered calculation. The method does not reread the catalog or recalculate the price.
    /// </returns>
    /// <remarks>
    /// This overload lets a caller use one catalog snapshot for the summary, total payable amount, and payment-method
    /// eligibility. Final purchase confirmation must still call the central resolver again so catalog changes made
    /// after the preview fail closed before any wallet, ledger, order, or XUI effect.
    /// </remarks>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="selection"/> or <paramref name="resolved"/> is null.
    /// </exception>
    /// <example>
    /// <code>
    /// var resolved = purchaseService.ResolveOwnedPurchase(selection, credUser.IsColleague);
    /// var text = purchaseService.BuildSummaryText(selection, resolved);
    /// </code>
    /// </example>
    /// <exception cref="OverflowException">The requested count times the rounded unit price exceeds whole-toman range.</exception>
    public string BuildSummaryText(
        XuiV3PurchaseSelection selection,
        XuiV3ResolvedPurchase resolved)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(resolved);

        var accountCount = NormalizeAccountCount(selection.AccountCount);
        var totalPrice = PricePolicy.ForAccounts(resolved.PriceToman, accountCount);
        return TariffPresenter.BuildPurchaseSummaryText(new PurchaseSummaryView(
            ServiceSalesPolicy.GetCategory(resolved.Service),
            accountCount,
            resolved.IsUnlimited,
            resolved.TrafficBytes,
            resolved.TrafficGb,
            resolved.DurationDays,
            resolved.LimitIp,
            resolved.PriceToman,
            totalPrice,
            selection.UserComment,
            resolved.MeteredPriceBreakdown == null ? null : ToBreakdownView(resolved.MeteredPriceBreakdown)));
    }

    /// <summary>
    /// Builds the HTML tariff message shown to owned-bot customers and colleagues.
    /// </summary>
    /// <param name="isColleague">
    /// <c>true</c> when the caller is a colleague and colleague prices should be shown;
    /// <c>false</c> when normal customer prices should be shown.
    /// </param>
    /// <returns>
    /// HTML-formatted Persian text that is safe to send with <c>ParseMode.Html</c>. The text includes only enabled
    /// plans available to the owned buyer role, role-specific prices, applicable lifetime multipliers, and valid
    /// traffic presets.
    /// </returns>
    /// <remarks>
    /// The tariff message is derived from <c>xui-v3-service-plans.json</c> and omits disabled durations and unlimited
    /// plans unavailable to the supplied owned role. It does not persist data or calculate a payable invoice;
    /// <see cref="ResolveOwnedPurchase" /> remains authoritative for checkout.
    /// </remarks>
    /// <example>
    /// <code>
    /// var text = purchaseService.BuildTariffsText(credUser.IsColleague);
    /// await botClient.SendMessage(chatId, text, parseMode: ParseMode.Html);
    /// </code>
    /// </example>
    public string BuildTariffsText(bool isColleague)
    {
        var sections = new List<OwnedTariffServiceView>();
        foreach (var service in GetEnabledServices())
        {
            if (service.IsUnlimited)
            {
                var plans = GetUnlimitedPlansForOwnedBot(service, isColleague)
                    .OrderBy(plan => plan.Days)
                    .Select(plan => new TariffUnlimitedPlanView(
                        plan.DisplayName,
                        plan.Days,
                        plan.FairUsageGb,
                        plan.MaxUsers,
                        plan.Price.GetForRole(isColleague)))
                    .ToList();
                sections.Add(new OwnedTariffServiceView(
                    service.Key,
                    service.DisplayName,
                    IsUnlimited: true,
                    plans,
                    PricePerGbToman: 0,
                    Array.Empty<int>(),
                    ShowDailyPrice: false,
                    PricePerDayToman: 0,
                    ShowLifetimeMultiplier: false,
                    service.LifetimePriceMultiplier,
                    Array.Empty<string>()));
            }
            else
            {
                var visibleTrafficOptions = GetVisibleTrafficOptions(service);
                var enabledDurations = GetEnabledDurationOptions(service);
                var hasDailyPrice = (service.PricePerDay?.User ?? 0L) > 0 ||
                                    (service.PricePerDay?.Colleague ?? 0L) > 0;
                var showDailyPrice = hasDailyPrice && enabledDurations.Any(duration => duration.Days > 0);
                var showLifetimeMultiplier = (hasDailyPrice || service.LifetimePriceMultiplier != 1D) &&
                                             enabledDurations.Any(duration => duration.Days == 0);
                var durations = enabledDurations
                    .OrderBy(duration => duration.Days)
                    .Select(duration => duration.Days <= 0
                        ? duration.DisplayName
                        : $"{duration.DisplayName} ({duration.Days} روز)")
                    .ToList();
                sections.Add(new OwnedTariffServiceView(
                    service.Key,
                    service.DisplayName,
                    IsUnlimited: false,
                    Array.Empty<TariffUnlimitedPlanView>(),
                    service.GetPricePerGb(isColleague),
                    visibleTrafficOptions,
                    showDailyPrice,
                    showDailyPrice ? service.GetPricePerDay(isColleague) : 0,
                    showLifetimeMultiplier,
                    service.LifetimePriceMultiplier,
                    durations));
            }
        }

        return TariffPresenter.BuildOwnedTariffsHtml(isColleague, sections);
    }

    /// <summary>Compares the current profile balance to a role-priced batch without reserving funds.</summary>
    /// <param name="user">Required global credential profile with the buyer's current role and whole-toman balance.</param>
    /// <param name="selection">Required bot-scoped catalog selection and account count to normalize.</param>
    /// <returns>True when the supplied balance covers the entire batch; not authorization for provisioning.</returns>
    /// <remarks>Reads the catalog only. Confirmation must separately enforce audience and funding controls.</remarks>
    /// <exception cref="InvalidOperationException">The selected offering is not priced in the current catalog.</exception>
    /// <exception cref="OverflowException">The batch total exceeds signed 64-bit toman.</exception>
    /// <example><code>var sufficient = purchaseService.CanAfford(profile, selection);</code></example>
    public bool CanAfford(CredUser user, XuiV3PurchaseSelection selection)
    {
        var resolved = ResolvePurchase(selection, user.IsColleague);
        return user.AccountBalance >= PricePolicy.ForAccounts(resolved.PriceToman, NormalizeAccountCount(selection.AccountCount));
    }

    private static string Html(string value)
    {
        return System.Net.WebUtility.HtmlEncode(value ?? string.Empty);
    }

    /// <summary>Resolves a purchase and provisions one account using the caller's stable business operation key.</summary>
    /// <param name="user">Detached global credentials profile identifying the Telegram owner and pricing role.</param>
    /// <param name="serverInfo">Required private panel endpoint and authentication; never log credentials.</param>
    /// <param name="selection">Required tenant or owned plan selection; catalog pricing is revalidated before provisioning.</param>
    /// <param name="selectedCountry">Panel tag used in legacy bot/user state and account metadata.</param>
    /// <param name="cancellationToken">Cancellation of local reservation and external panel operations.</param>
    /// <param name="metadataOptions">Optional audit/state options; supplies the stable order/account operation key for recovery.</param>
    /// <param name="adminActorTelegramUserId">Optional authenticated Telegram sender id for admin issuance, not the owner id.
    /// A positive configured super-admin id bypasses only the customer traffic minimum; null preserves customer policy.</param>
    /// <returns>Creation proof or a safe failed result. A failed or ambiguous reservation never authorizes another addClient.</returns>
    /// <remarks>Both single and owned bulk items use the same resolved provisioning path. Callers settle separately before delivery.
    /// Client identity is persisted before HTTP when the operation key is supplied; repeated calls use read-back only.</remarks>
    /// <exception cref="UnauthorizedAccessException">The supplied admin actor is not a configured super-admin.</exception>
    /// <exception cref="InvalidOperationException">The selected service, traffic, duration or pricing is invalid.</exception>
    /// <example><code>var result = await service.CreateAccountAsync(user, panel, selection, "primary", token, metadataOptions);</code></example>
    public async Task<XuiV3AccountCreationResult> CreateAccountAsync(
        CredUser user,
        ServerInfo serverInfo,
        XuiV3PurchaseSelection selection,
        string selectedCountry,
        CancellationToken cancellationToken = default,
        XuiV3AccountMetadataOptions metadataOptions = null,
        long? adminActorTelegramUserId = null)
    {
        var resolved = ResolvePurchase(selection, user.IsColleague, adminActorTelegramUserId);
        return await CreateResolvedAccountAsync(user, serverInfo, resolved, selectedCountry,
            metadataOptions ?? new XuiV3AccountMetadataOptions(), cancellationToken);
    }

    /// <summary>Provisions one slot against the approved terms without reading a changing catalog a second time.</summary>
    /// <param name="user">Required payer/recipient profile identified by Telegram owner ID.</param>
    /// <param name="serverInfo">Authenticated XUI server, never persisted in order metadata.</param>
    /// <param name="resolved">Already authorized price, quota, duration and placement from this execution.</param>
    /// <param name="selectedCountry">Legacy server label passed through to the existing metadata builder.</param>
    /// <param name="metadataOptions">Item-specific key, counter, state flags and any authorized price override.</param>
    /// <param name="cancellationToken">Cancellation before reservation, HTTP or state persistence.</param>
    /// <returns>One creation outcome for the given slot; no debit or Telegram delivery.</returns>
    /// <remarks>Uses the existing irrevocable POST claim and GET-only recovery.</remarks>
    /// <example><code>var result = await CreateResolvedAccountAsync(buyer, server, plan, tag, options, token);</code></example>
    private async Task<XuiV3AccountCreationResult> CreateResolvedAccountAsync(CredUser user, ServerInfo serverInfo,
        XuiV3ResolvedPurchase resolved, string selectedCountry, XuiV3AccountMetadataOptions metadataOptions,
        CancellationToken cancellationToken)
    {
        metadataOptions.AccountCounter = await ResolveAccountCounterAsync(user, metadataOptions);
        var inboundIds = ResolveServiceInboundIds(resolved.Service);
        var trafficBytes = metadataOptions.TrafficBytes > 0 ? metadataOptions.TrafficBytes : resolved.TrafficBytes;
        var priceToman = metadataOptions.PriceTomanOverride ?? resolved.PriceToman;
        Console.WriteLine(
            $"[XUIv3] create account target panel url={serverInfo?.Url}, rootPath={serverInfo?.RootPath}, panelTag={selectedCountry}, service={resolved.Service.Key}, inboundIds=[{string.Join(",", inboundIds)}]");

        var accountDto = new AccountDto
        {
            TelegramUserId = user.TelegramUserId,
            SelectedCountry = selectedCountry,
            SelectedPeriod = resolved.DurationDays <= 0 ? "Unlimited" : $"{resolved.DurationDays} Days",
            TotoalGB = resolved.TrafficGb.ToString(),
            ServerInfo = serverInfo,
            AccType = resolved.Service.Key,
            IsColleague = user.IsColleague,
            AccountCounter = metadataOptions.AccountCounter
        };

        return await ApiServicev3.CreateUserAccountAsync(
            accountDto,
            _configuration,
            new XuiV3CreateAccountOptions
            {
                OperationKey = metadataOptions.OperationKey,
                OperationStore = _creationOperations,
                AuthorizedByKey = metadataOptions.AuthorizedByKey,
                PriceToman = priceToman,
                InboundIds = inboundIds,
                TrafficGb = resolved.TrafficGb,
                TrafficBytes = trafficBytes,
                DurationDays = resolved.DurationDays,
                LimitIp = resolved.LimitIp,
                StartExpiryAfterFirstUse = resolved.IsUnlimited,
                Comment = BuildClientComment(user, resolved, inboundIds, serverInfo, metadataOptions, trafficBytes, priceToman),
                SaveUserStatus = metadataOptions.SaveUserStatus
            },
            cancellationToken);
    }

    /// <summary>
    /// Provisions exactly one panel client with caller-supplied traffic and lifetime limits while reusing the plan
    /// catalog's authoritative service placement.
    /// </summary>
    /// <param name="user">
    /// Detached global credentials profile of the account recipient. Its <see cref="CredUser.TelegramUserId" /> becomes
    /// the panel owner and, when <see cref="XuiV3AccountMetadataOptions.SaveUserStatus" /> is enabled, the users.db state
    /// owner. <see cref="CredUser.IsColleague" /> is recorded in the panel comment only; it never changes pricing here.
    /// </param>
    /// <param name="serverInfo">Authenticated panel endpoint for the tenant or owned account. Never logged.</param>
    /// <param name="placement">
    /// Placement produced by <see cref="ResolveTenantProvisionalPlacement" /> from the ORIGINAL tenant order selection.
    /// This type cannot be constructed from a bare service key, which is what makes the tenant eligibility check
    /// structurally unavoidable. Must not be <c>null</c>.
    /// </param>
    /// <param name="selectedCountry">Panel tag stored in legacy user state for display and audit.</param>
    /// <param name="trafficGb">
    /// Traffic limit in whole GB. Must be greater than zero; no catalog minimum is applied. This value is the single
    /// source of the panel quota: the byte quota is always <c>ApiService.ConvertGBToBytes(trafficGb)</c>.
    /// </param>
    /// <param name="durationDays">Lifetime in whole days. Must be greater than zero; no catalog duration key is required.</param>
    /// <param name="cancellationToken">Cancellation of the reservation, the single panel POST, and read-back recovery.</param>
    /// <param name="metadataOptions">
    /// Optional durable operation key, plan-label override, price override, and audit options. A durable operation key
    /// makes repeated calls read-back only.
    /// </param>
    /// <returns>
    /// Verified creation proof, or a safe failure. <see cref="XuiV3AccountCreationResult.Success" /> is the only positive
    /// signal; an ambiguous result never authorizes another panel create and must be reconciled by reading the panel.
    /// </returns>
    /// <exception cref="ArgumentNullException">The credentials profile, panel descriptor, or placement is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The supplied traffic or duration is not positive.</exception>
    /// <exception cref="ArgumentException">
    /// <see cref="XuiV3AccountMetadataOptions.TrafficBytes" /> was supplied with a value that disagrees with
    /// <c>ApiService.ConvertGBToBytes(trafficGb)</c>. A quota mismatch is rejected rather than silently applied, because
    /// the customer-visible "1 GB" must always mean exactly 1 GiB on the panel.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The placement carries no enabled service, so no trusted server/inbound mapping exists.
    /// </exception>
    /// <remarks>
    /// This entry point exists for account shapes that are deliberately not catalog plans, specifically the provisional
    /// tenant card-to-card courtesy account whose limits are policy constants rather than customer selections. It accepts
    /// only a <see cref="XuiV3ProvisionalPlacement" /> so the caller must have cleared
    /// <see cref="ResolveTenantProvisionalPlacement" /> first, and it reuses the shared enabled-service lookup and
    /// <see cref="ResolveServiceInboundIds" /> so server/inbound placement is never duplicated. It deliberately does not
    /// call <see cref="ResolvePurchase" />, which would reject limits below the configured service minimum and any
    /// duration key the catalog does not define.
    ///
    /// Quota integrity: the panel quota is always derived from <paramref name="trafficGb" />. A conflicting
    /// <see cref="XuiV3AccountMetadataOptions.TrafficBytes" /> is rejected with <see cref="ArgumentException" /> instead of
    /// being allowed to produce a different amount than the customer was promised.
    ///
    /// Side effects: one panel client is created through the same Reserve / single-POST / Applied-or-Ambiguous boundary as
    /// <see cref="CreateAccountAsync" />. No wallet debit, ledger entry, order mutation, or Telegram send happens here;
    /// callers own financial settlement and customer delivery. An optional pending tenant receipt conditions the initial POST claim.
    /// </remarks>
    /// <example>
    /// <code>
    /// // The original ordered plan is revalidated for current tenant eligibility first.
    /// var placement = purchaseService.ResolveTenantProvisionalPlacement(originalSelection);
    ///
    /// var result = await purchaseService.CreateAccountWithExplicitLimitsAsync(
    ///     user,
    ///     serverInfo,
    ///     placement,
    ///     selectedCountry: "tenant-card-provisional",
    ///     trafficGb: 1,
    ///     durationDays: 1,
    ///     cancellationToken: cancellationToken,
    ///     metadataOptions: new XuiV3AccountMetadataOptions
    ///     {
    ///         OperationKey = TenantCardProvisionalProvisioningService.BuildCreateOperationKey(order.OrderId),
    ///         PendingTenantReceiptId = acceptedReceiptId,
    ///         PlanKeyOverride = "provisional-1gb-1d",
    ///         PriceTomanOverride = 0,
    ///         SaveUserStatus = false
    ///     });
    /// </code>
    /// </example>
    internal async Task<XuiV3AccountCreationResult> CreateAccountWithExplicitLimitsAsync(
        CredUser user,
        ServerInfo serverInfo,
        XuiV3ProvisionalPlacement placement,
        string selectedCountry,
        int trafficGb,
        int durationDays,
        CancellationToken cancellationToken = default,
        XuiV3AccountMetadataOptions metadataOptions = null)
    {
        if (user == null)
            throw new ArgumentNullException(nameof(user));
        if (serverInfo == null)
            throw new ArgumentNullException(nameof(serverInfo));
        if (placement?.Service == null)
            throw new ArgumentNullException(nameof(placement));
        if (trafficGb <= 0)
            throw new ArgumentOutOfRangeException(nameof(trafficGb));
        if (durationDays <= 0)
            throw new ArgumentOutOfRangeException(nameof(durationDays));

        metadataOptions ??= new XuiV3AccountMetadataOptions();
        metadataOptions.AccountCounter = await ResolveAccountCounterAsync(user, metadataOptions);

        // The caller-supplied GB value is the single source of the quota. A conflicting byte override is refused rather
        // than applied, so "1 GB" on the button can never become a different amount on the panel.
        var trafficBytes = ApiService.ConvertGBToBytes(trafficGb);
        if (metadataOptions.TrafficBytes > 0 && metadataOptions.TrafficBytes != trafficBytes)
        {
            throw new ArgumentException(
                $"TrafficBytes ({metadataOptions.TrafficBytes}) must equal ConvertGBToBytes({trafficGb}) ({trafficBytes}).",
                nameof(metadataOptions));
        }

        // Placement was already authorized against the original order selection; the commercial limits below are
        // caller-owned policy, so catalog minimum-traffic and duration-key validation is intentionally skipped.
        var service = placement.Service;
        var inboundIds = placement.InboundIds?.Distinct().ToList() ?? ResolveServiceInboundIds(service);
        var priceToman = metadataOptions.PriceTomanOverride ?? 0L;
        var resolved = new XuiV3ResolvedPurchase
        {
            Service = service,
            TrafficGb = trafficGb,
            TrafficBytes = trafficBytes,
            DurationDays = durationDays,
            LimitIp = 0,
            PriceToman = priceToman,
            IsUnlimited = false
        };
        Console.WriteLine(
            $"[XUIv3] create explicit-limit account target panel url={serverInfo.Url}, rootPath={serverInfo.RootPath}, panelTag={selectedCountry}, service={service.Key}, inboundIds=[{string.Join(",", inboundIds)}], trafficGb={trafficGb}, durationDays={durationDays}");

        var accountDto = new AccountDto
        {
            TelegramUserId = user.TelegramUserId,
            SelectedCountry = selectedCountry,
            SelectedPeriod = $"{durationDays} Days",
            TotoalGB = trafficGb.ToString(),
            ServerInfo = serverInfo,
            AccType = service.Key,
            IsColleague = user.IsColleague,
            AccountCounter = metadataOptions.AccountCounter
        };

        return await ApiServicev3.CreateUserAccountAsync(
            accountDto,
            _configuration,
            new XuiV3CreateAccountOptions
            {
                OperationKey = metadataOptions.OperationKey,
                OperationStore = _creationOperations,
                AuthorizedByKey = metadataOptions.AuthorizedByKey,
                PriceToman = priceToman,
                InboundIds = inboundIds,
                TrafficGb = trafficGb,
                TrafficBytes = trafficBytes,
                DurationDays = durationDays,
                LimitIp = 0,
                StartExpiryAfterFirstUse = false,
                PendingTenantReceiptId = metadataOptions.PendingTenantReceiptId,
                Comment = BuildClientComment(user, resolved, inboundIds, serverInfo, metadataOptions, trafficBytes, priceToman),
                SaveUserStatus = metadataOptions.SaveUserStatus
            },
            cancellationToken);
    }

    /// <summary>
    /// Creates one or more XUI v3 accounts and returns a partial-success result instead of throwing panel failures.
    /// </summary>
    /// <param name="user">
    /// Credentials profile of the Telegram user who owns the created accounts. The Telegram id is stored in panel
    /// metadata and, when <see cref="XuiV3BulkCreateOptions.SaveUserStatus"/> is enabled, in users.db state rows.
    /// </param>
    /// <param name="serverInfo">Configured XUI v3 panel endpoint, credentials, root path, and optional API token.</param>
    /// <param name="selection">Resolved purchase selection requested by the user or admin flow.</param>
    /// <param name="selectedCountry">Panel tag or URL stored in the legacy user state for display and audit.</param>
    /// <param name="options">Optional bulk metadata, account count, override price, and audit settings.</param>
    /// <param name="cancellationToken">Cancellation token for panel calls, users.db writes, and inter-account delay.</param>
    /// <param name="adminActorTelegramUserId">Optional authenticated Telegram sender id for admin issuance, not the recipient.
    /// Must be a positive configured super-admin id; null retains customer minimums. Revalidated for each account.</param>
    /// <returns>
    /// A bulk creation result containing every successfully created account and the first failure that stopped the
    /// loop. Panel HTTP timeouts and API exceptions are converted to <see cref="XuiV3BulkCreationFailure"/> so owned,
    /// tenant, and super-admin flows can show a clean error without crashing the Telegram receiver.
    /// </returns>
    /// <remarks>
    /// The method preserves partial success. If account 1 is created and account 2 times out, callers must charge or
    /// deliver only the successful accounts and show the failure list for the rest. Shutdown cancellation is not
    /// swallowed and still propagates through <see cref="OperationCanceledException"/>. Full panel exceptions are
    /// retained only in the private daily diagnostic log; every failure returned to callers contains fixed,
    /// Telegram-safe text and must not be replaced with <see cref="Exception.Message"/>.
    /// Admin issuance bypasses only the customer traffic minimum for the batch and each child account; no wallet debit
    /// is performed here and durable operation keys and recipient ownership remain unchanged.
    /// Requested and successful totals share the same unit price. Only proven successes are eligible for delivery.
    /// </remarks>
    /// <exception cref="OverflowException">The requested batch exceeds signed 64-bit toman before provisioning.</exception>
    /// <exception cref="UnauthorizedAccessException">The supplied admin actor is not a configured super-admin.</exception>
    /// <exception cref="InvalidOperationException">The selected service, traffic, duration or pricing is invalid.</exception>
    /// <example>
    /// <code>
    /// var result = await purchaseService.CreateBulkAccountsAsync(
    ///     user,
    ///     serverInfo,
    ///     selection,
    ///     selectedCountry: "default",
    ///     cancellationToken: cancellationToken);
    ///
    /// if (result.SuccessfulCount == 0)
    ///     await bot.SendMessage(chatId, result.Failures[0].Message, cancellationToken: cancellationToken);
    /// </code>
    /// </example>
    public async Task<XuiV3BulkCreationResult> CreateBulkAccountsAsync(
        CredUser user,
        ServerInfo serverInfo,
        XuiV3PurchaseSelection selection,
        string selectedCountry,
        XuiV3BulkCreateOptions options = null,
        CancellationToken cancellationToken = default,
        long? adminActorTelegramUserId = null)
    {
        options ??= new XuiV3BulkCreateOptions();
        var resolved = ResolvePurchase(selection, user.IsColleague, adminActorTelegramUserId);
        return await CreateApprovedBatchAsync(user, serverInfo, selection, selectedCountry, options,
            resolved, cancellationToken, adminActorTelegramUserId);
    }

    /// <summary>Runs ordered slots at one accepted owned price, stopping immediately on any unproved creation.</summary>
    /// <param name="user">Global credentials of the authorized buyer or administrative recipient.</param>
    /// <param name="serverInfo">Private XUI panel pinned at admission.</param>
    /// <param name="selection">Approved selection with original account count, never parsed from a stale callback.</param>
    /// <param name="selectedCountry">Existing panel tag passed to the legacy creation adapter.</param>
    /// <param name="options">Required order identity and per-item metadata; owned sales omit all price overrides.</param>
    /// <param name="resolved">Exact snapshot validated for this audience before the first slot.</param>
    /// <param name="cancellationToken">Cancellation between items or during external work.</param>
    /// <param name="adminActorTelegramUserId">Null in customer flows. A positive super-admin ID must be revalidated for every manual item.</param>
    /// <returns>Private creation proofs for the successful prefix and at most one failed slot, without charging or sending.</returns>
    /// <remarks>Manual issuance retains per-item administrative revalidation. Recovered sales do not enter this loop.</remarks>
    /// <example><code>var batch = await CreateApprovedBatchAsync(buyer, server, plan, tag, options, quote, token);</code></example>
    internal async Task<XuiV3BulkCreationResult> CreateApprovedBatchAsync(CredUser user, ServerInfo serverInfo,
        XuiV3PurchaseSelection selection, string selectedCountry, XuiV3BulkCreateOptions options,
        XuiV3ResolvedPurchase resolved, CancellationToken cancellationToken, long? adminActorTelegramUserId = null)
    {
        var accountCount = NormalizeAccountCount(options.AccountCount > 0 ? options.AccountCount : selection.AccountCount);
        var bulkOrderId = string.IsNullOrWhiteSpace(options.BulkOrderId)
            ? $"x3-{user.TelegramUserId}-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}"
            : options.BulkOrderId;

        var result = new XuiV3BulkCreationResult
        {
            BulkOrderId = bulkOrderId,
            RequestedCount = accountCount,
            UnitPriceToman = options.PriceTomanOverride ?? resolved.PriceToman,
            TotalRequestedPriceToman = PricePolicy.ForAccounts(options.PriceTomanOverride ?? resolved.PriceToman, accountCount),
            ServiceKey = resolved.Service.Key,
            ServiceName = resolved.Service.DisplayName,
            IsUnlimited = resolved.IsUnlimited,
            TrafficGb = resolved.TrafficGb,
            TrafficBytes = options.TrafficBytes > 0 ? options.TrafficBytes : resolved.TrafficBytes,
            DurationDays = resolved.DurationDays
        };

        for (var i = 1; i <= accountCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var createOptions = new XuiV3AccountMetadataOptions
            {
                OperationKey = PurchaseBatch.CreationKey(bulkOrderId, i),
                UserComment = options.UserComment,
                BulkOrderId = bulkOrderId,
                BulkIndex = i,
                BulkTotal = accountCount,
                IsTrial = options.IsTrial,
                TrialKey = options.TrialKey,
                TrafficBytes = options.TrafficBytes,
                PriceTomanOverride = options.PriceTomanOverride,
                CreatedByTelegramUserId = options.CreatedByTelegramUserId,
                LastUpdatedByTelegramUserId = options.LastUpdatedByTelegramUserId,
                LastAction = options.LastAction,
                AccountCounter = options.NextAccountCounter > 0 ? options.NextAccountCounter + i - 1 : 0,
                SaveUserStatus = options.SaveUserStatus
            };

            XuiV3AccountCreationResult created;
            try
            {
                created = adminActorTelegramUserId.HasValue
                    ? await CreateAccountAsync(user, serverInfo, selection, selectedCountry, cancellationToken, createOptions, adminActorTelegramUserId)
                    : await CreateResolvedAccountAsync(user, serverInfo, resolved, selectedCountry, createOptions, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Preserve the full exception only in internal diagnostics. Telegram receives a fixed safe message.
                DailyErrorFileLoggerProvider.WriteExternalDiagnostic(
                    _configuration,
                    LogLevel.Error,
                    nameof(XuiV3PurchaseService),
                    $"XUI v3 bulk account creation failed. bulkOrderId={bulkOrderId}, index={i}",
                    ex);
                result.Failures.Add(new XuiV3BulkCreationFailure
                {
                    Index = i,
                    Message = XuiV3UserSafeError.ForAccountCreation(ex)
                });
                break;
            }

            if (!created.Success)
            {
                result.Failures.Add(new XuiV3BulkCreationFailure
                {
                    Index = i,
                    Email = created.Email,
                    Message = XuiV3UserSafeError.ForAccountCreation(created.Message)
                });
                break;
            }

            result.CreatedAccounts.Add(created);

            if (i < accountCount && options.DelayBetweenCreatesMs > 0)
                await Task.Delay(options.DelayBetweenCreatesMs, cancellationToken);
        }

        result.SuccessfulCount = result.CreatedAccounts.Count;
        result.TotalSuccessfulPriceToman = PricePolicy.ForAccounts(result.UnitPriceToman, result.SuccessfulCount);
        return result;
    }

    /// <summary>Prices a finite test using the live colleague per-GiB and per-day rates, including fractional national traffic.</summary>
    /// <param name="serviceKey">Required enabled global metered test catalog key, <c>national</c> or <c>normal</c>.</param>
    /// <param name="trafficBytes">Positive authoritative panel allowance in bytes; one catalog GB means 1,073,741,824 bytes.</param>
    /// <param name="durationDays">Positive whole-day lifetime of the test; the owned test flow passes three.</param>
    /// <returns>Positive upward-rounded total in Iranian toman, safe for a preview but not itself payment authorization.</returns>
    /// <remarks>
    /// The shared trial policy uses the finite metered formula: traffic × colleague volume rate plus days ×
    /// colleague daily rate. A 100 MiB national test is billed as 100/1024 GiB, not a full display GB. The ordinary
    /// purchase traffic minimum is unchanged; this explicit test policy does not enable small regular purchases.
    /// No wallet, ledger, panel, or Telegram side effect occurs. Confirmers must recheck pricing before a new debit.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The byte allowance or finite lifetime is not positive.</exception>
    /// <exception cref="InvalidOperationException">The test service is disabled, invalid, unlimited, or has negative/zero-payable colleague pricing.</exception>
    /// <exception cref="OverflowException">The payable amount exceeds signed 64-bit toman.</exception>
    /// <example><code>var price = purchaseService.ResolveColleagueTrialPriceToman("national", 100L * 1024 * 1024, 3);</code></example>
    public long ResolveColleagueTrialPriceToman(string serviceKey, long trafficBytes, int durationDays)
    {
        if (trafficBytes <= 0) throw new ArgumentOutOfRangeException(nameof(trafficBytes));
        if (durationDays <= 0) throw new ArgumentOutOfRangeException(nameof(durationDays));
        if (serviceKey is not ("normal" or "national"))
            throw new InvalidOperationException("Only normal and national test services are supported.");
        var service = FindService(serviceKey);
        if (service.IsUnlimited)
            throw new InvalidOperationException("Test services must use metered pricing.");
        return MeteredPrice.Trial(trafficBytes, durationDays, service.GetPricePerGb(true), service.GetPricePerDay(true));
    }

    /// <summary>Reserves and creates one explicit-limit free or prepaid test using a stable business operation key.</summary>
    /// <param name="user">Required detached global Telegram profile of the authorized customer or colleague.</param>
    /// <param name="serverInfo">Required private panel endpoint and authentication; never expose its credentials.</param>
    /// <param name="serviceKey">Required enabled global test-service catalog key.</param>
    /// <param name="displayTrafficGb">Positive display allowance in GiB; the exact byte quota remains authoritative.</param>
    /// <param name="trafficBytes">Positive authoritative panel allowance in bytes, including 100 MiB national tests.</param>
    /// <param name="durationDays">Positive finite lifetime in whole days; test callers pass three.</param>
    /// <param name="trialKey">Required catalog/audit identity distinguishing ordinary, daily colleague, and paid colleague tests.</param>
    /// <param name="operationKey">Required immutable eligibility/grant purchase key; reuse it on every read-back or duplicate.</param>
    /// <param name="priceToman">Authoritative nonnegative whole-toman price: zero for a quota-approved free test, or the committed paid-wallet receipt amount.</param>
    /// <param name="cancellationToken">Cancellation of reservation, HTTP, and local persistence.</param>
    /// <returns>Verified creation or a safe unresolved failure; an existing key can never authorize a second POST.</returns>
    /// <remarks>
    /// The caller owns eligibility, free quota, paid preview/confirmation, exactly-once wallet debit and compensation.
    /// This method never mutates a wallet or ledger. A paid caller must persist its sufficient-balance debit and sole
    /// executor claim before calling. Trial metadata records the actual price and byte limit; notification failure
    /// cannot undo successful creation. Ordinary customer cooldown timestamps remain the caller's responsibility.
    /// Foreground trial network work shares the configured interactive budget (twelve seconds by default, at most
    /// fifteen) across the single POST and read-back/optional links. Expiry holds ambiguity; repeated keys are GET-only.
    /// Positive proof, cooldown/quota ownership and paid-wallet compensation remain separate from this network deadline.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The supplied price is negative.</exception>
    /// <exception cref="InvalidOperationException">The catalog or immutable creation identity conflicts with this request.</exception>
    /// <example><code>await purchaseService.CreateTrialAccountAsync(user, panel, "normal", 1, 1073741824, 3, "normal-colleague-daily-free", grant.OperationKey, 0, token);</code></example>
    public async Task<XuiV3AccountCreationResult> CreateTrialAccountAsync(
        CredUser user,
        ServerInfo serverInfo,
        string serviceKey,
        int displayTrafficGb,
        long trafficBytes,
        int durationDays,
        string trialKey,
        string operationKey,
        long priceToman,
        CancellationToken cancellationToken = default)
    {
        if (priceToman < 0) throw new ArgumentOutOfRangeException(nameof(priceToman));
        var service = FindService(serviceKey);
        var inboundIds = ResolveServiceInboundIds(service);
        var resolved = new XuiV3ResolvedPurchase
        {
            Service = service,
            Duration = new XuiV3DurationOption
            {
                Key = $"trial-{durationDays}d",
                DisplayName = $"تست {durationDays} روزه",
                Days = durationDays
            },
            TrafficGb = displayTrafficGb,
            TrafficBytes = trafficBytes,
            DurationDays = durationDays,
            LimitIp = 0,
            PriceToman = priceToman,
            IsUnlimited = false
        };

        Console.WriteLine(
            $"[XUIv3] create trial account target panel url={serverInfo?.Url}, rootPath={serverInfo?.RootPath}, service={service.Key}, trialKey={trialKey}, trafficBytes={trafficBytes}, inboundIds=[{string.Join(",", inboundIds)}]");

        var accountDto = new AccountDto
        {
            TelegramUserId = user.TelegramUserId,
            SelectedCountry = serverInfo?.Url,
            SelectedPeriod = $"{durationDays} Days",
            TotoalGB = displayTrafficGb.ToString(),
            ServerInfo = serverInfo,
            AccType = service.Key,
            IsColleague = user.IsColleague
        };

        return await ApiServicev3.CreateUserAccountAsync(
            accountDto,
            _configuration,
            new XuiV3CreateAccountOptions
            {
                OperationKey = operationKey,
                OperationStore = _creationOperations,
                ForegroundNetworkBudget = ApiServicev3.ResolveForegroundReadOverallBudget(_appConfig),
                PriceToman = priceToman,
                InboundIds = inboundIds,
                TrafficGb = displayTrafficGb,
                TrafficBytes = trafficBytes,
                DurationDays = durationDays,
                LimitIp = 0,
                Comment = BuildClientComment(
                    user,
                    resolved,
                    inboundIds,
                    serverInfo,
                    new XuiV3AccountMetadataOptions
                    {
                        IsTrial = true,
                        TrialKey = trialKey,
                        TrafficBytes = trafficBytes,
                        PriceTomanOverride = priceToman,
                        CreatedByTelegramUserId = user.TelegramUserId,
                        LastUpdatedByTelegramUserId = user.TelegramUserId,
                        LastAction = priceToman == 0 ? "trial-create" : "paid-trial-create",
                        SaveUserStatus = true
                    },
                    trafficBytes,
                    priceToman),
                SaveUserStatus = true
            },
            cancellationToken);
    }

    /// <summary>Resolves the next display counter without retaining a conversation context.</summary>
    /// <param name="user">Nullable detached profile; its positive Telegram id selects the current bot's state.</param>
    /// <param name="metadataOptions">Optional explicit counter, trial flag, and state-saving policy.</param>
    /// <returns>The explicit counter, next bot/user counter, or zero when state tracking is disabled.</returns>
    /// <remarks>The durable creation reservation, rather than this display counter, identifies retries.</remarks>
    private static async Task<int> ResolveAccountCounterAsync(CredUser user, XuiV3AccountMetadataOptions metadataOptions)
    {
        if (metadataOptions?.AccountCounter > 0)
            return metadataOptions.AccountCounter;

        if (metadataOptions == null ||
            metadataOptions.IsTrial ||
            !metadataOptions.SaveUserStatus ||
            user == null ||
            user.TelegramUserId <= 0)
        {
            return 0;
        }

        var userStateStore = UserStateStore.ForConfiguredDatabase();
        var flowUser = await userStateStore.GetUserStatus(user.TelegramUserId);
        return flowUser.AccountCounter + 1;
    }

    /// <summary>
    /// Builds the HTML-formatted Telegram delivery text for one XUI v3 account result.
    /// </summary>
    /// <param name="result">
    /// Account creation result returned by <see cref="ApiServicev3.CreateUserAccountAsync"/>. A null or unsuccessful
    /// result is accepted and produces a fixed safe failure message; raw panel responses must not be assigned to it.
    /// </param>
    /// <returns>
    /// HTML-formatted account details when creation succeeded, or a Persian failure message that contains no panel
    /// URL, root path, endpoint, response body, token, cookie, or request payload.
    /// </returns>
    /// <remarks>
    /// The successful output is intended for Telegram with HTML parse mode. Failure output is passed through
    /// <see cref="XuiV3UserSafeError"/> again as a boundary safeguard, even though creation results are expected to
    /// have been sanitized earlier.
    /// </remarks>
    /// <example>
    /// <code>
    /// var text = purchaseService.BuildCreatedAccountText(createdAccount);
    /// await bot.SendMessage(chatId, text, parseMode: ParseMode.Html, cancellationToken: cancellationToken);
    /// </code>
    /// </example>
    public string BuildCreatedAccountText(XuiV3AccountCreationResult result)
    {
        if (result == null || !result.Success)
        {
            return TariffPresenter.BuildCreatedAccountHtml(new CreatedAccountView(
                Success: false,
                SafeFailureMessage: XuiV3UserSafeError.ForAccountCreation(result?.Message),
                IsUnlimited: false,
                Email: null,
                TrafficBytes: 0,
                TrafficGb: 0,
                FormattedExpiry: string.Empty,
                SubLink: null));
        }

        return TariffPresenter.BuildCreatedAccountHtml(new CreatedAccountView(
            Success: true,
            SafeFailureMessage: null,
            IsUnlimited: IsUnlimitedAccount(result.Comment),
            Email: result.Email,
            TrafficBytes: result.TrafficBytes,
            TrafficGb: result.TrafficGb,
            FormattedExpiry: FormatExpiry(result.ExpiryTime),
            SubLink: result.SubLink));
    }

    private static string FormatExpiry(long expiryTime)
    {
        if (expiryTime < 0)
            return $"{Math.Max(1, (int)Math.Ceiling(Math.Abs(expiryTime) / (double)TimeSpan.FromDays(1).TotalMilliseconds))} روز بعد از اولین اتصال";

        if (expiryTime == 0)
            return "نامحدود";

        return DateTimeOffset
            .FromUnixTimeMilliseconds(expiryTime)
            .UtcDateTime
            .AddMinutes(210)
            .ConvertToHijriShamsi();
    }

    public static int NormalizeAccountCount(int accountCount)
    {
        if (accountCount <= 0)
            return 1;

        return Math.Min(accountCount, MaxBulkAccountCount);
    }

    /// <summary>Formats panel traffic for the shared purchase and renewal messages.</summary>
    /// <param name="trafficBytes">Traffic allowance in bytes, preferably the panel value.</param>
    /// <param name="fallbackTrafficGb">Optional positive plan allowance in binary gigabytes when the byte count is unavailable.</param>
    /// <returns>A localized size label or an unknown-size label when neither value is positive.</returns>
    /// <remarks>These rounded display values must not be used to decide quota, eligibility or price.</remarks>
    /// <example><code>var label = XuiV3PurchaseService.FormatTrafficSize(bytes, fallbackTrafficGb: 10);</code></example>
    public static string FormatTrafficSize(long trafficBytes, int fallbackTrafficGb = 0) =>
        TelegramHtml.FormatTrafficSize(trafficBytes, fallbackTrafficGb);

    private static bool IsUnlimitedAccount(string comment)
    {
        if (string.IsNullOrWhiteSpace(comment))
            return false;

        try
        {
            var metadata = JsonConvert.DeserializeObject<XuiV3ClientMetadata>(comment);
            return string.Equals(metadata?.ServiceKind, XuiV3ServiceKinds.Unlimited, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Resolves the enabled plan-catalog service that owns a service key without applying pricing, traffic, or
    /// duration policy.
    /// </summary>
    /// <param name="serviceKey">
    /// Configured service key from <c>xui-v3-service-plans.json</c>, for example <c>normal</c>. Comparison is
    /// case-insensitive. The value must come from a persisted order or an authenticated selection, never from raw
    /// Telegram message text.
    /// </param>
    /// <returns>
    /// The enabled <see cref="XuiV3ServiceDefinition" />. The instance is detached configuration data; it authorizes
    /// placement only and carries no price, traffic, or duration decision.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The key is unknown or the service is disabled. Callers must treat this as a terminal configuration error rather
    /// than provisioning against a guessed service.
    /// </exception>
    /// <remarks>
    /// This is the ONLY enabled-service lookup in the class: <see cref="ResolvePurchase" /> and
    /// <see cref="ResolveServiceInboundIds" /> both build on it, so there is no second equivalent catalog query that
    /// could drift out of sync. Resolving a service here proves only that the catalog entry exists and is switched on;
    /// it is not tenant authorization. Callers that need audience eligibility must additionally go through
    /// <see cref="ResolveTenantPurchase" />, which is what <see cref="ResolveTenantProvisionalPlacement" /> enforces.
    /// </remarks>
    internal XuiV3ServiceDefinition FindService(string serviceKey)
    {
        var service = GetEnabledServices().FirstOrDefault(s =>
            string.Equals(s.Key, serviceKey, StringComparison.OrdinalIgnoreCase));

        if (service == null)
            throw new InvalidOperationException($"Service '{serviceKey}' was not found or is disabled.");

        return service;
    }

    /// <summary>
    /// Gets the configured panel inbound placement for a service.
    /// </summary>
    /// <param name="service">
    /// Enabled service definition previously resolved from the plan catalog. A null value produces an empty list.
    /// </param>
    /// <returns>
    /// The distinct panel inbound ids the account must be attached to. The list can be empty when the plan file omits
    /// placement; the panel client is expected to reject that rather than the caller inventing an inbound.
    /// </returns>
    /// <remarks>
    /// Placement is configuration, not user input, so the result is safe to reuse across the normal and explicit-limit
    /// provisioning paths. This method performs no I/O and no pricing.
    /// </remarks>
    internal static List<int> ResolveServiceInboundIds(XuiV3ServiceDefinition service)
    {
        return service?.InboundIds?.Distinct().ToList() ?? new List<int>();
    }

    /// <summary>
    /// Authorizes provisional tenant courtesy-account placement for an <b>original</b> tenant order selection.
    /// </summary>
    /// <param name="originalSelection">
    /// The tenant order's own commercial intent rebuilt from persisted order fields,
    /// <see cref="Adminbot.Domain.TenantBotOrder.ServiceKey" /> with
    /// <see cref="Adminbot.Domain.TenantBotOrder.TrafficGb" />, <see cref="Adminbot.Domain.TenantBotOrder.DurationKey" />,
    /// and <see cref="Adminbot.Domain.TenantBotOrder.UnlimitedPlanKey" />. It must never be the synthetic 1 GB / 1 day
    /// selection used for the courtesy account.
    /// </param>
    /// <returns>
    /// The authorized service plus its configured panel inbound placement. The returned placement is the only input the
    /// explicit-limit provisioning path accepts, so provisional access cannot be created from a bare service key.
    /// </returns>
    /// <exception cref="ArgumentNullException">The selection is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The ordered service is unknown or disabled, the ordered traffic is below the configured service minimum, the
    /// ordered duration key is no longer enabled, or an ordered unlimited plan is hidden from tenant storefronts. Every
    /// one of these means the plan is no longer tenant-visible, so provisional access must not be granted.
    /// </exception>
    /// <remarks>
    /// This is the eligibility gate the provisional flow must clear BEFORE any panel create. It answers exactly one
    /// question - "is the customer's original order still sellable from this storefront right now?" - and nothing about
    /// price. Eligibility is checked with the public role because the provisional courtesy account is delivered to the
    /// customer, never priced or charged.
    ///
    /// The provisional 1 GB / 1 day limits deliberately do NOT flow through this method: they bypass commercial
    /// minimum-traffic and duration-key validation inside <see cref="CreateAccountWithExplicitLimitsAsync" />. Do not
    /// "simplify" either path into the other, or provisional delivery becomes impossible (the catalog rejects the
    /// provisional shape) or unauthorized (a disabled or hidden plan would still grant free access).
    ///
    /// This method performs no I/O, no pricing, and no mutation. It only reads the in-memory plan catalog.
    /// </remarks>
    /// <example>
    /// <code>
    /// var originalSelection = new XuiV3PurchaseSelection
    /// {
    ///     ServiceKey = order.ServiceKey,
    ///     TrafficGb = order.TrafficGb,
    ///     DurationKey = order.DurationKey,
    ///     UnlimitedPlanKey = order.UnlimitedPlanKey
    /// };
    ///
    /// // Throws when the ordered plan is no longer tenant-visible, which must abort provisional delivery.
    /// var placement = purchaseService.ResolveTenantProvisionalPlacement(originalSelection);
    /// </code>
    /// </example>
    internal XuiV3ProvisionalPlacement ResolveTenantProvisionalPlacement(XuiV3PurchaseSelection originalSelection)
    {
        if (originalSelection == null)
            throw new ArgumentNullException(nameof(originalSelection));

        // Eligibility only, using the original ordered plan. This throws for a disabled service, a traffic value below
        // the configured minimum, an unenabled duration key, or a tenant-hidden unlimited plan.
        var resolved = ResolveTenantPurchase(originalSelection, false);

        return new XuiV3ProvisionalPlacement
        {
            Service = resolved.Service,
            InboundIds = ResolveServiceInboundIds(resolved.Service)
        };
    }

    /// <summary>Serializes account metadata, retaining the recipient and originating storefront for free trials.</summary>
    /// <param name="user">Detached recipient profile; its Telegram id remains the account recipient.</param>
    /// <param name="resolved">Validated service and duration selection.</param>
    /// <param name="inboundIds">Selected XUI inbound ids, or null for an empty list.</param>
    /// <param name="serverInfo">Selected panel descriptor.</param>
    /// <param name="metadataOptions">Required creation metadata and trial flags.</param>
    /// <param name="trafficBytes">Actual account traffic limit in bytes.</param>
    /// <param name="priceToman">Account price in toman; zero for free trials.</param>
    /// <returns>Sensitive JSON account description for XUI storage, not operational logging.</returns>
    /// <remarks>Tenant trial ownership comes from the execution context. Serialization has no wallet or order effects.</remarks>
    private static string BuildClientComment(
        CredUser user,
        XuiV3ResolvedPurchase resolved,
        List<int> inboundIds,
        ServerInfo serverInfo,
        XuiV3AccountMetadataOptions metadataOptions,
        long trafficBytes,
        long priceToman)
    {
        var metadata = new XuiV3ClientMetadata
        {
            TelegramUserId = user.TelegramUserId,
            TenantBotId = metadataOptions.IsTrial && BotContextAccessor.CurrentBotType == BotInstanceTypes.Tenant
                ? BotContextAccessor.CurrentBotId : null,
            OwnerTelegramUserId = metadataOptions.IsTrial && BotContextAccessor.CurrentBotType == BotInstanceTypes.Tenant
                ? BotContextAccessor.CurrentBotOwnerTelegramUserId : null,
            UserRole = user.IsColleague ? "colleague" : "customer",
            ServiceKey = resolved.Service.Key,
            ServiceName = resolved.Service.DisplayName,
            ServiceKind = resolved.Service.Kind,
            PlanKey = metadataOptions.PlanKeyOverride ??
                (resolved.IsUnlimited ? resolved.UnlimitedPlan?.Key : resolved.Duration?.Key),
            PlanName = metadataOptions.PlanNameOverride ??
                (resolved.IsUnlimited ? resolved.UnlimitedPlan?.DisplayName : resolved.Duration?.DisplayName),
            TrafficGb = resolved.TrafficGb,
            TrafficBytes = trafficBytes,
            DurationDays = resolved.DurationDays,
            LimitIp = resolved.LimitIp,
            PriceToman = priceToman,
            UserComment = NormalizeOptionalUserComment(metadataOptions.UserComment),
            BulkOrderId = metadataOptions.BulkOrderId,
            BulkIndex = metadataOptions.BulkIndex,
            BulkTotal = metadataOptions.BulkTotal,
            IsTrial = metadataOptions.IsTrial,
            TrialKey = metadataOptions.TrialKey,
            AccountCounter = metadataOptions.AccountCounter,
            InboundIds = inboundIds ?? new List<int>(),
            MultiInbound = resolved.Service.MultiInbound,
            PanelUrl = serverInfo?.Url,
            CreatedByBotId = string.IsNullOrWhiteSpace(metadataOptions.CreatedByBotId) ? BotContextAccessor.CurrentBotId : metadataOptions.CreatedByBotId,
            LastUpdatedByBotId = string.IsNullOrWhiteSpace(metadataOptions.LastUpdatedByBotId) ? BotContextAccessor.CurrentBotId : metadataOptions.LastUpdatedByBotId,
            CreatedByTelegramUserId = metadataOptions.CreatedByTelegramUserId ?? user.TelegramUserId,
            LastUpdatedByTelegramUserId = metadataOptions.LastUpdatedByTelegramUserId ?? user.TelegramUserId,
            LastAction = string.IsNullOrWhiteSpace(metadataOptions.LastAction) ? "customer-create" : metadataOptions.LastAction
        };

        return JsonConvert.SerializeObject(metadata, Formatting.None);
    }

    /// <summary>
    /// Formats a validated lifetime multiplier for user-visible tariff text without locale-dependent separators.
    /// </summary>
    /// <param name="multiplier">Positive finite multiplier loaded from the global service catalog.</param>
    /// <returns>A culture-invariant value with up to four fractional digits, suitable for HTML encoding.</returns>
    /// <remarks>This helper performs presentation only and must not be used for financial arithmetic.</remarks>
    /// <example>
    /// <code>
    /// var label = XuiV3PurchaseService.FormatLifetimeMultiplier(1.2D);
    /// </code>
    /// </example>
    public static string FormatLifetimeMultiplier(double multiplier) =>
        TelegramHtml.FormatLifetimeMultiplier(multiplier);

    /// <summary>
    /// Builds the canonical persisted key for one validated custom duration.
    /// </summary>
    /// <param name="days">Requested duration in whole days. Callers validate the configured range separately.</param>
    /// <returns>A culture-invariant key in the form <c>days-N</c>.</returns>
    /// <remarks>The key contains no colon and is safe inside existing owned and tenant callback payloads.</remarks>
    private static string BuildCustomDurationKey(int days)
    {
        return CustomDurationKeyPrefix + days.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Parses a canonical custom-duration key without consulting the current service policy.
    /// </summary>
    /// <param name="durationKey">Persisted or callback key expected in the exact <c>days-N</c> format.</param>
    /// <param name="days">Parsed whole-day value when successful; otherwise zero.</param>
    /// <returns>
    /// <c>true</c> only for canonical values from one through <see cref="MaxCustomDurationDays" />; otherwise
    /// <c>false</c>.
    /// </returns>
    /// <remarks>
    /// Policy enablement and service-specific minimum/maximum checks remain the responsibility of
    /// <see cref="TryResolveDurationKey" />.
    /// </remarks>
    private static bool TryParseCanonicalCustomDurationKey(string durationKey, out int days)
    {
        days = 0;
        var key = durationKey?.Trim();
        if (string.IsNullOrWhiteSpace(key) ||
            !key.StartsWith(CustomDurationKeyPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var dayText = key.Substring(CustomDurationKeyPrefix.Length);
        if (!int.TryParse(
                dayText,
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out days) ||
            days < 1 ||
            days > MaxCustomDurationDays)
        {
            days = 0;
            return false;
        }

        if (!string.Equals(key, BuildCustomDurationKey(days), StringComparison.OrdinalIgnoreCase))
        {
            days = 0;
            return false;
        }

        return true;
    }

    /// <summary>
    /// Converts Latin, Persian, and Arabic-Indic decimal digits to ASCII while preserving every non-digit character.
    /// </summary>
    /// <param name="value">Raw Telegram text. Null and empty values return an empty string.</param>
    /// <returns>A same-shape string whose whole decimal digits use <c>0</c> through <c>9</c>.</returns>
    /// <remarks>
    /// Preserving signs, decimal separators, units, and letters lets the strict caller reject them instead of silently
    /// extracting a different positive number.
    /// </remarks>
    private static string NormalizeUnicodeDigits(string value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var builder = new System.Text.StringBuilder(value.Length);
        foreach (var character in value)
        {
            var normalizedCharacter = character switch
            {
                >= '\u06F0' and <= '\u06F9' => (char)('0' + character - '\u06F0'),
                >= '\u0660' and <= '\u0669' => (char)('0' + character - '\u0660'),
                _ => character
            };
            builder.Append(normalizedCharacter);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Validates metered pricing and opt-in unlimited tenant-price policies before catalog values can be charged.
    /// </summary>
    /// <param name="catalog">
    /// Detached global XUI v3 catalog loaded from JSON. Null collections are tolerated for legacy compatibility.
    /// </param>
    /// <remarks>
    /// Validation is intentionally global rather than role-specific: a negative colleague price must be rejected
    /// even when the current caller is a normal customer, because tenant base-cost calculation may use it later.
    /// The offline release preflight uses these same rules without persistence or external-service effects.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a metered financial or duration setting is invalid, or an enabled unlimited plan that fixes tenant
    /// sale price to its user rate omits a positive user or colleague price.
    /// </exception>
    /// <example>
    /// <code>
    /// ValidateCatalogPricingConfiguration(catalog);
    /// </code>
    /// </example>
    internal static void ValidateCatalogPricingConfiguration(XuiV3ServicePlanCatalog catalog)
    {
        foreach (var service in catalog?.Services ?? new List<XuiV3ServiceDefinition>())
        {
            if (service == null)
                continue;

            var customDuration = service.CustomDurationDays ?? new XuiV3CustomDurationDaysOptions();
            if (customDuration.MinimumDays < 1)
                throw new InvalidOperationException($"Service '{service.Key}' custom duration minimum must be at least one day.");
            if (customDuration.MaximumDays < customDuration.MinimumDays)
                throw new InvalidOperationException($"Service '{service.Key}' custom duration maximum cannot be less than its minimum.");
            if (customDuration.MaximumDays > MaxCustomDurationDays)
                throw new InvalidOperationException($"Service '{service.Key}' custom duration maximum cannot exceed {MaxCustomDurationDays} days.");
            if (customDuration.IsEnabled &&
                (!string.Equals(service.Kind, XuiV3ServiceKinds.Metered, StringComparison.OrdinalIgnoreCase) ||
                 !string.Equals(service.Key, NormalServiceKey, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("Custom duration input can be enabled only for the metered 'normal' service.");
            }

            if (service.IsUnlimited)
            {
                foreach (var plan in service.UnlimitedPlans ?? new List<XuiV3UnlimitedPlan>())
                {
                    if (plan?.IsEnabled != true || !plan.TenantUsesUserPrice)
                        continue;

                    if (plan.Price == null || plan.Price.User <= 0 || plan.Price.Colleague <= 0)
                    {
                        throw new InvalidOperationException(
                            $"Unlimited plan '{plan.Key}' in service '{service.Key}' requires positive user and colleague prices when tenantUsesUserPrice is enabled.");
                    }
                }

                continue;
            }

            if ((service.PricePerDay?.User ?? 0L) < 0 || (service.PricePerDay?.Colleague ?? 0L) < 0)
                throw new InvalidOperationException($"Service '{service.Key}' cannot have a negative daily price.");
            if (!double.IsFinite(service.LifetimePriceMultiplier) || service.LifetimePriceMultiplier <= 0D)
                throw new InvalidOperationException($"Service '{service.Key}' must have a positive finite lifetime multiplier.");

            foreach (var duration in service.DurationOptions ?? new List<XuiV3DurationOption>())
            {
                if (duration == null)
                    throw new InvalidOperationException($"Service '{service.Key}' contains an empty duration entry.");
                if (duration.Days < 0)
                    throw new InvalidOperationException($"Duration '{duration.Key}' in service '{service.Key}' cannot have negative days.");
                if (duration.Key?.StartsWith(CustomDurationKeyPrefix, StringComparison.OrdinalIgnoreCase) == true)
                    throw new InvalidOperationException($"Duration key '{duration.Key}' in service '{service.Key}' uses the reserved '{CustomDurationKeyPrefix}' prefix.");
            }
        }
    }

    private static string FormatInboundIds(IEnumerable<int> inboundIds)
    {
        return inboundIds == null ? "[]" : $"[{string.Join(",", inboundIds)}]";
    }
}

/// <summary>
/// Authorized service placement for a provisional tenant courtesy account.
/// </summary>
/// <remarks>
/// This type exists so provisional provisioning cannot be reached with a bare service key. The only producer is
/// <see cref="XuiV3PurchaseService.ResolveTenantProvisionalPlacement" />, which first revalidates the tenant order's
/// ORIGINAL selection through <see cref="XuiV3PurchaseService.ResolveTenantPurchase" />. A globally enabled catalog
/// entry on its own is therefore never sufficient authorization to hand out free provisional access.
///
/// The type carries placement only - service and panel inbound ids - and no price, quota, or duration, because the
/// provisional 1 GB / 1 day limits are policy constants owned by the caller and must not be derived from the catalog.
/// </remarks>
public sealed class XuiV3ProvisionalPlacement
{
    /// <summary>
    /// Gets or sets the enabled plan-catalog service that supplies the server/inbound placement and account metadata
    /// for the provisional client. Never <c>null</c> on a placement returned by the resolver.
    /// </summary>
    public XuiV3ServiceDefinition Service { get; set; }

    /// <summary>
    /// Gets or sets the configured panel inbound ids the provisional client must be attached to, taken from the same
    /// authoritative mapping the normal purchase path uses. The list can be empty when the plan file omits placement.
    /// </summary>
    public IReadOnlyList<int> InboundIds { get; set; }
}

public class XuiV3AccountMetadataOptions
{
    /// <summary>Optional internal receipt id required to authorize initial courtesy creation for its tenant order.</summary>
    public int? PendingTenantReceiptId { get; set; }

    /// <summary>Stable order/account creation key; repeated invocation can only recover the original client by GET.</summary>
    public string OperationKey { get; set; }
    /// <summary>
    /// Durable identity of the explicit business event that authorized this retry generation, when the key is a
    /// tenant retry attempt. Null for automatic first attempts. The value is restricted and never customer text.
    /// </summary>
    public string AuthorizedByKey { get; set; }
    public string UserComment { get; set; }
    public string BulkOrderId { get; set; }
    public int? BulkIndex { get; set; }
    public int? BulkTotal { get; set; }
    public bool IsTrial { get; set; }
    public string TrialKey { get; set; }
    public long TrafficBytes { get; set; }
    public long? PriceTomanOverride { get; set; }
    /// <summary>
    /// Optional plan key recorded in the panel comment when the account does not come from a catalog duration or
    /// unlimited plan, such as a provisional tenant card-to-card courtesy account. Null keeps the catalog plan key.
    /// </summary>
    /// <remarks>Restricted non-secret value written to the panel comment; it must never contain customer text.</remarks>
    public string PlanKeyOverride { get; set; }
    /// <summary>
    /// Optional human-readable plan name recorded in the panel comment alongside <see cref="PlanKeyOverride" />. Null
    /// keeps the catalog plan name.
    /// </summary>
    public string PlanNameOverride { get; set; }
    public long? CreatedByTelegramUserId { get; set; }
    public long? LastUpdatedByTelegramUserId { get; set; }
    public string CreatedByBotId { get; set; }
    public string LastUpdatedByBotId { get; set; }
    public string LastAction { get; set; }
    public int AccountCounter { get; set; }
    public bool SaveUserStatus { get; set; } = true;
}

public class XuiV3BulkCreateOptions
{
    public int AccountCount { get; set; } = 1;
    public string UserComment { get; set; }
    public string BulkOrderId { get; set; }
    public bool IsTrial { get; set; }
    public string TrialKey { get; set; }
    public long TrafficBytes { get; set; }
    public long? PriceTomanOverride { get; set; }
    public long? CreatedByTelegramUserId { get; set; }
    public long? LastUpdatedByTelegramUserId { get; set; }
    public string LastAction { get; set; }
    public int NextAccountCounter { get; set; }
    public bool SaveUserStatus { get; set; } = true;
    public int DelayBetweenCreatesMs { get; set; } = 350;
}

public class XuiV3BulkCreationResult
{
    public string BulkOrderId { get; set; }
    public int RequestedCount { get; set; }
    public int SuccessfulCount { get; set; }
    public long UnitPriceToman { get; set; }
    public long TotalRequestedPriceToman { get; set; }
    public long TotalSuccessfulPriceToman { get; set; }
    public string ServiceKey { get; set; }
    public string ServiceName { get; set; }
    public bool IsUnlimited { get; set; }
    public int TrafficGb { get; set; }
    public long TrafficBytes { get; set; }
    public int DurationDays { get; set; }
    public List<XuiV3AccountCreationResult> CreatedAccounts { get; set; } = new List<XuiV3AccountCreationResult>();
    public List<XuiV3BulkCreationFailure> Failures { get; set; } = new List<XuiV3BulkCreationFailure>();
    public bool Success => SuccessfulCount == RequestedCount && Failures.Count == 0;
}

/// <summary>
/// Describes one failed item in a bulk XUI v3 creation request without exposing panel infrastructure details.
/// </summary>
/// <remarks>
/// <see cref="Message"/> is a Telegram-safe fixed message. The original exception is written separately to the
/// private daily diagnostic log and must not be copied into this DTO.
/// </remarks>
public class XuiV3BulkCreationFailure
{
    /// <summary>One-based item index inside the bulk account request.</summary>
    public int Index { get; set; }

    /// <summary>Generated client email when it was known before the failure; otherwise <c>null</c>.</summary>
    public string Email { get; set; }

    /// <summary>Fixed sanitized failure text that is safe to display through Telegram.</summary>
    public string Message { get; set; }
}

/// <summary>
/// Builds and parses compact Telegram callback payloads for XUI v3 purchase, renewal, and account-management actions.
/// </summary>
/// <remarks>
/// Callback values are transport identifiers, never authorization. Handlers must revalidate bot context, Telegram
/// ownership, current plan configuration, and persisted state before reading private panel data or applying a side
/// effect. Management builders return unsigned routes for the shared menu to bind to a client and sender;
/// neither the routes nor their appended proof contain a raw SubId, UUID or protocol URL.
/// </remarks>
public static class XuiV3PurchaseCallbacks
{
    private const string Prefix = "x3";

    public static string BackToServices()
    {
        return $"{Prefix}:back";
    }

    public static string Cancel()
    {
        return $"{Prefix}:cancel";
    }

    public static string Home()
    {
        return $"{Prefix}:home";
    }

    public static string Service(string serviceKey)
    {
        return $"{Prefix}:svc:{serviceKey}";
    }

    public static string Traffic(string serviceKey, int trafficGb)
    {
        return $"{Prefix}:gb:{serviceKey}:{trafficGb}";
    }

    public static string Duration(string serviceKey, int trafficGb, string durationKey)
    {
        return $"{Prefix}:dur:{serviceKey}:{trafficGb}:{durationKey}";
    }

    public static string UnlimitedPlan(string serviceKey, string planKey)
    {
        return $"{Prefix}:upl:{serviceKey}:{planKey}";
    }

    /// <summary>
    /// Builds the owned-bot confirmation callback for one purchase selection.
    /// </summary>
    /// <param name="selection">
    /// Selected service and either an unlimited-plan key or metered traffic/duration. Metered duration may be a
    /// configured key or a canonical custom key such as <c>days-3</c>.
    /// </param>
    /// <returns>Compact callback data that can be parsed by <see cref="TryParse" />.</returns>
    /// <remarks>
    /// The callback is only transport state. Confirmation handlers must call the central resolver again before wallet,
    /// ledger, XUI, or website-wallet side effects because configuration can change after this callback is sent.
    /// </remarks>
    /// <example>
    /// <code>
    /// var callback = XuiV3PurchaseCallbacks.Confirm(selection);
    /// </code>
    /// </example>
    public static string Confirm(XuiV3PurchaseSelection selection)
    {
        if (!string.IsNullOrWhiteSpace(selection.UnlimitedPlanKey))
            return $"{Prefix}:ok:{selection.ServiceKey}:u:{selection.UnlimitedPlanKey}";

        return $"{Prefix}:ok:{selection.ServiceKey}:{selection.TrafficGb}:{selection.DurationKey}";
    }

    /// <summary>
    /// Builds callback data for confirming an XUI v3 purchase with the Gozargah website wallet.
    /// </summary>
    /// <param name="selection">
    /// Selected service, traffic, enabled preset or <c>days-N</c> duration, or unlimited plan.
    /// </param>
    /// <returns>
    /// Callback data that carries the same purchase selection as <see cref="Confirm"/> while marking the
    /// payment source as the Gozargah website wallet.
    /// </returns>
    public static string SiteWalletConfirm(XuiV3PurchaseSelection selection)
    {
        if (!string.IsNullOrWhiteSpace(selection.UnlimitedPlanKey))
            return $"{Prefix}:sitepay:{selection.ServiceKey}:u:{selection.UnlimitedPlanKey}";

        return $"{Prefix}:sitepay:{selection.ServiceKey}:{selection.TrafficGb}:{selection.DurationKey}";
    }

    public static string AccountCount(int count)
    {
        return $"{Prefix}:cnt:{Math.Max(1, Math.Min(count, XuiV3PurchaseService.MaxBulkAccountCount))}";
    }

    /// <summary>
    /// Builds an owned-account enable or disable callback that preserves the originating list page.
    /// </summary>
    /// <param name="clientId">
    /// Stable numeric XUI client identifier from the authenticated panel client list. Must be positive.
    /// </param>
    /// <param name="enable"><c>true</c> to enable the account; <c>false</c> to disable it.</param>
    /// <param name="page">
    /// Zero-based page of the owned-account list that should be restored after the panel operation.
    /// Negative values are normalized to zero.
    /// </param>
    /// <returns>Compact callback data containing only the operation, numeric client id, and UI page.</returns>
    /// <remarks>
    /// Bind this route before sending. Older messages without a page still parse for safe rejection, but
    /// management requires a valid signed selection and a fresh owner check before changing panel state.
    /// </remarks>
    /// <example>
    /// <code>
    /// var callback = XuiV3PurchaseCallbacks.AccountState(client.Id, enable: false, page: 2);
    /// </code>
    /// </example>
    public static string AccountState(int clientId, bool enable, int page = 0)
    {
        return $"{Prefix}:acct:{(enable ? "en" : "dis")}:{clientId}:{Math.Max(0, page)}";
    }

    /// <summary>
    /// Builds the read-only callback used to retrieve protocol configuration URLs for one owned account.
    /// </summary>
    /// <param name="clientId">
    /// Stable numeric XUI client identifier from the panel client list. Must be positive.
    /// </param>
    /// <returns>A short callback that contains the numeric client id and never contains SubId or proxy URLs.</returns>
    /// <remarks>
    /// Sign this route before delivery. The handler must reload the client and enforce ownership before requesting links from
    /// the panel. This callback intentionally carries no panel credential, subscription id, email, or configuration.
    /// </remarks>
    /// <example>
    /// <code>
    /// var callback = XuiV3PurchaseCallbacks.AccountConfigs(client.Id);
    /// </code>
    /// </example>
    public static string AccountConfigs(int clientId)
    {
        return $"{Prefix}:acfg:{clientId}";
    }

    public static string AccountList(int page)
    {
        return $"{Prefix}:alist:{Math.Max(0, page)}";
    }

    public static string AccountSearchStart()
    {
        return $"{Prefix}:asrch";
    }

    public static string AccountSearchList(int page)
    {
        return $"{Prefix}:asl:{Math.Max(0, page)}";
    }

    public static string AccountView(int clientId, int page)
    {
        return $"{Prefix}:aview:{clientId}:{Math.Max(0, page)}";
    }

    public static string AccountSearchView(int clientId, int page)
    {
        return $"{Prefix}:asv:{clientId}:{Math.Max(0, page)}";
    }

    public static string AccountRenew(int clientId, int page)
    {
        return $"{Prefix}:aren:{clientId}:{Math.Max(0, page)}";
    }

    public static string AccountSearchRenew(int clientId, int page)
    {
        return $"{Prefix}:asren:{clientId}:{Math.Max(0, page)}";
    }

    /// <summary>
    /// Builds the legacy <c>auren</c> callback for a non-owned account found by an exact saved renewal identifier.
    /// </summary>
    /// <param name="clientId">Positive numeric panel client id used only to route back to the saved search state.</param>
    /// <returns>A compact callback containing no email, SubId, UUID, password, or configuration URL.</returns>
    /// <remarks>
    /// Despite the historical method name, email, SubId/subscription URL, UUID, and supported configuration searches
    /// may use this callback. The handler must prove that the bot-scoped query still resolves to this client and must
    /// show the non-owner confirmation before plan selection.
    /// </remarks>
    public static string AccountUuidRenew(int clientId)
    {
        return $"{Prefix}:auren:{clientId}";
    }

    /// <summary>
    /// Builds the fixed callback that confirms the warning for a non-owned renewal target stored in bot-scoped state.
    /// </summary>
    /// <returns>A callback containing no client id, email, UUID, SubId, password, or configuration URL.</returns>
    /// <remarks>
    /// The receiving owned or tenant handler must require the exact renewal flow and
    /// <c>renew-confirm-external-target</c> step, then reload the saved email and UUID from the panel. The callback is
    /// routing data only and is never sufficient to select or renew an account by itself.
    /// </remarks>
    /// <example>
    /// <code>
    /// InlineKeyboardButton.WithCallbackData(
    ///     "ادامه تمدید همین اکانت",
    ///     XuiV3PurchaseCallbacks.ConfirmExternalRenewTarget());
    /// </code>
    /// </example>
    public static string ConfirmExternalRenewTarget()
    {
        return $"{Prefix}:rgo";
    }

    public static string AccountDeleteAsk(int clientId, int page)
    {
        return $"{Prefix}:adelask:{clientId}:{Math.Max(0, page)}";
    }

    public static string AccountSearchDeleteAsk(int clientId, int page)
    {
        return $"{Prefix}:asdelask:{clientId}:{Math.Max(0, page)}";
    }

    public static string AccountDeleteConfirm(int clientId, int page)
    {
        return $"{Prefix}:adel:{clientId}:{Math.Max(0, page)}";
    }

    public static string AccountSearchDeleteConfirm(int clientId, int page)
    {
        return $"{Prefix}:asdel:{clientId}:{Math.Max(0, page)}";
    }

    public static string AccountSearchState(int clientId, bool enable, int page)
    {
        return $"{Prefix}:asacct:{(enable ? "en" : "dis")}:{clientId}:{Math.Max(0, page)}";
    }

    public static string AccountChangeLink(int clientId, int page)
    {
        return $"{Prefix}:ach:{clientId}:{Math.Max(0, page)}";
    }

    public static string AccountSearchChangeLink(int clientId, int page)
    {
        return $"{Prefix}:asch:{clientId}:{Math.Max(0, page)}";
    }

    /// <summary>
    /// Builds callback data for the explicit final confirmation of one persisted link-change operation.
    /// </summary>
    /// <param name="operationKey">Random users.db operation key; it must not contain panel credentials.</param>
    /// <returns>Unsigned route for this saved operation. The menu must bind it to the current client before sending.</returns>
    /// <remarks>The persisted operation and the live identity must agree before the confirmation claim.</remarks>
    /// <example><code>var route = XuiV3PurchaseCallbacks.AccountChangeLinkConfirm(operation.OperationKey);</code></example>
    public static string AccountChangeLinkConfirm(string operationKey)
    {
        return $"{Prefix}:chok:{operationKey}";
    }

    /// <summary>
    /// Builds callback data that cancels a persisted link change before any panel mutation.
    /// </summary>
    /// <param name="operationKey">Random users.db operation key shown in the same bot confirmation message.</param>
    /// <returns>Compact callback data for the pre-mutation cancellation transition.</returns>
    public static string AccountChangeLinkCancel(string operationKey)
    {
        return $"{Prefix}:chcancel:{operationKey}";
    }

    /// <summary>
    /// Builds callback data that displays or requeues the same persisted link-change operation.
    /// </summary>
    /// <param name="operationKey">Random users.db operation key whose status should be refreshed.</param>
    /// <returns>Compact callback data that never generates a replacement identity.</returns>
    public static string AccountChangeLinkStatus(string operationKey)
    {
        return $"{Prefix}:chstatus:{operationKey}";
    }

    public static string AccountComment(int clientId, int page)
    {
        return $"{Prefix}:acom:{clientId}:{Math.Max(0, page)}";
    }

    public static string AccountSearchComment(int clientId, int page)
    {
        return $"{Prefix}:ascom:{clientId}:{Math.Max(0, page)}";
    }

    /// <summary>
    /// Parses compact XUI callback data into a typed routing object without executing any business operation.
    /// </summary>
    /// <param name="callbackData">Telegram callback data beginning with the XUI prefix.</param>
    /// <param name="callback">Parsed routing values, or <c>null</c> when the prefix/shape is invalid.</param>
    /// <returns><c>true</c> when the callback belongs to this router; otherwise <c>false</c>.</returns>
    /// <remarks>
    /// Link actions expose a random users.db key and, for confirmation, an opaque tag. They never carry panel
    /// URLs, UUIDs, credentials, or a newly generated identity and therefore cannot independently replay a mutation.
    /// Purchase callbacks may carry a <c>days-N</c> duration key, but parsing does not establish eligibility; callers
    /// must resolve it against the current custom-duration configuration before any financial or XUI operation.
    /// Management parsing extracts routing fields only. Verify the complete original data including its proof;
    /// legacy unsigned buttons may parse but must refresh the selection instead of authorizing an operation.
    /// The fixed <c>rgo</c> action contains no target identity and is valid only with matching bot-scoped renewal state.
    /// </remarks>
    public static bool TryParse(string callbackData, out XuiV3PurchaseCallback callback)
    {
        callback = null;

        if (string.IsNullOrWhiteSpace(callbackData))
            return false;

        var parts = callbackData.Split(':');
        if (parts.Length < 2 || parts[0] != Prefix)
            return false;

        callback = new XuiV3PurchaseCallback
        {
            Action = parts[1],
            ServiceKey = parts.Length > 2 ? parts[2] : null
        };

        if (callback.Action == "acct" && parts.Length >= 4)
        {
            callback.AccountOperation = parts[2];
            if (int.TryParse(parts[3], out var clientId))
                callback.ClientId = clientId;
            if (parts.Length >= 5 && int.TryParse(parts[4], out var page))
                callback.Page = page;
        }

        if (callback.Action == "acfg" && parts.Length >= 3)
        {
            if (int.TryParse(parts[2], out var clientId))
                callback.ClientId = clientId;
        }

        if (callback.Action == "alist" && parts.Length >= 3)
        {
            if (int.TryParse(parts[2], out var page))
                callback.Page = page;
        }

        if (callback.Action == "asl" && parts.Length >= 3)
        {
            if (int.TryParse(parts[2], out var page))
                callback.Page = page;
        }

        if ((callback.Action == "aview" ||
             callback.Action == "aren" ||
             callback.Action == "adelask" ||
             callback.Action == "adel" ||
             callback.Action == "ach" ||
             callback.Action == "acom") &&
            parts.Length >= 4)
        {
            if (int.TryParse(parts[2], out var clientId))
                callback.ClientId = clientId;
            if (int.TryParse(parts[3], out var page))
                callback.Page = page;
        }

        if ((callback.Action == "asv" ||
             callback.Action == "asren" ||
             callback.Action == "asdelask" ||
             callback.Action == "asdel" ||
             callback.Action == "asch" ||
             callback.Action == "ascom") &&
            parts.Length >= 4)
        {
            if (int.TryParse(parts[2], out var clientId))
                callback.ClientId = clientId;
            if (int.TryParse(parts[3], out var page))
                callback.Page = page;
        }

        if ((callback.Action == "chok" ||
             callback.Action == "chcancel" ||
             callback.Action == "chstatus") &&
            parts.Length >= 3)
        {
            callback.OperationKey = parts[2];
        }

        if (callback.Action == "auren" && parts.Length >= 3)
        {
            if (int.TryParse(parts[2], out var clientId))
                callback.ClientId = clientId;
        }

        if (callback.Action == "asacct" && parts.Length >= 5)
        {
            callback.AccountOperation = parts[2];
            if (int.TryParse(parts[3], out var clientId))
                callback.ClientId = clientId;
            if (int.TryParse(parts[4], out var page))
                callback.Page = page;
        }

        if (callback.Action == "gb" && parts.Length >= 4 && int.TryParse(parts[3], out var trafficGb))
            callback.TrafficGb = trafficGb;

        if (callback.Action == "cnt" && parts.Length >= 3 && int.TryParse(parts[2], out var accountCount))
            callback.AccountCount = accountCount;

        if (callback.Action == "dur" && parts.Length >= 5)
        {
            if (int.TryParse(parts[3], out var durationTrafficGb))
                callback.TrafficGb = durationTrafficGb;
            callback.DurationKey = parts[4];
        }

        if (callback.Action == "upl" && parts.Length >= 4)
            callback.UnlimitedPlanKey = parts[3];

        if ((callback.Action == "ok" || callback.Action == "sitepay") && parts.Length >= 5)
        {
            if (parts[3] == "u")
            {
                callback.UnlimitedPlanKey = parts[4];
            }
            else
            {
                if (int.TryParse(parts[3], out var confirmTrafficGb))
                    callback.TrafficGb = confirmTrafficGb;
                callback.DurationKey = parts[4];
            }
        }

        return true;
    }
}

/// <summary>
/// Parsed routing values for XUI purchase and account-management Telegram callbacks.
/// </summary>
/// <remarks>
/// This DTO contains identifiers only. Callers must still enforce bot context, Telegram ownership, state transitions,
/// and durable operation claims before calling XUI or changing financial state.
/// </remarks>
public class XuiV3PurchaseCallback
{
    /// <summary>Compact action name selected by the callback router.</summary>
    public string Action { get; set; }
    /// <summary>Configured XUI service-plan key, when the action belongs to purchase or renewal.</summary>
    public string ServiceKey { get; set; }
    /// <summary>Enable/disable account sub-action when applicable.</summary>
    public string AccountOperation { get; set; }
    /// <summary>Reusable panel-local client id for routing only. It cannot establish ownership or identity.</summary>
    public int? ClientId { get; set; }
    /// <summary>
    /// Zero-based source page. An absent page on an unsigned legacy action never authorizes a mutation.
    /// </summary>
    public int? Page { get; set; }
    /// <summary>Selected traffic in GB for metered purchase/renewal actions.</summary>
    public int? TrafficGb { get; set; }
    /// <summary>Requested account count for multi-account purchases.</summary>
    public int? AccountCount { get; set; }
    /// <summary>Configured duration option key or canonical custom key such as <c>days-3</c>.</summary>
    public string DurationKey { get; set; }
    /// <summary>Configured unlimited-plan key.</summary>
    public string UnlimitedPlanKey { get; set; }
    /// <summary>Random persisted link-change operation key carried by confirmation and recovery callbacks.</summary>
    public string OperationKey { get; set; }

    /// <summary>Creates the purchase selection represented by this callback.</summary>
    /// <returns>A detached selection with account count normalized to one.</returns>
    public XuiV3PurchaseSelection ToSelection()
    {
        return new XuiV3PurchaseSelection
        {
            ServiceKey = ServiceKey,
            TrafficGb = TrafficGb,
            DurationKey = DurationKey,
            UnlimitedPlanKey = UnlimitedPlanKey,
            AccountCount = 1
        };
    }
}
