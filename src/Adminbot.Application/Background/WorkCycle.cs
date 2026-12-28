namespace Adminbot.Application.Background;

/// <summary>Runs one bounded scan of a use case without giving the scheduler access to entities, messages or credentials.</summary>
/// <param name="stoppingToken">Host stop signal. An interrupted external send must retain its durable attempt fence.</param>
/// <returns>Delay after completion before scanning again; zero requests an immediate catch-up. No work is queued by returning.</returns>
/// <remarks>Implementations resolve the bot and acquire each claim in their own scope. A new scan is not permission to replay effects.</remarks>
/// <example><code>WorkCycle scan = async ct => { await notifications.ProcessOnceAsync(ct); return TimeSpan.FromSeconds(15); };</code></example>
public delegate Task<TimeSpan> WorkCycle(CancellationToken stoppingToken);
