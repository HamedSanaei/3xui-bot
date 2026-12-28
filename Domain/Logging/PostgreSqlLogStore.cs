using Npgsql;

namespace Adminbot.Domain.Logging;

/// <summary>PostgreSQL audit queue and backup barrier in app, separate from wallet and delivery settlement.</summary>
/// <param name="source">Host-owned data source for the same migrated database, never a fallback SQLite file.</param>
/// <remarks>Uses the existing status numbers and UTC tick fields. The host owns the exclusive startup lease.
/// Operations never talk to Telegram, settle an invoice or repeat the originating financial event.</remarks>
internal sealed class PostgreSqlLogStore(NpgsqlDataSource source) : ITelegramLogStore
{
    /// <summary>Retain the first known fallback route even when another bot requests the next backup.</summary>
    private const string Request = """
        INSERT INTO app.database_backup_state AS b (id,requested,covered,bot_id,channel_id)
        VALUES (1,1,0,@bot,@backup)
        ON CONFLICT (id) DO UPDATE SET requested=b.requested+1,
          bot_id=coalesce(nullif(b.bot_id,''),excluded.bot_id),
          channel_id=coalesce(nullif(b.channel_id,''),excluded.channel_id)
        """;

    /// <inheritdoc/>
    /// <remarks>One statement commits a payment log and generation together; ordinary HTML has no backup effect.</remarks>
    public async Task<long> EnqueueAsync(TelegramLogOutboxItem item)
    {
        const string insert = """
            INSERT INTO app.telegram_log_outbox
              (created_at_utc_ticks,priority,delivery_kind,bot_id,logger_channel_id,backup_channel_id,
               message,attempt_count,next_attempt_at_utc_ticks,status)
            VALUES (@created,@priority,@kind,@bot,@logger,@backup,@message,@attempt,@next,@status)
            RETURNING id
            """;
        await using var command = source.CreateCommand(item.DeliveryKind == TelegramLogDeliveryKind.Payment
            ? $"WITH intent AS ({Request} RETURNING id) {insert}" : insert);
        command.Parameters.AddWithValue("created", item.CreatedAtUtc.Ticks);
        command.Parameters.AddWithValue("priority", (int)item.Priority);
        command.Parameters.AddWithValue("kind", (int)item.DeliveryKind);
        command.Parameters.AddWithValue("bot", item.BotId);
        command.Parameters.AddWithValue("logger", item.LoggerChannelId);
        command.Parameters.AddWithValue("backup", item.BackupChannelId);
        command.Parameters.AddWithValue("message", item.Message);
        command.Parameters.AddWithValue("attempt", item.AttemptCount);
        command.Parameters.AddWithValue("next", item.NextAttemptAtUtc.Ticks);
        command.Parameters.AddWithValue("status", (int)item.Status);
        return (long)await command.ExecuteScalarAsync();
    }

    /// <inheritdoc/>
    public async Task RequestBackupAsync(string botId, string backupChannelId)
    {
        await using var command = source.CreateCommand(Request);
        command.Parameters.AddWithValue("bot", botId ?? "");
        command.Parameters.AddWithValue("backup", backupChannelId ?? "");
        await command.ExecuteNonQueryAsync();
    }

    /// <inheritdoc/>
    public Task<int> ResetAllSendingAsync(DateTime nowUtc) => UpdateAsync("""
        UPDATE app.telegram_log_outbox SET status=0, next_attempt_at_utc_ticks=$1, last_error='lease reset at startup'
        WHERE status=1
        """, nowUtc.Ticks);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<TelegramLogOutboxItem>> LoadCandidatesAsync(DateTime nowUtc, int limit = 96)
    {
        await UpdateAsync("""
            UPDATE app.telegram_log_outbox SET status=0, next_attempt_at_utc_ticks=$1, last_error='lease expired'
            WHERE status=1 AND lease_until_utc_ticks < $1
            """, nowUtc.Ticks);
        await using var command = source.CreateCommand("""
            SELECT id, created_at_utc_ticks, priority, delivery_kind, bot_id, logger_channel_id, backup_channel_id,
                   message, attempt_count, next_attempt_at_utc_ticks, last_error, status, lease_until_utc_ticks,
                   last_attempt_at_utc_ticks
            FROM app.telegram_log_outbox WHERE status=0 AND next_attempt_at_utc_ticks <= $1
            ORDER BY priority DESC, id LIMIT $2
            """);
        command.Parameters.Add(new NpgsqlParameter<long> { TypedValue = nowUtc.Ticks });
        command.Parameters.Add(new NpgsqlParameter<int> { TypedValue = limit });
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<TelegramLogOutboxItem>();
        while (await reader.ReadAsync())
            rows.Add(new(reader.GetInt64(0), new DateTime(reader.GetInt64(1), DateTimeKind.Utc),
                (TelegramLogDeliveryKind)reader.GetInt32(2), (TelegramLogDeliveryKind)reader.GetInt32(3),
                reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetString(7),
                reader.GetInt32(8), new DateTime(reader.GetInt64(9), DateTimeKind.Utc),
                reader.IsDBNull(10) ? null : reader.GetString(10), (TelegramLogOutboxStatus)reader.GetInt32(11),
                reader.IsDBNull(12) ? null : new DateTime(reader.GetInt64(12), DateTimeKind.Utc),
                reader.IsDBNull(13) ? null : new DateTime(reader.GetInt64(13), DateTimeKind.Utc)));
        return rows;
    }

