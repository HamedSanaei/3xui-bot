using Adminbot.Domain;
using Adminbot.Hosting;
using Adminbot.Services.Telemetry;

/// <summary>
/// Application entry point that wires the web server, Telegram bot runtimes, databases, payments,
/// tenant storefront services, background jobs, and logging.
/// </summary>
/// <remarks>
/// Multi-instance execution starts here: configured owned bots are loaded into <see cref="BotRegistry"/>,
/// synced into <c>users.db</c>, tenant bots are hydrated from the database, and
/// <see cref="MultiBotHostedService"/> starts one Telegram receiver per enabled bot.
/// </remarks>
public partial class Program
{
    /// <summary>
    /// Builds the ASP.NET host, applies migrations, synchronizes bot instances, and starts HTTP plus Telegram processing.
    /// </summary>
    /// <param name="args">Command-line arguments passed by the hosting environment.</param>
    /// <returns>Zero on orderly shutdown or successful preflight; a nonzero code on a rejected offline command.</returns>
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
    /// <exception cref="IOException">The writer lease or a required store cannot be opened; startup is aborted.</exception>
    /// <exception cref="InvalidOperationException">The configured release, service graph or feature settings are unsafe.</exception>
    /// <example><code>./Adminbot --release-info</code></example>
    internal static Task<int> Main(string[] args) => RunHostAsync(args, null, null, null);

    /// <summary>Runs the sole application graph with either the file lease or an explicitly supplied server lease.</summary>
    /// <param name="args">Host arguments; pass an empty array for normal isolated startup.</param>
    /// <param name="server">Optional pre-migrated private server binding. Null preserves deployed file storage.</param>
    /// <param name="configure">Optional isolated transport replacements before graph validation.</param>
    /// <param name="started">Optional bounded readiness probe after startup; returning or throwing drains the host.</param>
    /// <returns>Zero on clean shutdown, or the offline command exit code.</returns>
    /// <remarks>Both paths use the same listeners, controllers, factories and workers. No shadow writes or provider fallback.</remarks>
    /// <exception cref="InvalidOperationException">Configuration, ownership, schema or service validation failed.</exception>
    /// <example><code>await RunHostAsync([], storage, configureTransport, verify);</code></example>
    internal static async Task<int> RunHostAsync(string[] args, PostgreSqlHostStorage server,
        Action<IServiceCollection> configure, Func<IServiceProvider, Task> started)
    {
        if (await HostCommands.TryRunAsync(args) is int exitCode)
            return exitCode;

        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddControllers().AddApplicationPart(typeof(PaymentController).Assembly);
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
            return 0;
        }

        if (server == null) ConfigureDatabasePaths(builder.Environment.ContentRootPath, appConfig);
        else Console.WriteLine("[Database] isolated PostgreSQL: app");
        // Hold both locks before building the graph. Dispose the host first so no old worker
        // can overlap its successor while receivers and accepted updates are still draining.
        using var writer = server is null ? HostWriterLease.Acquire(appConfig.UserDatabasePath, appConfig.CredentialsDatabasePath) : null;
        await using var lease = server is null ? null : await server.AcquireAsync();
        if (server != null) builder.Services.AddSingleton(server);
        ConfigureWebServer(builder, appConfig);

        RegisterApplicationServices(builder.Services, configuration, appConfig, builder.Environment.ContentRootPath);
        configure?.Invoke(builder.Services);

        builder.Host.UseDefaultServiceProvider(options => { options.ValidateScopes = true; options.ValidateOnBuild = true; });
        await using var app = builder.Build();
        var latencyTelemetry = app.Services.GetRequiredService<LatencyTelemetryService>();
        // Bind logging only after the service graph exists. A writer-constructor ILogger would recursively resolve
        // the Telegram provider, its dispatcher, the instrumented bot clients and this same telemetry singleton.
        latencyTelemetry.SetIncidentLogger(app.Services.GetRequiredService<ILogger<LatencyTelemetryService>>());
        SqliteOperation.ConfigureTelemetry(latencyTelemetry);
        Console.WriteLine($"[LatencyTelemetry] enabled={latencyTelemetry.Enabled} path: {latencyTelemetry.StorageDirectory}");
        await PrepareStorageAsync(app.Services, configuration, appConfig);
        app.MapControllers();
        await app.StartAsync();
        if (started == null) await app.WaitForShutdownAsync();
        else
        {
            try { await started(app.Services); }
            finally { await app.StopAsync(); }
        }
        return 0;
    }
}
