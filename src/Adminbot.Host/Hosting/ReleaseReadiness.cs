using System.Security.Cryptography;
using System.Text;
using Adminbot.Domain;
using Microsoft.EntityFrameworkCore;

/// <summary>Answers local activation challenges only after the leased host and its workers are ready.</summary>
/// <param name="registry">Required global inventory of configured Telegram bots, never serialized.</param>
/// <param name="receivers">Current process's sole polling lifecycle owner.</param>
/// <param name="scheduler">Current durable inbox coordinator.</param>
/// <param name="users">Factory for short workflow readiness reads on the selected provider.</param>
/// <param name="credentials">Factory for global profile checks; no customer values are returned.</param>
/// <param name="services">Root provider for checking running hosted workers after startup, not scoped dependencies.</param>
public sealed class ReleaseReadiness(BotRegistry registry,
    MultiBotHostedService receivers, TelegramUpdateScheduler scheduler, UserDbContextFactory users,
    CredentialsDbContextFactory credentials, IServiceProvider services) : BackgroundService
{
    /// <summary>Returns a reproducible identity for offline verification and live activation challenges.</summary>
    /// <param name="postgres">True for a server preflight before starting the lock session; ordinary callers use the bound provider.</param>
    /// <returns>Non-secret SHA, build, version and workflow/schema compatibility token, separated by spaces.</returns>
    /// <remarks>Bump the workflow contract when outstanding operations cannot cross a binary rollback.
    /// Matching EF histories are required for automatic switches. The PostgreSQL host has a distinct contract;
    /// no live connection is opened to compute either fingerprint.</remarks>
    /// <example><code>Console.WriteLine(ReleaseReadiness.Identity());</code></example>
    internal static string Identity(bool postgres = false)
    {
        if (postgres || UserDbContext.RuntimeSource != null)
        {
            using var server = new Adminbot.Persistence.PostgreSql.PostgreSqlDesignFactory().CreateDbContext([]);
            var history = string.Join(',', server.Database.GetMigrations());
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(history)));
            return $"{BuildInfo.Commit} {BuildInfo.Number} {BotVersionFlow.Load().Current.Version} pg1-{hash}";
        }
        using var userDb = new UserDbContext(new DbContextOptionsBuilder<UserDbContext>()
            .UseSqlite("Data Source=:memory:").Options);
        using var credentialDb = new CredentialsDbContext(new DbContextOptionsBuilder<CredentialsDbContext>()
            .UseSqlite("Data Source=:memory:").Options);
        var contract = string.Join(',', userDb.Database.GetMigrations()) + "|" +
                       string.Join(',', credentialDb.Database.GetMigrations());
        var schema = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(contract)));
        return $"{BuildInfo.Commit} {BuildInfo.Number} {BotVersionFlow.Load().Current.Version} workflows1-{schema}";
    }

    /// <summary>Confirms that the candidate will open the exact databases and catalog checked under its Data link.</summary>
    /// <param name="config">Required startup configuration, evaluated from the candidate's working directory.</param>
    /// <param name="source">Required layout pinned by this process, not an independently selected path.</param>
    /// <returns>False for any unsupported custom location; no files are created or modified.</returns>
    /// <remarks>Applies only to automatic promotion, not ordinary host startup.</remarks>
    /// <example><code>if (!ReleaseReadiness.SharedPathsMatch(config, source)) return 1;</code></example>
    internal static bool SharedPathsMatch(AppConfig config, ApplicationConfigurationSource source) =>
        Path.GetFullPath(config.UserDatabasePath) == Path.GetFullPath("Data/users.db") &&
        Path.GetFullPath(config.CredentialsDatabasePath) == Path.GetFullPath("Data/credentials.db") &&
        Path.GetFullPath(config.XuiV3ServicePlansPath) == Path.GetFullPath(source.IsSplit
            ? "Data/Configuration/service-plans.json" : "Data/xui-v3-service-plans.json");

    /// <summary>Answers fresh PID-bound challenges only with live scheduler, owned receivers and readable storage.</summary>
    /// <param name="stoppingToken">Canceled when this exact host starts shutdown.</param>
    /// <returns>The local probe loop; no Telegram requests, business writes or recovery attempts.</returns>
    /// <remarks>Outside activation only a file existence check runs. A stale response cannot match a new nonce.
    /// Failed probes leave the challenge unanswered; the bounded deployment controller owns rollback.</remarks>
    /// <example><code>services.AddHostedService&lt;ReleaseReadiness&gt;();</code></example>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        const string request = "Data/.release-request";
        const string response = "Data/.release-ready";
        var lifetime = services.GetRequiredService<IHostApplicationLifetime>();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        string answered = null;
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            if (!lifetime.ApplicationStarted.IsCancellationRequested || lifetime.ApplicationStopping.IsCancellationRequested ||
                !File.Exists(request))
                continue;
            try
            {
                var challenge = (await File.ReadAllTextAsync(request, stoppingToken)).Trim();
                var prefix = $"{Environment.ProcessId}:";
                if (challenge == answered || !challenge.StartsWith(prefix, StringComparison.Ordinal) ||
                    challenge.Length != prefix.Length + 32 || !challenge[prefix.Length..].All(Uri.IsHexDigit))
                    continue;
                if (!scheduler.IsReadyForRelease || services.GetServices<IHostedService>().OfType<BackgroundService>()
                        .Any(worker => worker.ExecuteTask is { IsFaulted: true } or { IsCanceled: true }))
                    continue;
                var bots = registry.Bots.Where(bot => bot.Enabled).ToArray();
                var owned = bots.Where(bot => string.IsNullOrEmpty(bot.Type) || bot.Type == BotInstanceTypes.Owned).ToArray();
                if (owned.Length == 0 || !owned.All(bot => receivers.HasLiveReceiver(bot.Id)))
                    continue;

                await using var userDb = users.CreateDbContext();
                await using var credentialDb = credentials.CreateDbContext();
                await userDb.ReleaseNoticeReceipts.AnyAsync(stoppingToken);
                await credentialDb.Users.AnyAsync(stoppingToken);
                // Preserve all previously serving receivers, even if some unrelated tenants were already offline.
                var active = bots.Where(bot => receivers.HasLiveReceiver(bot.Id))
                    .Select(bot => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(bot.Id))));
                var temporary = $"{response}.{Environment.ProcessId}";
                await File.WriteAllTextAsync(temporary, $"{challenge} {Identity()} {string.Join(',', active)}", stoppingToken);
                File.Move(temporary, response, overwrite: true);
                answered = challenge;
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                // Never forward a storage exception or configuration detail to the deployment console.
            }
        }
    }
}
