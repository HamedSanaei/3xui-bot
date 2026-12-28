using Adminbot.Domain;
using Adminbot.Domain.Background;
using Adminbot.Persistence.Background;
using Adminbot.Workers;
using Adminbot.Services.TelegramEndpoints;
using Microsoft.EntityFrameworkCore;

/// <summary>Bounded users.db diagnostic retention and conservative SQLite maintenance.</summary>
/// <remarks>Never deletes financial, order, wallet, referral, trial, XUI operation, bot-state or reminder-cycle tables.
/// Existing feature-specific outbox retention remains authoritative. Full VACUUM and auto-vacuum conversion are offline operator actions.</remarks>
public sealed class DatabaseCleanupService : BackgroundService
{
    /// <summary>Immutable-options factory; each batch owns its context and releases the writer before the next batch.</summary>
    private readonly UserDbContextFactory _factory;
    /// <summary>Existing inbox retention owner, shared with hourly scheduler maintenance.</summary>
    private readonly TelegramUpdateInboxStore _inbox;
    /// <summary>Startup configuration, enabled only by an explicit DatabaseCleanup section.</summary>
    private readonly DatabaseCleanupOptions _options;
    /// <summary>Standard application logger; routine scans stay Debug to avoid Telegram noise.</summary>
    private readonly ILogger<DatabaseCleanupService> _logger;
    /// <summary>Serializes manual/test and hosted scan entry without overlapping cleanup lifetimes.</summary>
    private readonly SemaphoreSlim _scan = new(1, 1);

    /// <summary>Creates a cleanup worker without reading, pruning or compacting any database.</summary>
    /// <param name="factory">Required users.db factory, never the credentials database.</param>
    /// <param name="inbox">Existing bot-scoped inbox owner with protected receipt predicates.</param>
    /// <param name="configuration">Startup application configuration; no configuration file is rewritten.</param>
    /// <param name="logger">Standard local/operational logger; no secrets or SQL values are logged.</param>
    /// <remarks>Hosting begins only after application migrations. No schema changes or financial workers are invoked.</remarks>
    /// <exception cref="ArgumentException">Enabled configuration bounds are invalid.</exception>
    public DatabaseCleanupService(UserDbContextFactory factory, TelegramUpdateInboxStore inbox,
        AppConfig configuration, ILogger<DatabaseCleanupService> logger)
    {
        _factory = factory; _inbox = inbox; _options = configuration.DatabaseCleanup ?? new(); _logger = logger;
        _options.Validate();
    }