    /// <inheritdoc/>
    public async Task<bool> ClaimAsync(long id, int attempt, DateTime leaseUntilUtc, DateTime nowUtc) =>
        await UpdateAsync("""
            UPDATE app.telegram_log_outbox SET status=1, attempt_count=$2, next_attempt_at_utc_ticks=$3,
                lease_until_utc_ticks=$3, last_attempt_at_utc_ticks=$4
            WHERE id=$1 AND status=0 AND next_attempt_at_utc_ticks <= $4
            """, id, attempt, leaseUntilUtc.Ticks, nowUtc.Ticks) == 1;

    /// <inheritdoc/>
    public Task AcknowledgeAsync(long id) =>
        UpdateAsync("DELETE FROM app.telegram_log_outbox WHERE id=$1 AND status=1", id);

    /// <inheritdoc/>
    public Task FailAsync(long id, DateTime nextAttemptUtc, string error, DateTime nowUtc, bool deadLetter) =>
        UpdateAsync("""
            UPDATE app.telegram_log_outbox SET status=$2, next_attempt_at_utc_ticks=$3, last_error=$4, last_attempt_at_utc_ticks=$5
            WHERE id=$1 AND status=1
            """, id, deadLetter ? 2 : 0, nextAttemptUtc.Ticks, error is { Length: > 1000 } ? error[..1000] : error ?? "", nowUtc.Ticks);

    /// <inheritdoc/>
    public async Task<(int Pending, int DeadLetter)> GetCountsAsync()
    {
        await using var command = source.CreateCommand("""
            SELECT count(*) FILTER (WHERE status=0), count(*) FILTER (WHERE status=2) FROM app.telegram_log_outbox
            """);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return (checked((int)reader.GetInt64(0)), checked((int)reader.GetInt64(1)));
    }

    /// <inheritdoc/>
    public Task<int> PurgeDeadLettersAsync(DateTime cutoffUtc) =>
        UpdateAsync("DELETE FROM app.telegram_log_outbox WHERE status=2 AND created_at_utc_ticks < $1", cutoffUtc.Ticks);

    /// <inheritdoc/>
    public Task CheckpointAsync() => Task.CompletedTask;

    /// <inheritdoc/>
    public async Task<(long Requested, long Covered, string BotId, string ChannelId)> ReadBackupAsync()
    {
        await using var command = source.CreateCommand("""
            SELECT requested, covered, bot_id, channel_id FROM app.database_backup_state WHERE id=1
            """);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return (0, 0, "", "");
        return (reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3));
    }

    /// <inheritdoc/>
    public Task CoverBackupAsync(long generation) => UpdateAsync("""
        UPDATE app.database_backup_state SET covered=greatest(covered,$1) WHERE id=1 AND requested >= $1
        """, generation);

    /// <summary>Runs one short parameterized audit command without recording values or enabling replay.</summary>
    /// <param name="sql">Fixed internal statement containing only positional placeholders.</param>
    /// <param name="values">Required non-null typed values in placeholder order, never for diagnostics.</param>
    /// <returns>Rows changed by the command, zero for a lost claim.</returns>
    /// <remarks>Only audit and generation state may be changed. No application settlement retries.</remarks>
    /// <example><code>await UpdateAsync(sql, logId);</code></example>
    private async Task<int> UpdateAsync(string sql, params object[] values)
    {
        await using var command = source.CreateCommand(sql);
        foreach (var value in values) command.Parameters.Add(new NpgsqlParameter { Value = value });
        return await command.ExecuteNonQueryAsync();
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
