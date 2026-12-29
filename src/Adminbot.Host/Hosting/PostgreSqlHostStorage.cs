using Adminbot.Persistence.PostgreSql;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Adminbot.Domain;

namespace Adminbot.Hosting;

/// <summary>Binds the single host to one pre-migrated app schema before accepting work.</summary>
/// <param name="source">Required private Npgsql pool owned and disposed by the caller after shutdown.</param>
/// <param name="openBackupAsync">Required snapshot producer for this same database; caller of the delegate disposes the stream.</param>
/// <remarks>Only the validated JSON provider selects this path. No file fallback after a server error.</remarks>
internal sealed class PostgreSqlHostStorage(NpgsqlDataSource source, Func<CancellationToken, Task<Stream>> openBackupAsync)
{
    /// <summary>Owner-readable libpq file outside releases and shared application settings.</summary>
    internal const string Passfile = "/etc/adminbot/postgresql.pgpass";

    /// <summary>Builds a bounded local pool only for the explicitly selected PostgreSQL engine.</summary>
    /// <param name="settings">Validated startup JSON, with timeout seconds and session cap.</param>
    /// <returns>Host-owned pool disposed after all workers. Never expose the connection string.</returns>
    /// <remarks>Local SCRAM identities are provisioned separately. No automatic write retry or command-line override.</remarks>
    /// <exception cref="InvalidOperationException">Wrong provider, missing credential file or unsafe file permissions.</exception>
    /// <example><code>await using var pool = PostgreSqlHostStorage.OpenPool(settings);</code></example>
    internal static NpgsqlDataSource OpenPool(DatabaseSettings settings)
    {
        if (settings?.Provider != "PostgreSQL" || !OperatingSystem.IsLinux() ||
            !File.Exists(Passfile) || new FileInfo(Passfile).LinkTarget != null ||
            (File.GetUnixFileMode(Passfile) & ~(UnixFileMode.UserRead | UnixFileMode.UserWrite)) != 0)
            throw new InvalidOperationException("Missing or unsafe PostgreSQL credentials.");
        return NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1", Port = 5432, Database = "adminbot", Username = "adminbot_runtime",
            Passfile = Passfile, ApplicationName = "adminbot", MaxPoolSize = settings.MaximumPoolSize,
            Timeout = settings.TimeoutSeconds, CommandTimeout = settings.CommandTimeoutSeconds,
            IncludeErrorDetail = false, LogParameters = false, Multiplexing = false, KeepAlive = 10
        }.ConnectionString);
    }

    /// <summary>Proves ordered EF history and table access without claiming a lease or modifying live data.</summary>
    /// <param name="connection">Open runtime connection, owned by the caller.</param>
    /// <returns>Completes after verifying ordered migration history and all application tables.</returns>
    /// <remarks>Used before startup and by the non-serving deployment preflight. No migration is applied here.</remarks>
    /// <exception cref="InvalidOperationException">Incompatible history or missing runtime privileges.</exception>
    /// <example><code>await PostgreSqlHostStorage.VerifyAsync(probe);</code></example>
    internal static async Task VerifyAsync(NpgsqlConnection connection)
    {
        await using var model = new AdminbotDbContext(new DbContextOptionsBuilder<AdminbotDbContext>()
            .UseNpgsql(connection).Options);
        var expected = model.Database.GetMigrations().ToArray();
        if (expected.Length == 0 || !expected.SequenceEqual(await model.Database.GetAppliedMigrationsAsync()))
            throw new InvalidOperationException("PostgreSQL schema history mismatch.");
        // PostgreSQL may reorder WHERE clauses. Only invoke type-specific privilege functions
        // inside their CASE arm; applying a sequence check to a table raises SQLSTATE 42809.
        await using var check = new NpgsqlCommand("""
            SELECT count(*) FILTER (WHERE relkind='r') = 55
               AND count(*) FILTER (WHERE relkind='S') = 31
               AND bool_and(CASE relkind
                   WHEN 'S' THEN has_sequence_privilege(oid,'USAGE')
                   WHEN 'r' THEN has_table_privilege(oid,'SELECT') AND has_table_privilege(oid,'INSERT')
                       AND has_table_privilege(oid,'UPDATE') AND has_table_privilege(oid,'DELETE')
                   ELSE true END)
            FROM pg_catalog.pg_class WHERE relnamespace='app'::regnamespace AND relname <> '__EFMigrationsHistory'
            """, connection);
        if (await check.ExecuteScalarAsync() is not true)
            throw new InvalidOperationException("Incomplete PostgreSQL runtime privileges.");
    }

    /// <summary>Shared PostgreSQL source for the log queue, wallet and workflow stores.</summary>
    internal NpgsqlDataSource Source { get; } = source ?? throw new ArgumentNullException(nameof(source));

    /// <summary>Opens a complete, rewindable archive or throws without acknowledging the durable request.</summary>
    internal Func<CancellationToken, Task<Stream>> OpenBackupAsync { get; } =
        openBackupAsync ?? throw new ArgumentNullException(nameof(openBackupAsync));

    /// <summary>Workflow compatibility model; never runs SQLite migrations against the shared database.</summary>
    internal DbContextOptions<UserDbContext> WorkflowOptions { get; } =
        new DbContextOptionsBuilder<UserDbContext>().UseNpgsql(source).Options;

    /// <summary>Global credential and wallet view of the same database, independent of bot state.</summary>
    internal DbContextOptions<CredentialsDbContext> ProfileOptions { get; } =
        new DbContextOptionsBuilder<CredentialsDbContext>().UseNpgsql(source).Options;

    /// <summary>Fences a second host and rejects unknown schema histories before starting any service.</summary>
    /// <returns>Exclusive session to dispose only after the host and all receivers have drained.</returns>
    /// <remarks>Legacy static store entry points share this binding. The fixed lock is database-local, not tenant-local.</remarks>
    /// <exception cref="InvalidOperationException">Another host holds the lease or the schema is not current.</exception>
    /// <example><code>await using var lease = await storage.AcquireAsync();</code></example>
    internal async Task<Lease> AcquireAsync()
    {
        var connection = await Source.OpenConnectionAsync();
        try
        {
            await using var guard = new NpgsqlCommand("SELECT pg_try_advisory_lock(72314810601)", connection);
            if (await guard.ExecuteScalarAsync() is not true)
                throw new InvalidOperationException("PostgreSQL host lease unavailable.");
            await VerifyAsync(connection);
            if (Interlocked.CompareExchange(ref UserDbContext.RuntimeSource, Source, null) != null)
                throw new InvalidOperationException("Storage is already bound.");
            return new Lease(connection);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>Keeps the advisory lock on its own session until all operations have stopped.</summary>
    /// <param name="connection">Exclusive non-multiplexed session holding the host lock.</param>
    internal sealed class Lease(NpgsqlConnection connection) : IAsyncDisposable
    {
        /// <summary>Checks ownership on the original session. Never reconnect to recreate an uncertain lease.</summary>
        /// <param name="token">Host stopping token; normal shutdown cancels this loop before unlock.</param>
        /// <returns>Completes on cancellation, faults on session loss so the host stops serving.</returns>
        /// <remarks>A fixed two-second query timeout bounds failure detection even on a half-open connection.</remarks>
        internal async Task WatchAsync(CancellationToken token)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            while (await timer.WaitForNextTickAsync(token))
            {
                await using var probe = new NpgsqlCommand("""
                    SELECT EXISTS(SELECT FROM pg_locks WHERE locktype='advisory' AND pid=pg_backend_pid()
                      AND granted AND objsubid=1 AND classid=(72314810601 >> 32)::oid
                      AND objid=(72314810601 & 4294967295)::oid)
                    """, connection) { CommandTimeout = 2 };
                if (await probe.ExecuteScalarAsync(token) is not true)
                    throw new InvalidOperationException("PostgreSQL lease lost.");
            }
        }

        /// <summary>Unbinds legacy factories and releases the server lock before returning the connection.</summary>
        /// <returns>Completes after the connection is closed, including on unlock failure.</returns>
        public async ValueTask DisposeAsync()
        {
            Interlocked.Exchange(ref UserDbContext.RuntimeSource, null);
            await using var session = connection;
            if (session.State != System.Data.ConnectionState.Open) return;
            await using var unlock = new NpgsqlCommand("SELECT pg_advisory_unlock(72314810601)", session);
            await unlock.ExecuteNonQueryAsync();
        }
    }
}
