using Adminbot.Domain;
using Adminbot.Services;
using Adminbot.Services.TelegramEndpoints;

/// <summary>Validates all enabled features without starting transports or opening payment stores.</summary>
/// <remarks>Part of the single application entry point. No assembly scanning or second host is required.</remarks>
public partial class Program
{
    /// <summary>Applies the same typed module and feature checks before startup, promotion, conversion and live reload.</summary>
    /// <param name="configuration">Complete private binder input for one host; never log values or raw exceptions.</param>
    /// <remarks>Exercises options only. No allocation of receivers, databases, payment clients or outbound requests.</remarks>
    /// <exception cref="InvalidOperationException">One or more required features are unsafe or incomplete.</exception>
    /// <example><code>Program.ValidateConfiguration(candidate);</code></example>
    internal static void ValidateConfiguration(IConfiguration configuration)
    {
        var appConfig = configuration.Get<AppConfig>() ?? new AppConfig();
        appConfig.DatabaseCleanup ??= new DatabaseCleanupOptions();
        appConfig.DatabaseCleanup.Validate();
        ReferralConfigurationValidator.ValidateConfigurationAndThrow(configuration);
        ValidateXuiV3LinkChangeConfiguration(appConfig);
        ValidateXuiV3VolumeReminderConfiguration(appConfig);
        ValidateOwnedColleagueTrialConfiguration(appConfig);
        ValidateTetraminatorConfiguration(appConfig);
        ValidateAtlasPayConfiguration(appConfig);
        ValidateTenantStorefrontConfiguration(appConfig);
        ValidateTenantOrderNotificationConfiguration(appConfig);
        // Cross-cutting fatal checks that no single feature validator owns: an explicitly enabled feature whose
        // required panel URL is missing or unusable, a structurally invalid panel URL, and two application databases
        // pointed at the same file. Telegram log destinations are deliberately NOT checked here: they are reported as
        // sanitized warnings after bot hydration so a logging misconfiguration can never stop the process from starting.
        ConfigurationPreflight.ValidateEnabledFeatures(appConfig);
        TelegramUpdateScheduler.ValidateConfiguration(appConfig);
        TenantStoreStore.ValidateConfiguration(appConfig);
        _ = (appConfig.TelegramEndpointRouting ?? new TelegramEndpointRoutingOptions()).ValidateAndSnapshot();
    }

    /// <summary>
    /// Validates the confirmation, lease, and recovery limits used by durable XUI v3 link changes.
    /// </summary>
    /// <param name="appConfig">
    /// Application configuration bound from <c>Data/configuration.json</c>. Values are expressed in minutes, seconds,
    /// or attempt counts as indicated by their property names and must be within the supported bounds.
    /// </param>
    /// <remarks>
    /// Validation runs before dependency injection and database migration. Older deployments may omit the newly
    /// introduced keys and then use the documented defaults declared on <see cref="AppConfig"/>. Explicit values
    /// outside the supported ranges still fail startup with a precise configuration error.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Thrown when any link-change safety value is outside its supported range.</exception>
    /// <example><code>ValidateXuiV3LinkChangeConfiguration(appConfig);</code></example>
    private static void ValidateXuiV3LinkChangeConfiguration(AppConfig appConfig)
    {
        ArgumentNullException.ThrowIfNull(appConfig);

        ValidateRange(nameof(appConfig.XuiV3LinkChangeConfirmationMinutes), appConfig.XuiV3LinkChangeConfirmationMinutes, 1, 60);
        ValidateRange(nameof(appConfig.XuiV3LinkChangeRecoveryPollSeconds), appConfig.XuiV3LinkChangeRecoveryPollSeconds, 5, 3600);
        ValidateRange(nameof(appConfig.XuiV3LinkChangeRecoveryMaxAttempts), appConfig.XuiV3LinkChangeRecoveryMaxAttempts, 1, 100);
        ValidateRange(nameof(appConfig.XuiV3LinkChangeRecoveryMaxDelaySeconds), appConfig.XuiV3LinkChangeRecoveryMaxDelaySeconds, 30, 86400);
        ValidateRange(nameof(appConfig.XuiV3LinkChangeLeaseSeconds), appConfig.XuiV3LinkChangeLeaseSeconds, 60, 1800);
    }

