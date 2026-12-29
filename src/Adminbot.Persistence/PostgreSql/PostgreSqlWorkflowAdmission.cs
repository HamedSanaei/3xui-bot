using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Adminbot.Persistence.PostgreSql;

/// <summary>Preserves immediate admission for legacy workflow transactions that read before reserving work.</summary>
/// <remarks>Only the transitional workflow projection uses this barrier. A fresh READ COMMITTED statement
/// after the wait sees the previous reservation, including capacity checks where no row exists to lock.
/// The narrower wallet, audit and migration contexts do not participate. Never retry a transaction here.</remarks>
public sealed class PostgreSqlWorkflowAdmission : DbTransactionInterceptor
{
    /// <summary>Stateless interceptor shared across short-lived workflow contexts.</summary>
    public static readonly PostgreSqlWorkflowAdmission Instance = new();

    /// <summary>Separate two-integer lock space from the host and financial event bigint keys.</summary>
    private const string Acquire = "SELECT pg_advisory_xact_lock(72314, 810602)";

    /// <summary>Admits a synchronous workflow transaction before the first business query.</summary>
    /// <param name="connection">Open workflow connection owned by EF, never a profile connection.</param>
    /// <param name="eventData">Provider metadata; no identifiers are logged.</param>
    /// <param name="result">Just-started transaction; the lock ends with this transaction.</param>
    /// <returns>The original transaction after admission. Acquisition failure aborts it.</returns>
    /// <remarks>EF has not yet taken ownership when this interceptor runs; dispose on failure.</remarks>
    public override DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        try
        {
            using var command = connection.CreateCommand();
            command.Transaction = result;
            command.CommandText = Acquire;
            command.ExecuteNonQuery();
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    /// <summary>Waits asynchronously for the workflow writer turn without admitting a stale snapshot.</summary>
    /// <param name="connection">Required open server connection from the workflow projection.</param>
    /// <param name="eventData">EF transaction metadata, not business data.</param>
    /// <param name="result">Just-started transaction from the server provider.</param>
    /// <param name="cancellationToken">Cancels waiting before any business operation is attempted.</param>
    /// <returns>Same transaction with admission held until commit, rollback or disposal.</returns>
    /// <remarks>A failed or cancelled lock request closes the transaction; no external effects are retried.</remarks>
    public override async ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection,
        TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = result;
            command.CommandText = Acquire;
            await command.ExecuteNonQueryAsync(cancellationToken);
            return result;
        }
        catch
        {
            await result.DisposeAsync();
            throw;
        }
    }
}
