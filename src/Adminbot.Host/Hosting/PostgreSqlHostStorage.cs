using Adminbot.Persistence.PostgreSql;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Adminbot.Hosting;

/// <summary>Binds the single host to one pre-migrated app schema for isolated rehearsals.</summary>
/// <param name="source">Required private Npgsql pool owned and disposed by the caller after shutdown.</param>
/// <param name="openBackupAsync">Required snapshot producer for this same database; caller of the delegate disposes the stream.</param>
/// <remarks>No environment, shared JSON or connection string fallback selects this path. This is not a live cutover.</remarks>
internal sealed class PostgreSqlHostStorage(NpgsqlDataSource source, Func<CancellationToken, Task<Stream>> openBackupAsync)
{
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
    internal async Task<IAsyncDisposable> AcquireAsync()
    {
        var connection = await Source.OpenConnectionAsync();
        try
        {
            await using var guard = new NpgsqlCommand("SELECT pg_try_advisory_lock(72314810601)", connection);
            if (await guard.ExecuteScalarAsync() is not true)
                throw new InvalidOperationException("PostgreSQL host lease unavailable.");
            await using var model = new AdminbotDbContext(new DbContextOptionsBuilder<AdminbotDbContext>()
                .UseNpgsql(connection).Options);
            var expected = model.Database.GetMigrations().ToArray();
            if (expected.Length == 0 || !expected.SequenceEqual(await model.Database.GetAppliedMigrationsAsync()))
                throw new InvalidOperationException("PostgreSQL schema history mismatch.");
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
    private sealed class Lease(NpgsqlConnection connection) : IAsyncDisposable
    {
        /// <summary>Unbinds legacy factories and releases the server lock before returning the connection.</summary>
        /// <returns>Completes after the connection is closed, including on unlock failure.</returns>
        public async ValueTask DisposeAsync()
        {
            Interlocked.Exchange(ref UserDbContext.RuntimeSource, null);
            await using var session = connection;
            await using var unlock = new NpgsqlCommand("SELECT pg_advisory_unlock(72314810601)", session);
            await unlock.ExecuteNonQueryAsync();
        }
    }
}