    /// <summary>
    /// Validates the configurable complete-list scan interval for XUI v3 volume-expiration reminders.
    /// </summary>
    /// <param name="appConfig">
    /// Startup configuration bound from <c>Data/configuration.json</c>. The interval is measured in whole minutes and
    /// is validated even when the module is disabled so a later enablement cannot activate an unsafe value.
    /// </param>
    /// <remarks>
    /// Values from 5 through 1440 allow responsive warnings without turning the panel clients endpoint into a
    /// high-frequency poll. Older configurations use the documented 30-minute model default and remain disabled until
    /// explicitly enabled.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Thrown before database migration and hosted-service startup when the interval is outside 5 through 1440.
    /// </exception>
    /// <example><code>ValidateXuiV3VolumeReminderConfiguration(appConfig);</code></example>
    private static void ValidateXuiV3VolumeReminderConfiguration(AppConfig appConfig)
    {
        ArgumentNullException.ThrowIfNull(appConfig);
        ValidateRange(
            nameof(appConfig.VolumeExpirationReminderIntervalMinutes),
            appConfig.VolumeExpirationReminderIntervalMinutes,
            5,
            1440);
        if (appConfig.XuiV3VolumeReminderStateRetentionDays <= 0)
        {
            throw new InvalidOperationException(
                $"Configuration value '{nameof(appConfig.XuiV3VolumeReminderStateRetentionDays)}' must be positive; actual value is {appConfig.XuiV3VolumeReminderStateRetentionDays}.");
        }
    }

    /// <summary>
    /// Validates Tetraminator settings before any bot can expose the live rial gateway.
    /// </summary>
    /// <param name="appConfig">
    /// Application configuration bound from <c>Data/configuration.json</c>. Disabled gateways may omit credentials;
    /// enabled gateways require a secret API key and absolute HTTP callback/API URLs.
    /// </param>
    /// <remarks>
    /// Existing invoices remain settleable after the switch is disabled, so runtime settlement code does not use
    /// <see cref="AppConfig.TetraminatorEnabled"/> as a paid-invoice guard.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Thrown when enabled gateway settings are missing or unsafe.</exception>
    /// <example><code>ValidateTetraminatorConfiguration(appConfig);</code></example>
    private static void ValidateTetraminatorConfiguration(AppConfig appConfig)
    {
        ArgumentNullException.ThrowIfNull(appConfig);
        ValidateRange(nameof(appConfig.TetraminatorRequestTimeoutSeconds), appConfig.TetraminatorRequestTimeoutSeconds, 5, 120);
        ValidateRange(nameof(appConfig.TetraminatorInquiryRetryCount), appConfig.TetraminatorInquiryRetryCount, 0, 5);
        if (appConfig.TetraminatorMinimumAmountToman < 50000)
            throw new InvalidOperationException("Configuration value 'TetraminatorMinimumAmountToman' cannot be below the provider minimum of 50000 toman.");

        if (!appConfig.TetraminatorEnabled)
            return;
        if (string.IsNullOrWhiteSpace(appConfig.TetraminatorApiKey))
            throw new InvalidOperationException("Tetraminator is enabled but 'tetraminatorApiKey' is missing.");
        if (!IsAbsoluteHttpUrl(appConfig.TetraminatorApiBaseUrl))
            throw new InvalidOperationException("Tetraminator is enabled but 'tetraminatorApiBaseUrl' is not an absolute HTTP/HTTPS URL.");
        if (!IsAbsoluteHttpUrl(appConfig.TetraminatorCallbackUrl))
            throw new InvalidOperationException("Tetraminator is enabled but 'tetraminatorCallbackUrl' is not an absolute HTTP/HTTPS URL.");
    }

