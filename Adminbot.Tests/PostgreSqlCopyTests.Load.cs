using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Npgsql;
using Xunit;

public sealed partial class PostgreSqlCopyTests
{
    /// <summary>Compares prepared indexed reads and durable contended counter writes on two disposable copies.</summary>
    /// <param name="root">Already verified Linux cluster directory containing the pristine reverse export.</param>
    /// <param name="connection">Private single-use Unix socket connection, never an operator connection string.</param>
    /// <returns>Completes when each update count is exact and aggregate timing metrics are written privately.</returns>
    /// <remarks>Reads never return personal fields to the runner. Only an independent lab counter is updated;
    /// no financial or application row is touched. Neither engine runs the bot or sends a notification.</remarks>
    private static async Task MeasureAsync(string root, string connection)
    {
        var sqlite = $"Data Source={root}/before/credentials.db;Mode=ReadWrite;Pooling=False";
        var sample = new List<(long Id, long Balance)>();
        using (var origin = new SqliteConnection(sqlite))
        {
            origin.Open();
            using var command = origin.CreateCommand();
            command.CommandText = "SELECT TelegramUserId, AccountBalance FROM Users ORDER BY TelegramUserId LIMIT 512";
            using var reader = command.ExecuteReader();
            while (reader.Read()) sample.Add((reader.GetInt64(0), reader.GetInt64(1)));
        }
        Assert.NotEmpty(sample);
        var metrics = new List<object>();
        foreach (var postgres in new[] { false, true })
        {
            DbConnection Open() => postgres ? new NpgsqlConnection(connection) : new SqliteConnection(sqlite);
            using var observer = Open();
            observer.Open();
            using var check = observer.CreateCommand();
            var counter = postgres ? "app.lab_probe" : "lab_probe";
            if (!postgres)
            {
                check.CommandText = "PRAGMA journal_mode=WAL";
                Assert.Equal("wal", check.ExecuteScalar());
            }
            else
            {
                check.CommandText = "SELECT current_setting('fsync')='on' AND current_setting('synchronous_commit')='on'";
                Assert.Equal(true, check.ExecuteScalar());
            }
            check.CommandText = $"CREATE TABLE {counter} (id bigint PRIMARY KEY, turns bigint NOT NULL)";
            check.ExecuteNonQuery();
            check.CommandText = $"INSERT INTO {counter} VALUES(1,0)";
            check.ExecuteNonQuery();
            long written = 0;
            foreach (var write in new[] { false, true })
            foreach (var clients in new[] { 1, 8 })
            {
                var count = write ? 100 : 1000;
                using var ready = new CountdownEvent(clients);
                using var start = new ManualResetEventSlim(false);
                // SQLite I/O is synchronous. Dedicated threads keep queue scheduling out of the comparison.
                var workers = Enumerable.Range(0, clients).Select(worker => Task.Factory.StartNew(() =>
                {
                    using var db = Open();
                    db.Open();
                    using var sql = db.CreateCommand();
                    if (!postgres)
                    {
                        sql.CommandText = "PRAGMA synchronous=FULL";
                        sql.ExecuteNonQuery();
                    }
                    sql.CommandText = write ? $"UPDATE {counter} SET turns=turns+1 WHERE id=@id" :
                        postgres ? "SELECT account_balance_toman FROM app.users WHERE telegram_user_id=@id" :
                        "SELECT AccountBalance FROM Users WHERE TelegramUserId=@id";
                    var id = sql.CreateParameter();
                    id.ParameterName = "id";
                    id.Value = 1L;
                    sql.Parameters.Add(id);
                    sql.Prepare();
                    var ticks = new long[count];
                    for (var i = -5; i < count; i++)
                    {
                        if (i == 0)
                        {
                            ready.Signal();
                            Assert.True(start.Wait(TimeSpan.FromSeconds(20)));
                        }
                        var key = sample[(worker * 137 + i + 5) % sample.Count];
                        id.Value = write ? 1L : key.Id;
                        var before = Stopwatch.GetTimestamp();
                        if (write) Assert.Equal(1, sql.ExecuteNonQuery());
                        else Assert.True(sql.ExecuteScalar() is long balance && balance == key.Balance);
                        if (i >= 0) ticks[i] = Stopwatch.GetTimestamp() - before;
                    }
                    return ticks;
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
                var complete = ready.Wait(TimeSpan.FromSeconds(15));
                var clock = Stopwatch.StartNew();
                start.Set();
                var results = await Task.WhenAll(workers);
                clock.Stop();
                Assert.True(complete);
                var sorted = results.SelectMany(x => x).Order().ToArray();
                double Milliseconds(int percentile) =>
                    Math.Round(1000d * sorted[sorted.Length * percentile / 100 - 1] / Stopwatch.Frequency, 4);
                if (write) written += (count + 5) * clients;
                check.CommandText = $"SELECT turns FROM {counter} WHERE id=1";
                Assert.Equal(written, check.ExecuteScalar());
                metrics.Add(new
                {
                    postgres, write, clients, operations = sorted.Length,
                    rate = Math.Round(sorted.Length / clock.Elapsed.TotalSeconds),
                    p50 = Milliseconds(50), p95 = Milliseconds(95), p99 = Milliseconds(99)
                });
            }
        }
        await using var output = File.Open(Path.Combine(root, "metrics.json"), FileMode.CreateNew, FileAccess.Write);
        await JsonSerializer.SerializeAsync(output, metrics);
    }
}