    /// <summary>Runs delayed, configuration-driven cleanup independently of Telegram handlers.</summary>
    /// <param name="stoppingToken">Hosted lifetime; cancellation stops scheduling and future batches.</param>
    /// <returns>A task completing when disabled or the host shuts down.</returns>
    /// <remarks>The serial scheduler observes the initial delay and full configured interval even after a failed scan.</remarks>
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled) return Task.CompletedTask;
        return WorkerLoop.RunAsync(async ct =>
        {
            var counts = await RunOnceAsync(ct);
            _logger.LogDebug("users.db disposable retention finished. Inbox={Inbox} Payloads={Payloads} History={History} Alerts={Alerts}",
                counts["inbox"], counts["payloads"], counts["history"], counts["alerts"]);
            return _options.Interval;
        }, ex =>
        {
            _logger.LogWarning("users.db diagnostic cleanup deferred. ExceptionType={ExceptionType}", ex.GetType().Name);
            return _options.Interval;
        }, stoppingToken, _options.InitialDelay);
    }

    /// <summary>Prunes only allowlisted disposable records, preserving permanent deduplication and current-operation evidence.</summary>
    /// <param name="token">Local scan cancellation; no external API or wallet mutation occurs.</param>
    /// <returns>Payload-free removal counts; disabled/concurrent scans return zero counts without writes.</returns>
    /// <remarks>Each table has independent batch limits. Endpoint history keeps the latest twenty and the current
    /// operation. Only old complete, fully acknowledged broadcasts and expired daily keys are disposable. Uncertain jobs remain.</remarks>
    /// <example><code>var counts = await cleanup.RunOnceAsync(shutdownToken);</code></example>
    public async Task<IReadOnlyDictionary<string, int>> RunOnceAsync(CancellationToken token)
    {
        var counts = new Dictionary<string, int>
        {
            ["inbox"] = 0, ["payloads"] = 0, ["history"] = 0, ["alerts"] = 0, ["broadcasts"] = 0, ["daily"] = 0
        };
        if (!_options.Enabled || !await _scan.WaitAsync(0, token)) return counts;
        try
        {
            var cutoff = DateTime.UtcNow.AddDays(-_options.RetentionDays);
            var payloadCutoff = DateTime.UtcNow.AddDays(-_options.PayloadRetentionDays);
            counts["payloads"] = await BatchesAsync(async (db, ct) =>
            {
                var query = db.TelegramUpdateInbox.Where(x => x.Payload != null && x.CompletedAtUtc < payloadCutoff &&
                    (x.Status == "completed" || x.Status == "completed_with_error" || x.Status == "completed_with_review"));
                var ids = await query.OrderBy(x => x.Sequence).Select(x => x.Sequence).Take(_options.BatchSize).ToArrayAsync(ct);
                return ids.Length == 0 ? 0 : await query.Where(x => ids.Contains(x.Sequence))
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Payload, (string)null), ct);
            }, token);
            counts["inbox"] = await _inbox.PruneAsync(token);
            counts["alerts"] = await BatchesAsync(async (db, ct) =>
            {
                var query = db.TelegramEndpointAlerts.Where(x => x.Status == TelegramEndpointAlertStatus.Delivered &&
                    x.DeliveredAtUtc < cutoff && x.ClaimId == null && x.LeaseUntilUtc == null &&
                    db.TelegramEndpointAlertReceipts.Any(r => r.IncidentKey == x.IncidentKey));
                var ids = await query.OrderBy(x => x.Id).Select(x => x.Id).Take(_options.BatchSize).ToArrayAsync(ct);
                return ids.Length == 0 ? 0 : await query.Where(x => ids.Contains(x.Id)).ExecuteDeleteAsync(ct);
            }, token);
            counts["history"] = await BatchesAsync(async (db, ct) =>
            {
                var query = db.TelegramEndpointHistory.Where(x => x.CreatedAtUtc < cutoff &&
                    !db.TelegramEndpointStates.Any(s => s.BotId == x.BotId && s.TelegramBotId == x.TelegramBotId && s.OperationId == x.OperationId) &&
                    db.TelegramEndpointHistory.Where(h => h.BotId == x.BotId && h.TelegramBotId == x.TelegramBotId && h.Id > x.Id)
                        .OrderBy(h => h.Id).Skip(19).Any());
                var ids = await query.OrderBy(x => x.Id).Select(x => x.Id).Take(_options.BatchSize).ToArrayAsync(ct);
                return ids.Length == 0 ? 0 : await query.Where(x => ids.Contains(x.Id)).ExecuteDeleteAsync(ct);
            }, token);
            counts["broadcasts"] = await BatchesAsync(async (db, ct) =>
            {
                var query = db.Set<BroadcastJob>().Where(x => x.CompletedAtUtc < cutoff && x.Processed == x.Total &&
                    x.SendStartedAtUtc == null && x.Uncertain == 0 && !x.SummaryUncertain);
                var ids = await query.OrderBy(x => x.CompletedAtUtc).Select(x => x.Id).Take(_options.BatchSize).ToArrayAsync(ct);
                return ids.Length == 0 ? 0 : await query.Where(x => ids.Contains(x.Id)).ExecuteDeleteAsync(ct);
            }, token);
            // Use the earlier UTC day: even at the Tehran date boundary a current key cannot be pruned.
            var expiredDay = DateOnly.FromDateTime(cutoff).DayNumber;
            counts["daily"] = await BatchesAsync(async (db, ct) =>
            {
                var query = db.Set<DailyReminderReceipt>().Where(x => x.IranDay < expiredDay)
                    .OrderBy(x => x.IranDay).ThenBy(x => x.BotId).ThenBy(x => x.UserId).ThenBy(x => x.ClientId)
                    .Take(_options.BatchSize);
                return await query.AnyAsync(ct) ? await query.ExecuteDeleteAsync(ct) : 0;
            }, token);
            if (_options.MaintenanceEnabled) await MaintainAsync(token);
            return counts;
        }
        finally { _scan.Release(); }
    }

    /// <summary>Releases SQLite context/write ownership between bounded batches.</summary>
    /// <param name="batch">Safe allowlisted read-then-conditional mutation; no external or financial action is allowed.</param>
    /// <param name="token">Cancellation checked before every batch.</param>
    /// <returns>Affected rows capped by BatchSize times MaxBatchesPerTable.</returns>
    /// <remarks>Each scheduled batch has a fresh context. An empty batch takes no write turn. SQLite arbitrates concurrent instances.</remarks>
    /// <example><code>var removed = await BatchesAsync(batch, token); // The delegate selects bounded keys and rechecks its predicates.</code></example>
    private Task<int> BatchesAsync(Func<UserDbContext, CancellationToken, Task<int>> batch, CancellationToken token) =>
        WorkerLoop.DrainAsync(_options.MaxBatchesPerTable, cancel => SqliteOperation.RunAsync(async ct =>
        {
            await using var db = _factory.CreateDbContext();
            return await batch(db, ct);
        }, cancel), token);

    /// <summary>Maintains SQLite files only. PostgreSQL vacuum and checkpoint policy belong to the server.</summary>
    /// <param name="token">Host cancellation checked before local maintenance commands.</param>
    /// <returns>A task completing after local maintenance; busy readers remain active and WAL files are never deleted manually.</returns>
    /// <remarks>Does not run full VACUUM, change journal/durability settings, or convert auto_vacuum on a live database.
    /// Databases with auto_vacuum=NONE require one explicit offline compaction; see docs/database-cleanup.md.</remarks>
    private async Task MaintainAsync(CancellationToken token)
    {
        await using var db = _factory.CreateDbContext();
        if (!db.Database.IsSqlite()) return;
        await db.Database.OpenConnectionAsync(token);
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandTimeout = 2;
        command.CommandText = "PRAGMA auto_vacuum;";
        if (Convert.ToInt32(await command.ExecuteScalarAsync(token)) == 2)
        {
            command.CommandText = $"PRAGMA incremental_vacuum({_options.BatchSize});";
            await using var vacuum = await command.ExecuteReaderAsync(token);
            while (await vacuum.ReadAsync(token)) { }
        }
        // Checkpoint after reclamation so its smaller logical page count can reach the main file in
        // this scan. PASSIVE never forces/truncates a WAL that an active reader still needs.
        command.CommandText = "PRAGMA wal_checkpoint(PASSIVE);";
        await using (var reader = await command.ExecuteReaderAsync(token))
            while (await reader.ReadAsync(token)) { }
    }
}
