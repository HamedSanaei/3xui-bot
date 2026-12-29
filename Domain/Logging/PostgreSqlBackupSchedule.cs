using System.Text.Json;

namespace Adminbot.Domain.Logging;

/// <summary>Global scheduling metadata in shared Data. No credentials, chat names or dump content.</summary>
/// <param name="Revision">Opaque revision rejecting previously rendered buttons across all owned bots.</param>
/// <param name="Hours">Fixed interval in hours, zero pauses future runs without clearing financial intent.</param>
/// <param name="NextUtc">Next eligible UTC attempt; null only when paused and no manual request is queued.</param>
/// <param name="LastUtc">Last acknowledged document upload, or null until the first success.</param>
/// <param name="Failed">True when the last attempt failed or its result is unknown.</param>
public sealed record BackupTiming(Guid Revision, int Hours, DateTime? NextUtc, DateTime? LastUtc, bool Failed);

/// <summary>Single-host clock for scheduled PostgreSQL archives, shared across owned super-admin panels.</summary>
/// <remarks>Only the process with the application writer lease may edit the file. Never selects a provider or destination.</remarks>
public sealed class PostgreSqlBackupSchedule
{
    /// <summary>Serializes worker claims and revision-checked operator edits in the only admitted process.</summary>
    private readonly object sync = new();
    private readonly string path;
    private readonly TimeProvider clock;
    private BackupTiming state;

    /// <summary>Resumes an existing cadence, or schedules the first archive six hours after activation.</summary>
    /// <param name="directory">Trusted writable shared Data directory, never callback data.</param>
    /// <param name="time">Required UTC clock; use system time outside tests.</param>
    /// <remarks>Malformed metadata aborts startup instead of resetting a paused schedule.</remarks>
    /// <exception cref="InvalidDataException">Persisted timing evidence is invalid.</exception>
    /// <example><code>var schedule = new PostgreSqlBackupSchedule(data, TimeProvider.System);</code></example>
    public PostgreSqlBackupSchedule(string directory, TimeProvider time)
    {
        clock = time;
        path = Path.Combine(directory, "postgresql-backup.json");
        try
        {
            state = JsonSerializer.Deserialize<BackupTiming>(File.ReadAllBytes(path));
            if (state == null || state.Revision == Guid.Empty || state.Hours is not (0 or 1 or 3 or 6 or 12 or 24)
                || (state.Hours != 0 && state.NextUtc == null)
                || state.NextUtc is { Kind: not DateTimeKind.Utc } || state.LastUtc is { Kind: not DateTimeKind.Utc })
                throw new InvalidDataException("Invalid backup schedule.");
        }
        catch (FileNotFoundException)
        {
            Save(new(Guid.NewGuid(), 6, UtcNow.AddHours(6), null, false));
        }
    }

    /// <summary>UTC scheduling instant independent of the server time zone.</summary>
    private DateTime UtcNow => clock.GetUtcNow().UtcDateTime;

    /// <summary>Immutable current schedule for authorized operators only.</summary>
    public BackupTiming Current { get { lock (sync) return state; } }

    /// <summary>Sets the interval, pauses, or queues a single immediate archive without changing the interval.</summary>
    /// <param name="revision">Exact revision displayed by this owned admin panel.</param>
    /// <param name="action">Closed action: a permitted interval in hours, zero or now.</param>
    /// <returns>True only for a durable change. Stale, replayed or unknown actions return false.</returns>
    /// <remarks>Caller must authorize a private owned super-admin. No file is sent to that chat.</remarks>
    /// <example><code>schedule.Change(panel.Revision, "6");</code></example>
    public bool Change(Guid revision, string action)
    {
        lock (sync)
        {
            if (revision != state.Revision || action is not ("now" or "0" or "1" or "3" or "6" or "12" or "24")) return false;
            var hours = action == "now" ? state.Hours : int.Parse(action, System.Globalization.CultureInfo.InvariantCulture);
            Save(state with { Revision = Guid.NewGuid(), Hours = hours,
                NextUtc = action == "now" ? UtcNow : hours == 0 ? null : UtcNow.AddHours(hours) });
            return true;
        }
    }

    /// <summary>Reserves the next due archive before opening a dump or making a Telegram call.</summary>
    /// <returns>Claim revision or null when paused or not due. Only the dispatcher's single worker may consume it.</returns>
    /// <remarks>Persist a fifteen-minute recovery delay before I/O so restart loops cannot continuously upload.</remarks>
    internal Guid? Claim()
    {
        lock (sync)
        {
            if (!(state.NextUtc <= UtcNow)) return null;
            Save(state with { NextUtc = UtcNow.AddMinutes(15), Failed = true });
            return state.Revision;
        }
    }

    /// <summary>Records successful upload and starts the next interval without overwriting a newer admin choice.</summary>
    /// <param name="revision">Exact claim revision captured before the dump.</param>
    /// <remarks>Failure leaves the persisted retry deadline. This never touches settlement or wallet records.</remarks>
    internal void Delivered(Guid revision)
    {
        lock (sync)
        {
            var now = UtcNow;
            Save(state with { LastUtc = now, Failed = false, NextUtc = revision != state.Revision
                ? state.NextUtc : state.Hours == 0 ? null : now.AddHours(state.Hours) });
        }
    }

    /// <summary>Flushes to an exclusive sibling before replacing the active metadata and publishing in memory.</summary>
    /// <param name="next">Validated, non-secret scheduling snapshot.</param>
    /// <remarks>Does not rewrite configuration.json or release files. A failed write retains the previous state.</remarks>
    private void Save(BackupTiming next)
    {
        var tmp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, next);
                output.Flush(true);
            }
            File.Move(tmp, path, overwrite: true);
            state = next;
        }
        finally { File.Delete(tmp); }
    }
}
