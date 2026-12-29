namespace Adminbot.Hosting;

/// <summary>Stops all intake when the dedicated lock session is lost, without ever reacquiring in place.</summary>
/// <param name="lease">Dedicated advisory session acquired before DI graph construction.</param>
/// <param name="lifetime">Single host lifecycle, including all payment workers and Telegram receivers.</param>
/// <param name="log">Operational category; never record a connection string or raw server response.</param>
/// <remarks>Systemd must stop the old process before attempting any replacement. Never switch to SQLite on a disconnect.</remarks>
internal sealed class PostgreSqlLeaseMonitor(PostgreSqlHostStorage.Lease lease, IHostApplicationLifetime lifetime,
    ILogger<PostgreSqlLeaseMonitor> log) : BackgroundService
{
    /// <summary>Monitors only the original lock owner until normal service shutdown or the first failure.</summary>
    /// <param name="stoppingToken">Shutdown signal issued by the application host.</param>
    /// <returns>Completes after cancellation or a nonzero shutdown request on lost ownership.</returns>
    /// <remarks>No automatic reconnect, migration or business retries. Existing ambiguous effect markers remain durable.</remarks>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await lease.WatchAsync(stoppingToken); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Environment.ExitCode = 1;
            lifetime.StopApplication();
            log.LogCritical("Database ownership lost. Stopping host. ErrorType={ErrorType}", ex.GetType().Name);
        }
    }
}