    /// <summary>Validates AtlasPay credentials and the optional signed per-order callback before accepting invoices.</summary>
    /// <param name="appConfig">Startup configuration for the global gateway, including its HTTPS callback and merchant signing secret.</param>
    /// <remarks>Disabled gateways may retain incomplete settings; enabled gateways with a callback URL must have the matching registered secret. No registration call is made because the provider returns that secret only once.</remarks>
    /// <exception cref="ArgumentNullException">Configuration is missing.</exception>
    /// <exception cref="InvalidOperationException">Enabled provider settings are missing, unsafe, or cannot authenticate callbacks.</exception>
    /// <example><code>ValidateAtlasPayConfiguration(appConfig);</code></example>
    private static void ValidateAtlasPayConfiguration(AppConfig appConfig)
    {
        ArgumentNullException.ThrowIfNull(appConfig);
        ValidateRange(nameof(appConfig.AtlasPayRequestTimeoutSeconds), appConfig.AtlasPayRequestTimeoutSeconds, 1, 120);
        ValidateRange(nameof(appConfig.AtlasPayInquiryRetryCount), appConfig.AtlasPayInquiryRetryCount, 0, 10);
        ValidateRange(nameof(appConfig.AtlasPayReconciliationIntervalSeconds), appConfig.AtlasPayReconciliationIntervalSeconds, 10, 3600);
        ValidateRange(nameof(appConfig.AtlasPayReconciliationMaxAttempts), appConfig.AtlasPayReconciliationMaxAttempts, 1, 500);
        ValidateRange(nameof(appConfig.AtlasPayReconciliationBatchSize), appConfig.AtlasPayReconciliationBatchSize, 1, 500);
        // Customer check cooldown: 0 disables it, 3600 caps it at one provider request per hour per payment.
        ValidateRange(nameof(appConfig.AtlasPayManualCheckMinIntervalSeconds), appConfig.AtlasPayManualCheckMinIntervalSeconds, 0, 3600);
        if (!appConfig.AtlasPayEnabled) return;
        if (string.IsNullOrWhiteSpace(appConfig.AtlasPayApiKey))
            throw new InvalidOperationException("AtlasPay is enabled but 'atlasPayApiKey' is missing.");
        AtlasPay.ValidateBaseUrl(appConfig.AtlasPayBaseUrl);
        if (!string.IsNullOrWhiteSpace(appConfig.AtlasPayWebhookUrl))
        {
            AtlasPay.ValidateWebhookUrl(appConfig.AtlasPayWebhookUrl);
            if (string.IsNullOrWhiteSpace(appConfig.AtlasPayWebhookSecret))
                throw new InvalidOperationException("AtlasPay webhook URL is configured but 'atlasPayWebhookSecret' is missing.");
        }
    }

    /// <summary>Rejects a negative owned-colleague daily free-test allowance before receivers and migrations start.</summary>
    /// <param name="appConfig">Required startup options; a missing configuration key retains the default three tests.</param>
    /// <remarks>Zero is valid and keeps paid colleague tests available. No quota rows or production configuration are rewritten.</remarks>
    /// <exception cref="InvalidOperationException">The configured daily test-account count is negative.</exception>
    /// <example><code>ValidateOwnedColleagueTrialConfiguration(appConfig);</code></example>
    private static void ValidateOwnedColleagueTrialConfiguration(AppConfig appConfig)
    {
        ArgumentNullException.ThrowIfNull(appConfig);
        if (appConfig.ColleagueDailyFreeTrialLimit < 0)
            throw new InvalidOperationException("Configuration value 'colleagueDailyFreeTrialLimit' cannot be negative.");
    }

