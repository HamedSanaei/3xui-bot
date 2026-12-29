using Adminbot.Domain;
using Adminbot.Services.TelegramEndpoints;
using Microsoft.EntityFrameworkCore;

/// <summary>Initializes durable storage and hydrates bot identities before accepting work.</summary>
/// <remarks>Part of the single application entry point. No assembly scanning or second host is required.</remarks>
public partial class Program
{
    /// <summary>Migrates the file pair or checks both views of the already migrated PostgreSQL schema.</summary>
    /// <param name="services">Validated root provider of the only active host, with the writer lease held.</param>
    /// <param name="configuration">Validated settings snapshot; values and Telegram destinations are never printed.</param>
    /// <param name="appConfig">Bound application options for startup diagnostics, not a source of user data.</param>
    /// <returns>Completes after schema, WAL and endpoint hydration. No listener, settlement or receiver is started here.</returns>
    /// <remarks>Reject mixed providers before synchronizing bots. Only the file stores own local migrations and WAL.</remarks>
    /// <exception cref="InvalidOperationException">Configuration or database initialization prevents safe startup.</exception>
    /// <example><code>await PrepareStorageAsync(app.Services, configuration, appConfig);</code></example>
    private static async Task PrepareStorageAsync(IServiceProvider services, IConfiguration configuration, AppConfig appConfig)
    {
        await using var scope = services.CreateAsyncScope();
        var userDb = scope.ServiceProvider.GetRequiredService<UserDbContext>();
        await using var credentialsDb = scope.ServiceProvider.GetRequiredService<CredentialsDbContextFactory>().CreateDbContext();
        if (userDb.Database.IsSqlite() && credentialsDb.Database.IsSqlite() && UserDbContext.RuntimeSource == null)
        {
            await userDb.Database.MigrateAsync();
            await credentialsDb.Database.MigrateAsync();
            await credentialsDb.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
            await userDb.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
        }
        else if (userDb.Database.IsNpgsql() && credentialsDb.Database.IsNpgsql() && UserDbContext.RuntimeSource != null)
        {
            await credentialsDb.Users.AnyAsync();
            await userDb.BotInstances.AnyAsync();
        }
        else throw new InvalidOperationException("Inconsistent application storage providers.");

        var botRegistry = scope.ServiceProvider.GetRequiredService<BotRegistry>();
        await SyncBotInstancesAsync(userDb, botRegistry);
        await botRegistry.LoadTenantBotsFromDatabaseAsync(userDb);
        await services.GetRequiredService<TelegramEndpointCoordinator>().InitializeAsync(CancellationToken.None);

        foreach (var startupReportLine in ConfigurationPreflight.DescribeStartupReport(
            configuration["loggerChannel"],
            botRegistry.DefaultBot?.LoggerChannel,
            configuration["backupChannel"],
            botRegistry.DefaultBot?.BackupChannel,
            appConfig.XuiV3ApiBaseUrl))
        {
            Console.WriteLine(startupReportLine);
        }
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
    /// <example><code>await SyncBotInstancesAsync(userDb, botRegistry);</code></example>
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
}
