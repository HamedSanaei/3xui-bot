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
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Adminbot.Services.Telemetry;
using Adminbot.Services.TelegramEndpoints;
using Microsoft.Extensions.Logging.Abstractions;


/// <summary>
/// Application entry point that wires the web server, Telegram bot runtimes, databases, payments,
/// tenant storefront services, background jobs, and logging.
/// </summary>
/// <remarks>
/// Multi-instance execution starts here: configured owned bots are loaded into <see cref="BotRegistry"/>,
/// synced into <c>users.db</c>, tenant bots are hydrated from the database, and
/// <see cref="MultiBotHostedService"/> starts one Telegram receiver per enabled bot.
/// </remarks>
public class Program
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
    /// Builds the ASP.NET host, applies migrations, synchronizes bot instances, and starts HTTP plus Telegram processing.
    /// </summary>
    /// <param name="args">Command-line arguments passed by the hosting environment.</param>
    /// <returns>A task that completes when the host shuts down.</returns>
    /// <remarks>
    /// <c>--release-info</c> prints only immutable build and compatibility evidence. <c>--release-preflight</c>
    /// validates the active configuration and catalog without opening a listener, migrating or starting any jobs.
    /// Offline configuration commands emit editor schemas, export a new candidate, verify it or explicitly create a cutover marker.
    /// They never start the host. Run activation only with the operator's exclusive access to Data.
    /// <c>--migration-check</c> exits before host construction and validates both real EF migration models against
    /// isolated temporary databases. <c>--recover-missed-tenant-card-receipts</c> also exits before host construction
    /// and queues (or, in its default dry run, only reports) receipt re-upload reminders for tenant card orders whose
    /// receipt image was dropped before the image-document fix; it starts no listener, receiver, or worker. Normal
    /// startup prints the embedded commit and selected content-root entry point before loading private
    /// configuration, then preserves migrate-before-receiver ordering. No assembly-directory fallback can shadow the source.
    /// Durable identity-bound endpoint routes are hydrated before any hosted
    /// sender/receiver starts; pending migration states never fall back to Cloud merely because the process restarted.
    /// Explicit DatabaseCleanup resource bounds are validated before hosting; the worker only prunes disposable diagnostics and never financially settles or deletes business operations.
    /// Read-only <c>telemetry-report</c> and isolated <c>telemetry-benchmark</c> exit before host construction,
    /// configuration loading, migrations, Telegram receivers and financial workers.
    ///
    /// In addition to the Telegram operational logger, startup registers a fail-soft daily diagnostic file logger for
    /// warning/error/critical entries. This keeps full exception chains on disk even when channel-noise suppression
    /// intentionally keeps transient delivery and framework traffic out of the private Telegram logger channel.
    /// </remarks>
    static async Task Main(string[] args)
    {
        if (args.Any(arg => arg.StartsWith("--configuration-", StringComparison.Ordinal)))
        {
            try
            {
                var root = Directory.GetCurrentDirectory();
                switch (args)
                {
                    case ["--configuration-schema", var module]:
                        Console.WriteLine(ConfigurationSchema.Create(module).ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                        return;
                    case ["--configuration-export"]: ConfigurationTransfer.Export(root); break;
                    case ["--configuration-compare"]: ConfigurationTransfer.Verify(root, activate: false); break;
                    case ["--configuration-activate"]: ConfigurationTransfer.Verify(root, activate: true); break;
                    case ["--configuration-check"]:
                        using (new ApplicationConfigurationSource(root).LoadValidated(watch: false)) { }
                        break;
                    default: throw new ArgumentException("Unknown configuration operation.");
                }
                Console.WriteLine("Configuration operation succeeded.");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Configuration operation rejected. ErrorType={ex.GetType().Name}");
                Environment.ExitCode = 1;
            }
            return;
        }
        if (args is ["--release-info"])
        {
            Console.WriteLine(ReleaseReadiness.Identity());
            return;
        }
        Console.WriteLine($"[Build] Version={BuildInfo.ProductVersion} Build={BuildInfo.Number}");
        Console.WriteLine($"[Build] Commit={BuildInfo.Commit}");
        Console.WriteLine($"[Build] Configuration={BuildInfo.Configuration}");

        if (MigrationPreflight.IsRequested(args))
        {
            Environment.ExitCode = await MigrationPreflight.RunAsync(args, Console.Out, CancellationToken.None);
            return;
        }

        // The missed-receipt recovery command is deliberately handled before host construction, exactly like the
        // migration preflight: it must not start the HTTP listener, Telegram receivers, hosted workers, provider
        // reconciliation, XUI workers, or the Telegram logging worker. Dry run reads users.db only, and apply only
        // persists durable reminder intents that the normal notification worker delivers later.
        if (TenantCardReceiptRecoveryCli.IsRequested(args))
        {
            Environment.ExitCode = await TenantCardReceiptRecoveryCli.RunAsync(args, Console.Out, CancellationToken.None);
            return;
        }

        if (LatencyTelemetryReportCli.IsRequested(args))
        {
            Environment.ExitCode = await LatencyTelemetryReportCli.RunAsync(args, Console.Out, CancellationToken.None);
            return;
        }
        if (LatencyTelemetryBenchmarkCli.IsRequested(args))
        {
            Environment.ExitCode = await LatencyTelemetryBenchmarkCli.RunAsync(args, Console.Out, CancellationToken.None);
            return;
        }

        // var ucontext = new UserDbContext();
        // ucontext.Database.Migrate();

        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddControllers();
        // Configuration readers and existing editors must share the host content root, not a stale assembly-directory Data copy.
        var configurationSource = new Adminbot.Domain.ApplicationConfigurationSource(builder.Environment.ContentRootPath);
        Console.WriteLine($"[Configuration] path: {configurationSource.FilePath}");
        using var configuration = configurationSource.LoadValidated(watch: args is not ["--release-preflight"]);
        var appConfig = configuration.Get<AppConfig>() ?? new AppConfig();
        appConfig.DatabaseCleanup ??= new DatabaseCleanupOptions();

        if (args is ["--release-preflight"])
        {
            // Copy checks and the systemd unit must address the same shared files, never a fallback empty database.
            if (!ReleaseReadiness.SharedPathsMatch(appConfig, configurationSource))
                throw new InvalidOperationException("Release configuration is incompatible with the shared layout.");
            Console.WriteLine(configurationSource.IsSplit ? "ConfigurationLayout=split-v1" : "ConfigurationLayout=legacy");
            Console.WriteLine($"DrainSeconds={appConfig.TelegramUpdateShutdownDrainSeconds + 30}");
            return;
        }

        ConfigureDatabasePaths(builder.Environment.ContentRootPath, appConfig);
        // Telegrams logs use their own SQLite outbox next to the runtime databases. The path is resolved against
        // the content root (never the shell current directory) so systemctl/reboot restarts always reopen the same
        // durable file, and it is printed at startup like the main database paths.
        var telegramOutboxDatabasePath = Path.Combine(builder.Environment.ContentRootPath, "Data", "telegram-log-outbox.db");
        Console.WriteLine($"[TelegramOutbox] path: {telegramOutboxDatabasePath}");
        ConfigureWebServer(builder, appConfig);

        RegisterApplicationServices(builder.Services, configuration, appConfig, builder.Environment.ContentRootPath);

        builder.Host.UseDefaultServiceProvider(options => { options.ValidateScopes = true; options.ValidateOnBuild = true; });
        var app = builder.Build();
        var latencyTelemetry = app.Services.GetRequiredService<LatencyTelemetryService>();
        // Bind logging only after the service graph exists. A writer-constructor ILogger would recursively resolve
        // the Telegram provider, its dispatcher, the instrumented bot clients and this same telemetry singleton.
        latencyTelemetry.SetIncidentLogger(app.Services.GetRequiredService<ILogger<LatencyTelemetryService>>());
        SqliteOperation.ConfigureTelemetry(latencyTelemetry);
        Console.WriteLine($"[LatencyTelemetry] enabled={latencyTelemetry.Enabled} path: {latencyTelemetry.StorageDirectory}");
        using (var scope = app.Services.CreateScope())
        {
            var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            userDb.Database.Migrate();
            var botRegistry = scope.ServiceProvider.GetRequiredService<BotRegistry>();
            // Sync configured brand bots first, then hydrate runtime-created tenant bots from users.db.
            await SyncBotInstancesAsync(userDb, botRegistry);
            await botRegistry.LoadTenantBotsFromDatabaseAsync(userDb);
            await app.Services.GetRequiredService<TelegramEndpointCoordinator>().InitializeAsync(CancellationToken.None);
            // Report degraded (but usable) configuration once, before any receiver starts. This is sanitized and never
            // a hard failure: the process must keep settling payments, running XUI work, and answering customers even
            // when the log destinations or the panel URL are missing. It never prints a chat id, bot id, token, or URL.
            foreach (var startupReportLine in ConfigurationPreflight.DescribeStartupReport(
                configuration["loggerChannel"],
                botRegistry.DefaultBot?.LoggerChannel,
                configuration["backupChannel"],
                botRegistry.DefaultBot?.BackupChannel,
                appConfig.XuiV3ApiBaseUrl))
            {
                Console.WriteLine(startupReportLine);
            }
            await using var credentialsDb = scope.ServiceProvider.GetRequiredService<CredentialsDbContextFactory>().CreateDbContext();
            credentialsDb.Database.Migrate();
            await credentialsDb.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
            await userDb.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
        }
        app.MapControllers();
        app.Run();


    }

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
    /// Backup channels resolve nonblank global configuration before the default-owned channel; the dispatcher supplies durable fallback.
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
    /// Latency telemetry owns one bounded JSONL writer and is registered first so it stops after receivers, inbox drain
    /// and workers. Its directory is adjacent to the resolved users.db in persistent Data, never the shell working directory.
    /// EF interceptors measure commands and transactions without SQL values; telemetry adds no database model or migration.
    /// A shared order journal and scoped execution/funding adapters reuse the existing users and credentials stores;
    /// no second receiver, wallet writer or order processor is started.
    /// Endpoint routing adds separate identity-bound state/history/operator-alert tables only in users.db, shares the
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
    /// Configures Kestrel for HTTP or HTTPS based on <see cref="AppConfig"/>.
    /// </summary>
    /// <param name="builder">Web application builder whose Kestrel options are being configured.</param>
    /// <param name="appConfig">Application configuration containing port and certificate settings.</param>
    private static void ConfigureWebServer(WebApplicationBuilder builder, AppConfig appConfig)
    {
        builder.WebHost.ConfigureKestrel(options =>
        {
            if (!appConfig.HttpsEnabled)
            {
                var httpPort = appConfig.HttpPort > 0 ? appConfig.HttpPort : 80;
                options.ListenAnyIP(httpPort);
                Console.WriteLine($"[WebServer] HTTP enabled on port {httpPort}.");
                return;
            }

            var httpsPort = appConfig.HttpsPort > 0 ? appConfig.HttpsPort : 443;
            options.ListenAnyIP(httpsPort, listenOptions =>
            {
                var pfxPath = ResolveContentPath(builder.Environment.ContentRootPath, appConfig.HttpsCertificatePfxPath);
                if (!string.IsNullOrWhiteSpace(pfxPath))
                {
                    EnsureFileExists(pfxPath, "HTTPS PFX certificate");
                    listenOptions.UseHttps(pfxPath, appConfig.HttpsCertificatePassword);
                    Console.WriteLine($"[WebServer] HTTPS enabled on port {httpsPort} with PFX certificate.");
                    return;
                }

                var certPath = ResolveContentPath(builder.Environment.ContentRootPath, appConfig.HttpsCertificatePath);
                var keyPath = ResolveContentPath(builder.Environment.ContentRootPath, appConfig.HttpsCertificateKeyPath);
                EnsureFileExists(certPath, "HTTPS certificate");
                EnsureFileExists(keyPath, "HTTPS private key");

                var certificate = X509Certificate2.CreateFromPemFile(certPath, keyPath);
                EnsureCertificateAllowsServerAuthentication(certificate, certPath);
                listenOptions.UseHttps(certificate);
                Console.WriteLine($"[WebServer] HTTPS enabled on port {httpsPort} with PEM certificate for Cloudflare proxy.");
            });
        });
    }

    /// <summary>
    /// Copies configured owned bots from the runtime registry into <c>users.db</c>.
    /// </summary>
    /// <remarks>
    /// This keeps configured bots aligned with configuration.json but does not replace tenant-owned pricing when
    /// a configured bot id collides with a pre-existing tenant row. The percent schema default preserves raw-SQL rows.
    /// Numeric bot identity remains protected by its unique index. Runtime-created tenant bots are loaded separately
    /// by <see cref="BotRegistry.LoadTenantBotsFromDatabaseAsync"/>.
    /// </remarks>
    /// <param name="userDb">Runtime database context that owns the <c>BotInstances</c> table.</param>
    /// <param name="botRegistry">Registry already populated from application configuration.</param>
    /// <returns>A task that completes after configured bot rows are inserted or updated.</returns>
    private static async Task SyncBotInstancesAsync(UserDbContext userDb, BotRegistry botRegistry)
    {
        foreach (var bot in botRegistry.Bots)
        {
            var existing = await userDb.BotInstances.FirstOrDefaultAsync(x => x.Id == bot.Id);
            // A database-owned storefront cannot become configuration-owned through an id collision: otherwise
            // the next sync would overwrite its prices (including historical markup) and even its bot identity.
            if (string.Equals(existing?.Type, BotInstanceTypes.Tenant, StringComparison.OrdinalIgnoreCase))
                continue;
            if (existing == null)
            {
                existing = new BotInstance { Id = bot.Id, CreatedAtUtc = DateTime.UtcNow };
                userDb.BotInstances.Add(existing);
            }

            existing.Username = bot.Username;
            existing.Token = bot.Token;
            existing.TelegramBotId = TelegramBotTokenIdentity.ExtractBotId(bot.Token);
            existing.BrandName = bot.BrandName;
            existing.Type = string.IsNullOrWhiteSpace(bot.Type) ? BotInstanceTypes.Owned : bot.Type;
            existing.Enabled = bot.Enabled;
            existing.IsDefault = bot.IsDefault;
            existing.OwnerTelegramUserId = bot.OwnerTelegramUserId;
            existing.ChannelIdsJson = BotInstanceConfigExtensions.SerializeStringArray(bot.ChannelIds);
            existing.SupportAccount = bot.SupportAccount;
            existing.LoggerChannel = bot.LoggerChannel;
            existing.BackupChannel = bot.BackupChannel;
            existing.IosTutorialJson = BotInstanceConfigExtensions.SerializeStringArray(bot.IosTutorial);
            existing.AndroidTutorialJson = BotInstanceConfigExtensions.SerializeStringArray(bot.AndroidTutorial);
            existing.WindowsTutorialJson = BotInstanceConfigExtensions.SerializeStringArray(bot.WindowsTutorial);
            existing.TenantPriceMarkupPercent = bot.TenantPriceMarkupPercent;
            existing.TenantPricingMode = bot.TenantPricingMode;
            existing.TenantNormalPricePerGbToman = bot.TenantNormalPricePerGbToman;
            existing.TenantNormalPricePerDayToman = bot.TenantNormalPricePerDayToman;
            existing.TenantNationalPricePerGbToman = bot.TenantNationalPricePerGbToman;
            existing.TenantUnlimitedPlanPricesJson = bot.TenantUnlimitedPlanPricesJson;
            existing.TenantWelcomeText = bot.TenantWelcomeText;
            existing.TenantMandatoryJoinEnabled = bot.TenantMandatoryJoinEnabled;
            existing.TenantChannelIdsJson = BotInstanceConfigExtensions.SerializeStringArray(bot.TenantChannelIds);
            existing.TenantCardPaymentEnabled = bot.TenantCardPaymentEnabled;
            existing.TenantCardNumber = bot.TenantCardNumber;
            existing.TenantCardHolderName = bot.TenantCardHolderName;
            existing.TenantHooshPayEnabled = bot.TenantHooshPayEnabled;
            existing.TenantNowPaymentsEnabled = bot.TenantNowPaymentsEnabled;
            existing.TenantTetraminatorEnabled = bot.TenantTetraminatorEnabled;
            existing.TenantUniquePayEnabled = bot.TenantUniquePayEnabled;
            existing.TenantAtlasPayEnabled = bot.TenantAtlasPayEnabled;
            if (string.Equals(existing.Type, BotInstanceTypes.Tenant, StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace(existing.TenantOwnerNotificationBotId) &&
                !string.IsNullOrWhiteSpace(bot.TenantOwnerNotificationBotId))
                existing.TenantOwnerNotificationBotId = bot.TenantOwnerNotificationBotId;
            existing.UpdatedAtUtc = DateTime.UtcNow;
        }

        await userDb.SaveChangesAsync();
    }

    /// <summary>
    /// Filters framework noise out of Telegram log forwarding while keeping application information and errors.
    /// </summary>
    /// <param name="categoryName">Logger category name.</param>
    /// <param name="logLevel">Log level for the entry.</param>
    /// <returns><c>true</c> when the entry should be forwarded to Telegram.</returns>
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
    private static void ValidateRange(string name, int value, int minimum, int maximum)
    {
        if (value < minimum || value > maximum)
        {
            throw new InvalidOperationException(
                $"Configuration value '{name}' must be between {minimum} and {maximum}; actual value is {value}.");
        }
    }

    /// <summary>
    /// Resolves configured database paths, creates their directories, and gives <see cref="UserDbContext"/>
    /// its active <c>users.db</c> path.
    /// </summary>
    /// <param name="contentRootPath">Application content root used to resolve relative paths.</param>
    /// <param name="appConfig">Mutable application config object whose database paths are normalized.</param>
    private static void ConfigureDatabasePaths(string contentRootPath, AppConfig appConfig)
    {
        appConfig.UserDatabasePath = ResolveContentPath(contentRootPath, appConfig.UserDatabasePath) ??
                                     ResolveContentPath(contentRootPath, "./Data/users.db");
        appConfig.CredentialsDatabasePath = ResolveContentPath(contentRootPath, appConfig.CredentialsDatabasePath) ??
                                            ResolveContentPath(contentRootPath, "./Data/credentials.db");

        EnsureDirectoryForFile(appConfig.UserDatabasePath);
        EnsureDirectoryForFile(appConfig.CredentialsDatabasePath);

        UserDbContext.ConfigureDatabasePath(appConfig.UserDatabasePath);

        Console.WriteLine($"[Database] users.db path: {appConfig.UserDatabasePath}");
        Console.WriteLine($"[Database] credentials.db path: {appConfig.CredentialsDatabasePath}");
    }

    /// <summary>
    /// Builds a SQLite connection string with private cache, a five-second busy timeout, and the requested open mode.
    /// </summary>
    /// <param name="databasePath">Absolute database file path.</param>
    /// <param name="readWriteCreate">When true the database may be created; otherwise it must already exist.</param>
    /// <returns>SQLite connection string used by EF Core.</returns>
    /// <remarks>Both application databases use private-cache SQLite connections with a five-second busy timeout; WAL is initialized before receivers start.</remarks>
    private static string BuildSqliteConnectionString(string databasePath, bool readWriteCreate)
    {
        var builder = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = readWriteCreate
                ? Microsoft.Data.Sqlite.SqliteOpenMode.ReadWriteCreate
                : Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite,
            Cache = Microsoft.Data.Sqlite.SqliteCacheMode.Private,
            DefaultTimeout = 5
        };

        return builder.ToString();
    }

    /// <summary>
    /// Resolves a configured path relative to the application content root.
    /// </summary>
    /// <param name="contentRootPath">Base path for relative file paths.</param>
    /// <param name="configuredPath">Configured absolute or relative path.</param>
    /// <returns>Absolute path, or null when the configured path is empty.</returns>
    private static string ResolveContentPath(string contentRootPath, string configuredPath)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
            return null;

        return Path.IsPathRooted(configuredPath)
            ? configuredPath
            : Path.GetFullPath(Path.Combine(contentRootPath, configuredPath));
    }

    /// <summary>
    /// Verifies that a required file exists before Kestrel tries to use it.
    /// </summary>
    /// <param name="path">File path to check.</param>
    /// <param name="label">Human-readable file label used in the exception message.</param>
    private static void EnsureFileExists(string path, string label)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new FileNotFoundException($"{label} file was not found.", path);
    }

    /// <summary>
    /// Creates the parent directory for a configured file path when it does not already exist.
    /// </summary>
    /// <param name="path">File path whose directory should exist.</param>
    private static void EnsureDirectoryForFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);
    }

    /// <summary>
    /// Validates that a PEM/PFX certificate can be used by Kestrel for server TLS.
    /// </summary>
    /// <param name="certificate">Certificate loaded from configuration.</param>
    /// <param name="path">Certificate path used for diagnostics.</param>
    /// <exception cref="InvalidOperationException">Thrown when EKU only allows client authentication or lacks server authentication.</exception>
    private static void EnsureCertificateAllowsServerAuthentication(X509Certificate2 certificate, string path)
    {
        const string serverAuthenticationOid = "1.3.6.1.5.5.7.3.1";
        const string clientAuthenticationOid = "1.3.6.1.5.5.7.3.2";

        var ekuExtension = certificate.Extensions
            .OfType<X509EnhancedKeyUsageExtension>()
            .FirstOrDefault();

        if (ekuExtension == null)
            return;

        var usages = ekuExtension.EnhancedKeyUsages
            .Cast<Oid>()
            .Select(oid => oid.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToList();

        if (usages.Contains(serverAuthenticationOid))
            return;

        var usageList = string.Join(", ", usages);
        var hint = usages.Contains(clientAuthenticationOid)
            ? "This looks like a Cloudflare Authenticated Origin Pull client certificate, not a Cloudflare Origin Server certificate."
            : "The certificate does not allow TLS Web Server Authentication.";

        throw new InvalidOperationException(
            $"HTTPS certificate cannot be used by Kestrel as a server certificate. Path='{path}', EKU='{usageList}'. {hint} Create a Cloudflare Origin Server Certificate for '*.tofanservice.ir' and 'tofanservice.ir'.");
    }
}
