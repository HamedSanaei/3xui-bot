using Adminbot.Application.Payments;
using Adminbot.Application.Renewals;
using Adminbot.Services.Renewals;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Telegram.Bot;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Adminbot.Services;
using Adminbot.Services.AppleMobileConfig;
using Adminbot.Domain.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Builder;
using Adminbot.Application.ClientDownloads;
using Adminbot.Domain;
using Adminbot.Domain.TelegramUi;
using Adminbot.Telegram.Ui;
using Adminbot.Services.Telemetry;
using Adminbot.Services.TelegramEndpoints;
using Microsoft.Extensions.Logging.Abstractions;

/// <summary>Composes process, bot and request lifetimes for the single serving host.</summary>
/// <remarks>Part of the single application entry point. No assembly scanning or second host is required.</remarks>
public partial class Program
{
    /// <summary>Registers the production service graph without starting receivers or opening deployed databases.</summary>
    /// <param name="services">Required application service collection.</param>
    /// <param name="configuration">Runtime configuration; private values must never be written to logs or test output.</param>
    /// <param name="appConfig">Validated application options with resolved absolute database paths.</param>
    /// <param name="contentRootPath">Absolute host root for isolated settings readers and logging outbox paths.</param>
    /// <remarks>Singletons never capture scoped database contexts. Legacy coordinated handler graphs are scoped to one execution; state and wallet stores own shorter contexts.
    /// Broadcast cursors and daily reminder receipts resolve a new users.db context per barrier, independent of Telegram I/O.
    /// Owner handlers share the bounded token-probe cache but retain isolated tenant selections.
    /// The immutable product catalog and notice handler are shared, but receipt claims use bot plus sender.
    /// Release readiness observes the existing scheduler and receiver generations; it never starts another poller.
    /// Global administrator toggles persist only in the module owning the key, using the layout pinned to the startup root.
    /// Backup channels resolve global configuration before the default-owned channel. Only SQLite permits a persisted
    /// fallback route. PostgreSQL shares the private administrative schedule with the single dispatch worker.
    /// The colleague trial store shares a global per-user Tehran-day allowance across owned bots, without retaining a context.
    /// The single IServiceSalesAvailability snapshot governs customer sale/renewal admission in every owned and tenant bot.
    /// TrialAccountLoggingSettings is shared by the super-admin UI and Telegram logger provider; it has no logger dependency
    /// and suppresses only new trial channel audits, retaining local diagnostics and financial backup intents.
    /// TenantRejectedCourtesyWorker resumes exact-client cleanup after a durable receipt rejection without settling payments.
    /// PhoneVerificationSettings shares one persisted phone requirement across owned sales bots. Tenant flows retain their existing checks.
    /// TenantWeeklyUsageReportHostedService batches storefront-only analytics after Friday midnight Tehran and
    /// delivers owner charts exclusively through scoped Sales Assistant services, independently of the global report flag.
    /// PublicChannelPostManager is one shared singleton/hosted instance; it owns process-local preview/publication
    /// jobs without retaining scoped handlers, database contexts or foreground clients.
    /// Latency telemetry owns one bounded JSONL writer and is registered before intake so it stops after receivers, inbox drain
    /// and workers. Its directory is adjacent to the resolved users.db in persistent Data, never the shell working directory.
    /// EF interceptors measure commands and transactions without SQL values; telemetry adds no database model or migration.
    /// A shared order journal and scoped execution/funding adapters reuse the existing users and credentials stores;
    /// no second receiver, wallet writer or order processor is started.
    /// An explicitly registered server binding selects the same PostgreSQL database for all three stores.
    /// Endpoint routing adds separate identity-bound state/history/operator-alert tables, shares the
    /// pooled transport and existing lifecycle gate, and hydrates committed routes before hosted work starts.</remarks>
    /// <example><code>RegisterApplicationServices(services, configuration, validatedOptions, contentRootPath);</code></example>
    public static void RegisterApplicationServices(IServiceCollection services, IConfiguration configuration, AppConfig appConfig, string contentRootPath)
    {
        var telegramOutboxDatabasePath = Path.Combine(contentRootPath, "Data", "telegram-log-outbox.db");
        var source = (configuration as IConfigurationRoot)?.Providers.OfType<RuntimeConfigurationProvider>().SingleOrDefault()?.Source
            ?? new ApplicationConfigurationSource(contentRootPath);
        services.AddSingleton(source);
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton(appConfig);
        services.AddSingleton((appConfig.TelegramEndpointRouting ?? new TelegramEndpointRoutingOptions()).ValidateAndSnapshot());
        var usersPath = string.IsNullOrWhiteSpace(appConfig.UserDatabasePath) ? "Data/users.db" : appConfig.UserDatabasePath;
        var persistentDataDirectory = Path.GetDirectoryName(Path.GetFullPath(usersPath, contentRootPath));
        services.AddSingleton(sp => new LatencyTelemetryService(appConfig.LatencyTelemetry, persistentDataDirectory,
            NullLogger<LatencyTelemetryService>.Instance));
        services.AddHostedService(sp => sp.GetRequiredService<LatencyTelemetryService>());
        services.AddSingleton(sp => new UpdateTelemetryTracker(sp.GetRequiredService<LatencyTelemetryService>(),
            appConfig.TelegramUpdateQueueCapacity));
        services.AddSingleton<LatencySqliteCommandInterceptor>();
        services.AddSingleton<LatencySqliteTransactionInterceptor>();
        services.AddSingleton<IPaymentGatewayAvailability>(sp =>
            new PaymentGatewayAvailabilityService(
                appConfig,
                source.EditorPath(nameof(AppConfig.HooshPayEnabled)),
                sp.GetRequiredService<ILogger<PaymentGatewayAvailabilityService>>()));
        // The latest-client-download switch is a global singleton reading the same byte-preserving configuration file, so
        // an administrator toggle changes the live snapshot without an application restart.
        services.AddSingleton<IClientDownloadAvailability>(sp =>
            new ClientDownloadAvailabilityService(
                appConfig,
                source.EditorPath(ClientDownloadAvailabilityService.ConfigurationPropertyName),
                sp.GetRequiredService<ILogger<ClientDownloadAvailabilityService>>()));
        // No logger dependency: the Telegram logger provider itself consumes this global preference.
        services.AddSingleton(new TrialAccountLoggingSettings(
            appConfig, source.EditorPath(TrialAccountLoggingSettings.ConfigurationPropertyName)));
        services.AddSingleton(new PhoneVerificationSettings(
            appConfig, source.EditorPath(PhoneVerificationSettings.ConfigurationPropertyName)));
        // One persisted permission snapshot governs unpaid sale/renewal admission across every owned and tenant bot.
        services.AddSingleton<IServiceSalesAvailability>(sp =>
            new ServiceSalesAvailabilityService(
                appConfig,
                source.EditorPath(nameof(AppConfig.NormalSaleEnabled)),
                sp.GetRequiredService<ILogger<ServiceSalesAvailabilityService>>()));
        // One shared release resolver for owned and tenant bots, so the asset-selection rules cannot diverge between them.
        services.AddSingleton<IClientReleaseService>(sp =>
            new ClientReleaseService(sp.GetRequiredService<ILogger<ClientReleaseService>>()));
        // Apple APN profile generation is fully local and stateless. The scoped Telegram flow stores only transient
        // bot/user conversation state through the existing UserStateStore and never persists generated profile bytes.
        services.AddSingleton<IAppleMobileConfigGenerator, AppleMobileConfigGenerator>();
        services.AddScoped<AppleMobileConfigTelegramFlow>();
        // HTTP adapters receive one request scope each. Provider workers and wallet receipts remain shared.
        services.AddScoped<IPaymentCallback<TetraminatorTrigger>>(sp => new TetraminatorCallback(
            sp.GetRequiredService<UserDbContextFactory>(),
            sp.GetRequiredService<Tetraminator>(),
            sp.GetRequiredService<TetraminatorSettlementService>(),
            sp.GetRequiredService<ITenantGatewayOrderFulfiller>(),
            sp.GetRequiredService<ILogger<TetraminatorCallback>>()));
        services.AddScoped<IPaymentCallback<UniquePayTrigger>>(sp => new UniquePayCallback(
            sp.GetRequiredService<UserDbContextFactory>(),
            sp.GetRequiredService<UniquePayReconciliationHostedService>(),
            sp.GetRequiredService<ILogger<UniquePayCallback>>()));
        services.AddScoped<IPaymentCallback<AtlasPayEvidence>>(sp => new AtlasPayCallback(
            sp.GetRequiredService<UserDbContextFactory>(),
            sp.GetRequiredService<IConfiguration>(),
            sp.GetRequiredService<AtlasPayReconciliationHostedService>(),
            sp.GetRequiredService<ILogger<AtlasPayCallback>>()));
        services.AddScoped<IPaymentCallback<NowPaymentsEvidence>>(sp => new NowPaymentsCallback(
            sp.GetRequiredService<UserDbContextFactory>(),
            sp.GetRequiredService<IConfiguration>(),
            sp.GetRequiredService<NowPaymentsSettlementService>(),
            sp.GetRequiredService<ITenantGatewayOrderFulfiller>(),
            sp.GetRequiredService<ILogger<NowPaymentsCallback>>()));
        services.AddScoped<IPaymentCallback<HooshPayEvidence>>(sp => new HooshPayCallback(
            sp.GetRequiredService<UserDbContextFactory>(),
            sp.GetRequiredService<IConfiguration>(),
            sp.GetRequiredService<HooshPaySettlementService>(),
            sp.GetRequiredService<ITenantGatewayOrderFulfiller>(),
            sp.GetRequiredService<ILogger<HooshPayCallback>>()));

        services.AddSingleton<NowPayments>();
        services.AddScoped<NowPaymentsSettlementService>();
        services.AddSingleton<HooshPay>();
        services.AddScoped<HooshPaySettlementService>();
        services.AddSingleton<Tetraminator>();
        services.AddScoped<TetraminatorSettlementService>();
        services.AddSingleton<UniquePay>();
        services.AddScoped<UniquePaySettlementService>();
        services.AddSingleton<AtlasPay>();
        services.AddScoped<AtlasPaySettlementService>();
        services.AddSingleton<BotContextAccessor>();
        services.AddSingleton<BotRegistry>();
        services.AddSingleton<TelegramEndpointRuntimeGate>();
        services.AddSingleton<BotClientProvider>();
        services.AddSingleton<TelegramEndpointStore>();
        services.AddSingleton<ITelegramEndpointStateStore>(sp => sp.GetRequiredService<TelegramEndpointStore>());
        services.AddSingleton<TelegramEndpointCoordinator>();
        services.AddSingleton<ITelegramEndpointAdministration>(sp => sp.GetRequiredService<TelegramEndpointCoordinator>());
        services.AddSingleton<TelegramEndpointAdminService>();
        // Owner-panel getMe uses its own short budget and bounded singleton cache across sequential handler scopes.
        // Token registration reuses only the injectable transport, retaining the existing startup-sized budget.
        services.AddSingleton<ITelegramTokenProbe, TelegramTokenProbe>();
        services.AddSingleton<TenantOwnerTokenProbeCache>();
        // Telegram premium-UI infrastructure. The emoji catalog is loaded and validated ONCE here, during service
        // registration, so a missing or malformed release asset fails application startup instead of rendering a
        // half-configured UI later. The remaining registrations are immutable or thread-safe stateless services; none of
        // them changes existing menus, and none of them is used by any customer flow in this phase.
        services.AddSingleton<ITelegramUiEmojiCatalog>(TelegramUiEmojiCatalogLoader.LoadFromDefaultAsset());
        services.AddSingleton<TelegramUiButtonFactory>();
        services.AddSingleton<ITelegramPremiumUiRuntimeState, TelegramPremiumUiRuntimeState>();
        services.AddSingleton<ITelegramUiModeResolver, TelegramUiModeResolver>();
        services.AddSingleton<ITelegramPremiumUiTransportResolver, TelegramPremiumUiTransportResolver>();
        services.AddSingleton<ITelegramPremiumUiCapabilityProbe, TelegramPremiumUiCapabilityProbe>();
        services.AddSingleton<TelegramPremiumUiFallbackExecutor>();
        // The outbox dispatcher resolves each bot client by internal BotId at delivery time, so no Telegram client
        // object ever has to survive a restart. The options carry the runtime database paths used by payment backups.
        services.AddSingleton<TelegramLogDispatcher>(sp =>
        {
            var clientProvider = sp.GetRequiredService<BotClientProvider>();
            return new TelegramLogDispatcher(
                botId => new TelegramBotLogSender(clientProvider.GetClient(botId)),
                TelegramLogDispatcherOptions.CreateDefault(
                    telegramOutboxDatabasePath,
                    appConfig.UserDatabasePath,
                    appConfig.CredentialsDatabasePath) with
                {
                    ServerStorage = sp.GetService<Adminbot.Hosting.PostgreSqlHostStorage>(),
                    Schedule = sp.GetService<PostgreSqlBackupSchedule>(),
                    BackupBotId = sp.GetRequiredService<BotRegistry>().DefaultBot?.Id,
                    // Both candidates are validated before precedence is applied. The first payment row captures the
                    // persisted fallback destination, so a malformed or zero-sentinel value must never win over a valid
                    // one, and the historical "0" sentinel must never be stored as a real Telegram destination.
                    BackupChannelId = TelegramLogDispatcherOptions.SelectDestination(
                        TelegramDestination.Sanitize(configuration["backupChannel"]),
                        TelegramDestination.Sanitize(sp.GetRequiredService<BotRegistry>().DefaultBot?.BackupChannel))
                });
        });
        services.AddSingleton<BotRuntimeStatusStore>();
        services.AddSingleton<XuiV3PurchaseService>();
        services.AddSingleton<XuiV3PurchaseSessionStore>();
        services.AddSingleton(_ => BotVersionFlow.Load());
        services.AddSingleton<ReleaseNoticeStore>();
        services.AddSingleton<BotVersionFlow>();
        services.AddSingleton<UserActivityLogService>();
        services.AddSingleton<UsageAnalyticsService>();
        services.AddSingleton<UsageReportChartRenderer>();
        services.AddSingleton<UsageReportDispatchStore>();
        services.AddSingleton<XuiV3VolumeReminderStateStore>();
        services.AddSingleton<XuiV3RenewalOperationStore>();
        // Owned callbacks and isolated workers use the same durable receipt and ledger path.
        services.AddScoped<IRenewalFunding, OwnedRenewalFunding>();
        services.AddScoped<SettleOwnedRenewal>();
        services.AddScoped<OwnedRenewalRecovery>();
        // One shared router to the existing owned/tenant exactly-once settlement implementation. Background recovery and
        // administrator manual-review confirmation both go through it, so an operator-confirmed renewal can never debit
        // through a second financial path. It is a singleton because it holds no state beyond the registry snapshot and
        // creates its own scope per settlement.
        services.AddSingleton<XuiV3RenewalAppliedSettlementRouter>();
        // Durable manual-review resolution workflow for operations that bounded automatic reconciliation could not decide.
        // Registered as a singleton so the administrator UI and the background notification sweep share one instance and
        // one set of conditional-transition rules.
        services.AddSingleton<XuiV3RenewalManualReviewService>();
        services.AddScoped<XuiV3RenewalManualReviewAdminService>();
        // Immutable, non-configurable budgets for UX-only Telegram interactions: callback acknowledgement (2s)
        // and the single overall mandatory-join membership budget (5s). Registered as a shared immutable
        // instance so bounded-timeout behaviour cannot be raised by deployment configuration or raced by tests.
        services.AddSingleton(TelegramInteractionTimeouts.Production);
        // One immutable interactive Telegram delivery budget for every scheduled update execution. The bounded client
        // view is created per update, so receivers, long polling, and durable workers keep the unbounded transport.
        services.AddSingleton(TelegramForegroundDeliveryPolicy.Production);
        // One shared, positive-only membership cache for the mandatory-join gate. Owned bots and tenant storefront
        // bots resolve the same singleton, so a customer who already passed the join check is not probed again on every
        // message and callback. Only successful evaluations are stored, and the entry is keyed by the exact bot,
        // customer, and channel set, so the gate keeps failing closed for non-members and configuration changes
        // invalidate previous entries naturally.
        services.AddSingleton<ITelegramMandatoryJoinMembershipCache, TelegramMandatoryJoinMembershipCache>();
        services.AddSingleton<WalletLedgerService>();
        services.AddSingleton<TenantWalletOwnerTopUpMirrorService>();
        services.AddHostedService<WalletOperationReconciliationService>();
        services.AddSingleton<IReferralNotificationSender, ReferralNotificationSender>();
        services.AddSingleton<ReferralService>();
        services.AddSingleton<GozargahSiteApiClient>();
        services.AddScoped<GozargahSiteSyncService>();
        services.AddScoped<OwnedBotNotificationService>();
        services.AddScoped<SalesAssistantService>();
        services.AddScoped<TenantOwnerNotificationTransportResolver>();
        services.AddScoped<TenantOrderNotificationDeliveryService>();
        services.AddScoped<TenantBotService>();
        services.AddScoped<ITenantRenewalSettlement>(sp => sp.GetRequiredService<TenantBotService>());
        services.AddScoped<ITenantGatewayOrderFulfiller>(sp => sp.GetRequiredService<TenantBotService>());
        services.AddSingleton<TenantDiscountService>();
        services.AddSingleton<TenantCustomerWalletPolicy>();
        services.AddScoped<TenantCustomerWalletFunding>();
        services.AddScoped<WalletChargeApplicationService>();
        services.AddHostedService<TenantCustomerWalletRecoveryWorker>();
        services.AddHostedService<TenantDiscountReservationWorker>();
        services.AddSingleton<TenantStoreStore>();
        services.AddScoped<TenantAccessService>();
        services.AddScoped<TenantStorefrontFundingAlertService>();
        services.AddScoped<TenantStorefrontFundingAlertDeliveryService>();
        services.AddScoped<TenantProvisioningAttemptCoordinator>();
        // Tenant card-to-card provisional delivery. The switch itself defaults to off, so these registrations are inert in
        // production until an operator sets tenantCardProvisionalDeliveryEnabled. Creation shares the same durable
        // exactly-once creation-operation store the normal purchase path uses, so a provisional client can never be POSTed
        // twice; finalization and revocation share one forward-only saga table.
        services.AddSingleton<XuiV3CreationOperationStore>();
        services.AddSingleton<Adminbot.Services.Orders.OwnedPurchaseJournal>();
        services.AddScoped<Adminbot.Services.Orders.OwnedPurchaseExecution>();
        services.AddScoped<Adminbot.Application.Orders.IPurchaseFunding, Adminbot.Services.Orders.OwnedPurchaseFunding>();
        services.AddScoped<Adminbot.Application.Orders.IPurchaseProjection, Adminbot.Services.Orders.OwnedPurchaseProjection>();
        services.AddScoped<Adminbot.Application.Orders.SettleOwnedPurchase>();
        services.AddSingleton<ColleagueTrialQuotaStore>();
        services.AddScoped<TenantCardProvisionalOperationStore>();
        services.AddScoped<TenantCardProvisionalProvisioningService>();
        services.AddScoped<TenantCardProvisionalFinalizationService>();
        services.AddScoped<TenantCardProvisionalRevocationService>();
        services.AddScoped<TenantCardProvisionalManualReviewService>();
        services.AddScoped<TenantCardProvisionalManualReviewAdminService>();
        services.AddSingleton<XuiV3LinkChangeOperationStore>();
        services.AddScoped<XuiV3BotFlowService>();
        services.AddScoped<XuiV3AdminFlowService>();
        services.AddSingleton(sp => new Adminbot.Persistence.Background.DailyReminderJournal(
            sp.GetRequiredService<UserDbContextFactory>().CreateDbContext));
        services.AddHostedService<XuiV3AccountExpiryReminderService>();
        services.AddHostedService<XuiV3VolumeExpirationReminderService>();
        services.AddHostedService<XuiV3LinkChangeRecoveryService>();
        services.AddHostedService<XuiV3RenewalRecoveryService>();
        services.AddHostedService<GozargahSiteSyncRetryService>();
        services.AddHostedService<ReferralReconciliationHostedService>();
        services.AddHostedService<WeeklyUsageReportHostedService>();
        services.AddHostedService<TenantWeeklyUsageReportHostedService>();
        // Delivery-only workers read users.db outboxes and Telegram; they cannot repeat settlement or XUI mutations.
        services.AddHostedService<PaymentSettlementNotificationWorker>();
        services.AddHostedService<TenantManualReceiptNotificationWorker>();
        services.AddHostedService<TenantRejectedCourtesyWorker>();
        services.AddHostedService<TenantOrderNotificationWorker>();
        services.AddHostedService<TenantStorefrontFundingAlertWorker>();
        services.AddHostedService<TenantStorefrontFundingMonitorHostedService>();
        services.AddSingleton<UniquePayReconciliationHostedService>();
        services.AddHostedService(sp => sp.GetRequiredService<UniquePayReconciliationHostedService>());
        services.AddSingleton<AtlasPayReconciliationHostedService>();
        services.AddHostedService(sp => sp.GetRequiredService<AtlasPayReconciliationHostedService>());

        services.AddScoped<TelegramBotService>();
        TelegramUpdateScheduler.ValidateConfiguration(appConfig);
        TenantStoreStore.ValidateConfiguration(appConfig);
        services.Configure<HostOptions>(options => options.ShutdownTimeout =
            TimeSpan.FromSeconds(appConfig.TelegramUpdateShutdownDrainSeconds + 30));
        services.AddSingleton<TelegramUpdateInboxStore>(sp =>
        {
            var store = new TelegramUpdateInboxStore(sp.GetRequiredService<UserDbContextFactory>(),
                sp.GetRequiredService<CredentialsDbContextFactory>(), sp.GetRequiredService<UpdateTelemetryTracker>(), appConfig.DatabaseCleanup);
            sp.GetRequiredService<BotRegistry>().AvailabilityChanged += store.NotifyReady;
            return store;
        });
        services.AddSingleton<ITelegramUpdateExecutor, TelegramUpdateExecutor>();
        services.AddSingleton<TelegramInboxAdminService>();
        services.AddSingleton<TelegramUpdateScheduler>();
        services.AddSingleton<ITelegramUpdateScheduler>(sp => sp.GetRequiredService<TelegramUpdateScheduler>());
        // Hosted services stop in reverse registration order: receivers stop before the scheduler drains accepted work.
        services.AddHostedService(sp => sp.GetRequiredService<TelegramUpdateScheduler>());
        services.AddSingleton<MultiBotHostedService>();
        services.AddHostedService(sp => sp.GetRequiredService<MultiBotHostedService>());
        services.AddHostedService<ReleaseReadiness>();
        services.AddSingleton<ITelegramEndpointReceiverLifecycle>(sp => sp.GetRequiredService<MultiBotHostedService>());
        // Migration work starts after receiver host initialization and stops before receivers: no detached migration survives shutdown.
        services.AddHostedService<TelegramEndpointCoordinatorWorker>();
        services.AddHostedService<TelegramEndpointNotificationWorker>();
        services.AddHostedService<DatabaseCleanupService>();

        //services.AddHostedService<ZibalPaymentCheckerService>();

        services.AddScoped<UserDbContext>(sp => sp.GetRequiredService<UserDbContextFactory>().CreateDbContext());
        services.AddSingleton(sp =>
        {
            if (sp.GetService<Adminbot.Hosting.PostgreSqlHostStorage>() is { } server)
                return new UserDbContextFactory(server.WorkflowOptions);
            var transactions = sp.GetRequiredService<LatencySqliteTransactionInterceptor>();
            var options = new DbContextOptionsBuilder<UserDbContext>()
                .UseSqlite(BuildSqliteConnectionString(appConfig.UserDatabasePath, readWriteCreate: true))
                .AddInterceptors(sp.GetRequiredService<LatencySqliteCommandInterceptor>(), transactions, transactions.ConnectionCleanupInterceptor)
                .Options;
            return new UserDbContextFactory(options);
        });
        services.AddSingleton<UserStateStore>();
        services.AddScoped<UserWorkflowStore>();


        services.AddSingleton(sp =>
        {
            if (sp.GetService<Adminbot.Hosting.PostgreSqlHostStorage>() is { } server)
                return new CredentialsDbContextFactory(server.ProfileOptions);
            var transactions = sp.GetRequiredService<LatencySqliteTransactionInterceptor>();
            var options = new DbContextOptionsBuilder<CredentialsDbContext>()
                .UseSqlite(BuildSqliteConnectionString(appConfig.CredentialsDatabasePath, readWriteCreate: true))
                .AddInterceptors(sp.GetRequiredService<LatencySqliteCommandInterceptor>(), transactions, transactions.ConnectionCleanupInterceptor)
                .Options;
            return new CredentialsDbContextFactory(options);
        });
        services.AddSingleton<CredentialsStore>();
        services.AddSingleton<Adminbot.Application.Background.IBroadcastOutbox>(sp =>
            new Adminbot.Persistence.Background.BroadcastOutbox(sp.GetRequiredService<UserDbContextFactory>().CreateDbContext));
        services.AddSingleton<BroadcastManager>();
        services.AddHostedService(sp => sp.GetRequiredService<BroadcastManager>());
        services.AddSingleton<PublicChannelPostManager>();
        services.AddHostedService(sp => sp.GetRequiredService<PublicChannelPostManager>());

        services.AddSingleton<ITelegramBotClient>(sp =>
        {

            return sp.GetRequiredService<BotClientProvider>().GetDefaultClient();

        });

        services.AddLogging(loggingBuilder =>
        {
            // Keep Telegram channel clean: app logs go to Telegram, framework request noise does not.
            loggingBuilder.Services.AddSingleton<ILoggerProvider>(sp => new TelegramLoggerProvider(ShouldSendTelegramLog,
                sp.GetRequiredService<BotRegistry>(),
                sp.GetRequiredService<BotContextAccessor>(),
                // Sanitized so a blank, zero-sentinel, or malformed legacy key resolves to "not configured" instead of
                // reaching the transport. The logger reports a missing destination through one bounded local
                // diagnostic rather than a durable row that can never be delivered.
                TelegramDestination.Sanitize(configuration["loggerChannel"]),
                TelegramDestination.Sanitize(configuration["backupChannel"]),
                sp.GetRequiredService<TelegramLogDispatcher>(),
                sp.GetRequiredService<TrialAccountLoggingSettings>()
                ));
            // Keep the complete operational diagnostic trail on disk even when the Telegram channel suppresses noise.
            loggingBuilder.Services.AddSingleton<ILoggerProvider>(sp => new DailyErrorFileLoggerProvider(
                configuration,
                sp.GetRequiredService<BotContextAccessor>()));
        });

    }

    /// <summary>
    /// Filters framework noise out of Telegram log forwarding while keeping application information and errors.
    /// </summary>
    /// <param name="categoryName">Logger category name.</param>
    /// <param name="logLevel">Log level for the entry.</param>
    /// <returns><c>true</c> when the entry should be forwarded to Telegram.</returns>
    /// <remarks>Filters only logger routing. Provider sinks still sanitize operational details independently.</remarks>
    /// <example><code>var forward = ShouldSendTelegramLog(category, level);</code></example>
    private static bool ShouldSendTelegramLog(string categoryName, LogLevel logLevel)
    {
        if (logLevel == LogLevel.None)
            return false;

        if (string.IsNullOrWhiteSpace(categoryName))
            return logLevel >= LogLevel.Information;

        if (categoryName.StartsWith("Microsoft.", StringComparison.Ordinal) ||
            categoryName.StartsWith("System.", StringComparison.Ordinal))
        {
            return logLevel >= LogLevel.Error;
        }

        return logLevel >= LogLevel.Information;
    }
}
