using System.Diagnostics;

namespace Adminbot.Hosting;

/// <summary>Creates one custom-format application dump via a separate read-only backup login.</summary>
/// <param name="bin">Trusted Linux PostgreSQL client directory; never accepted from a bot or configuration edit.</param>
/// <param name="host">Fixed loopback address or the private test cluster's Unix socket directory.</param>
/// <param name="port">Server port, fixed by the provisioning contract.</param>
/// <param name="database">Application database or disposable isolated clone.</param>
/// <param name="login">Read-only backup role, not the runtime writer.</param>
/// <param name="passfile">Protected libpq password file, null only for the private test socket.</param>
/// <remarks>No SQL text or credential is included in logs. No dump is written under the serving tree.</remarks>
internal sealed class PostgreSqlArchive(string bin, string host, int port, string database, string login, string passfile)
{
    /// <summary>Streams a complete app schema snapshot to private scratch and verifies full offline decompression.</summary>
    /// <param name="token">Shutdown cancellation; also bounded by a five-minute total budget.</param>
    /// <returns>Rewindable stream owned by the dispatcher, deleted on close. Never log or expose to an admin chat.</returns>
    /// <remarks>Lock timeout avoids holding up DDL. Upload occurs only after both child processes exit successfully.</remarks>
    /// <exception cref="IOException">A dump or archive check failed; do not advance backup coverage.</exception>
    /// <example><code>await using var stream = await archive.OpenAsync(stoppingToken);</code></example>
    internal async Task<Stream> OpenAsync(CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        var file = Path.Combine(Path.GetTempPath(), $"adminbot-{Guid.NewGuid():N}.dump");
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Archive host must be Linux.");
        var output = new FileStream(file, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            Options = FileOptions.DeleteOnClose | FileOptions.Asynchronous
        });
        try
        {
            await RunAsync("pg_dump", ["--no-password", "--format=custom", "--no-owner", "--no-acl",
                "--lock-wait-timeout=10s", "--schema=app", "-h", host, "-p", port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "-U", login, "-d", database], Stream.Null, output, deadline.Token);
            if (output.Length < 5) throw new IOException("Empty database archive.");
            output.Position = 0;
            await RunAsync("pg_restore", ["--file=-", "--no-owner", "--no-acl"], output, Stream.Null, deadline.Token);
            output.Position = 0;
            return output;
        }
        catch
        {
            await output.DisposeAsync();
            throw;
        }
    }

    /// <summary>Runs a pinned PostgreSQL binary with private, fully drained pipes and no shell.</summary>
    /// <param name="name">Fixed executable basename: pg_dump or pg_restore.</param>
    /// <param name="args">Separate non-secret arguments, never derived from callbacks.</param>
    /// <param name="input">Borrowed dump for verification, or the null stream for creation.</param>
    /// <param name="output">Borrowed file for creation, otherwise the null sink.</param>
    /// <param name="token">Whole-operation deadline including child shutdown.</param>
    /// <returns>Completes only after successful termination and pipe drain.</returns>
    /// <remarks>Do not propagate raw stderr. Kill on cancellation to release the snapshot promptly.</remarks>
    private async Task RunAsync(string name, string[] args, Stream input, Stream output, CancellationToken token)
    {
        var start = new ProcessStartInfo(Path.Combine(bin, name))
        {
            UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true,
            RedirectStandardInput = true
        };
        start.Environment.Clear();
        start.Environment["LC_ALL"] = "C.UTF-8";
        start.Environment["PGCONNECT_TIMEOUT"] = "5";
        if (passfile != null) start.Environment["PGPASSFILE"] = passfile;
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("PostgreSQL archive process unavailable.");
        try
        {
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
            var stdout = process.StandardOutput.BaseStream.CopyToAsync(output, token);
            await input.CopyToAsync(process.StandardInput.BaseStream, token);
            process.StandardInput.Close();
            await Task.WhenAll(stdout, errors, process.WaitForExitAsync(token));
            if (process.ExitCode != 0) throw new IOException("PostgreSQL archive operation failed.");
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }
}
