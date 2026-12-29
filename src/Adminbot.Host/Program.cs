using Adminbot.Domain;
using Adminbot.Hosting;
using Adminbot.Services.Telemetry;

/// <summary>
/// Application entry point that wires the web server, Telegram bot runtimes, databases, payments,
/// tenant storefront services, background jobs, and logging.
/// </summary>
/// <remarks>
/// Multi-instance execution starts here: configured owned bots are loaded into <see cref="BotRegistry"/>,
/// synced into the selected workflow store, tenant bots are hydrated from the database, and
/// <see cref="MultiBotHostedService"/> starts one Telegram receiver per enabled bot.
/// </remarks>
public partial class Program
{
    /// <summary>
    /// Builds the ASP.NET host, migrates SQLite or checks PostgreSQL, then starts HTTP and Telegram processing.
    /// </summary>
    /// <param name="args">Command-line arguments passed by the hosting environment.</param>
    /// <returns>Zero on orderly shutdown or successful preflight; nonzero on lease loss or a rejected command.</returns>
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

    /// <summary>Runs the sole application graph on the JSON-selected engine after checking the writer fence.</summary>
    /// <param name="args">Host arguments; pass an empty array for normal isolated startup.</param>
    /// <param name="server">Optional isolated transport binding, accepted only when the JSON selects PostgreSQL.</param>
    /// <param name="configure">Optional isolated transport replacements before graph validation.</param>
    /// <param name="started">Optional bounded readiness probe after startup; returning or throwing drains the host.</param>
    /// <returns>Zero on clean shutdown, or the offline command exit code.</returns>
    /// <remarks>JSON alone selects storage. A cutover fence forbids stale files; neither CLI nor environment
    /// configuration can select the provider. A release preflight is read-only and never takes the writer lease.</remarks>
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
        var data = Path.Combine(builder.Environment.ContentRootPath, "Data");
        var postgres = appConfig.Database?.Provider == "PostgreSQL";
        var marker = new FileInfo(Path.Combine(data, "postgresql.active"));
        var fenced = marker.Exists;
        if (marker.LinkTarget != null || fenced && File.ReadAllText(marker.FullName) != "app\n")
            throw new InvalidOperationException("Invalid server cutover fence.");
        if (!postgres && (server != null || fenced) || postgres && !fenced)
            throw new InvalidOperationException("Storage selection and supervised cutover fence disagree.");
        await using var pool = postgres && server == null ? PostgreSqlHostStorage.OpenPool(appConfig.Database) : null;
        if (pool != null)
        {
            var archive = new PostgreSqlArchive("/usr/lib/postgresql/18/bin", "127.0.0.1", 5432, "adminbot",
                "adminbot_backup", PostgreSqlHostStorage.Passfile);
            server = new PostgreSqlHostStorage(pool, archive.OpenAsync);
        }

        if (args is ["--release-preflight"])
        {
            // Copy checks and the systemd unit must address the same shared files, never a fallback empty database.
            if (!ReleaseReadiness.SharedPathsMatch(appConfig, configurationSource))
                throw new InvalidOperationException("Release configuration is incompatible with the shared layout.");
            if (server != null)
            {
                await using var probe = await server.Source.OpenConnectionAsync();
                await PostgreSqlHostStorage.VerifyAsync(probe);
                Console.WriteLine("StorageIdentity=" + ReleaseReadiness.Identity(postgres: true));
            }
            Console.WriteLine(configurationSource.IsSplit ? "ConfigurationLayout=split-v1" : "ConfigurationLayout=legacy");
            Console.WriteLine($"DrainSeconds={appConfig.TelegramUpdateShutdownDrainSeconds + 30}");
            return 0;
        }

        if (server == null) ConfigureDatabasePaths(builder.Environment.ContentRootPath, appConfig);
        else Console.WriteLine("[Database] PostgreSQL: app");
        // Hold both locks before building the graph. Dispose the host first so no old worker
        // can overlap its successor while receivers and accepted updates are still draining.
        using var writer = server is null ? HostWriterLease.Acquire(appConfig.UserDatabasePath, appConfig.CredentialsDatabasePath) : null;
        // Even if PostgreSQL restarts and drops its session lock, do not admit a replacement
        // while the old local process is draining external requests.
        using var localLease = server == null ? null : new FileStream(Path.Combine(data, ".server-writer.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        await using var lease = server is null ? null : await server.AcquireAsync();
        if (server != null)
        {
            builder.Services.AddSingleton(server);
            builder.Services.AddSingleton(lease);
            builder.Services.AddHostedService<PostgreSqlLeaseMonitor>();
            builder.Services.AddSingleton(new Adminbot.Domain.Logging.PostgreSqlBackupSchedule(data, TimeProvider.System));
        }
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
        return Environment.ExitCode;
    }
}