    /// <summary>
    /// Validates tenant storefront access settings before any bot can gate customer messages.
    /// </summary>
    /// <param name="appConfig">
    /// Application configuration bound from <c>Data/configuration.json</c>. The site-wallet threshold is measured in
    /// Iranian toman and is validated even when no storefront is configured so a later storefront cannot activate an
    /// unsafe value.
    /// </param>
    /// <remarks>
    /// A negative threshold would make the website-based storefront debt gate pass for every wallet balance and is
    /// therefore rejected rather than silently clamped to zero. Older configurations that omit the key keep the
    /// documented default declared on <see cref="AppConfig.TenantMinimumSiteWalletToman"/>.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Thrown before database migration and hosted-service startup when the configured threshold is below zero.
    /// </exception>
    /// <example><code>ValidateTenantStorefrontConfiguration(appConfig);</code></example>
    private static void ValidateTenantStorefrontConfiguration(AppConfig appConfig)
    {
        ArgumentNullException.ThrowIfNull(appConfig);
        if (appConfig.TenantMinimumSiteWalletToman < 0)
            throw new InvalidOperationException("Configuration value 'tenantMinimumSiteWalletToman' cannot be negative.");
        if (appConfig.TenantUnderfundedCustomerAttemptNotificationCooldownMinutes <= 0)
            throw new InvalidOperationException("Configuration value 'tenantUnderfundedCustomerAttemptNotificationCooldownMinutes' must be positive.");
        if (appConfig.TenantStorefrontFundingAlertRetentionDays <= 0)
        {
            throw new InvalidOperationException(
                $"Configuration value '{nameof(appConfig.TenantStorefrontFundingAlertRetentionDays)}' must be positive; actual value is {appConfig.TenantStorefrontFundingAlertRetentionDays}.");
        }
        if (appConfig.TenantStorefrontFundingMonitorEnabled && appConfig.TenantStorefrontFundingMonitorIntervalMinutes <= 0)
        {
            throw new InvalidOperationException(
                $"Configuration value '{nameof(appConfig.TenantStorefrontFundingMonitorIntervalMinutes)}' must be positive; actual value is {appConfig.TenantStorefrontFundingMonitorIntervalMinutes}.");
        }
    }

    /// <summary>
    /// Validates tenant notification outbox retention before the delivery worker can delete delivered rows.
    /// </summary>
    /// <param name="appConfig">
    /// Application configuration bound from <c>Data/configuration.json</c>. A missing key keeps the documented
    /// 30-day default declared on <see cref="AppConfig.TenantOrderNotificationRetentionDays"/>.
    /// </param>
    /// <remarks>
    /// A non-positive retention would make the worker either delete delivered history immediately or disable the
    /// bounded cleanup silently; both are rejected at startup instead.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Thrown before database migration and hosted-service startup when the retention is not positive.
    /// </exception>
    /// <example><code>ValidateTenantOrderNotificationConfiguration(appConfig);</code></example>
    private static void ValidateTenantOrderNotificationConfiguration(AppConfig appConfig)
    {
        ArgumentNullException.ThrowIfNull(appConfig);
        if (appConfig.TenantOrderNotificationRetentionDays <= 0)
        {
            throw new InvalidOperationException(
                $"Configuration value '{nameof(appConfig.TenantOrderNotificationRetentionDays)}' must be positive; actual value is {appConfig.TenantOrderNotificationRetentionDays}.");
        }
    }

    /// <summary>
    /// Checks whether a configured provider endpoint is an absolute HTTP or HTTPS URL.
    /// </summary>
    /// <param name="value">Raw configuration URL; null and relative values are invalid.</param>
    /// <returns><c>true</c> for absolute HTTP/HTTPS URLs; otherwise <c>false</c>.</returns>
    /// <remarks>Syntax check only; no DNS or remote probe is performed.</remarks>
    /// <example><code>IsAbsoluteHttpUrl("https://merchant.example/callback")</code></example>
    private static bool IsAbsoluteHttpUrl(string value)
        => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
           (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    /// <summary>
    /// Rejects one integer configuration value outside an inclusive safety range.
    /// </summary>
    /// <param name="name">Configuration property name shown in the startup error.</param>
    /// <param name="value">Configured integer value.</param>
    /// <param name="minimum">Smallest accepted inclusive value.</param>
    /// <param name="maximum">Largest accepted inclusive value.</param>
    /// <exception cref="InvalidOperationException">Thrown when <paramref name="value"/> is outside the range.</exception>
    /// <remarks>Both bounds are inclusive; throw during startup rather than silently clamp a value.</remarks>
    /// <example><code>ValidateRange("VolumeExpirationReminderIntervalMinutes", interval, 5, 1440);</code></example>
    private static void ValidateRange(string name, int value, int minimum, int maximum)
    {
        if (value < minimum || value > maximum)
        {
            throw new InvalidOperationException(
                $"Configuration value '{name}' must be between {minimum} and {maximum}; actual value is {value}.");
        }
    }
}
