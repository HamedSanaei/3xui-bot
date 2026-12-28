#nullable enable

namespace Adminbot.Hosting;

/// <summary>Fences overlapping serving processes using either of the two configured SQLite stores.</summary>
/// <remarks>Each host holds two exclusive peer files, never a SQLite transaction. The empty sidecars
/// must stay in place across releases: unlinking one during shutdown would allow two locked inodes.
/// This local-filesystem guard complements systemd's stop-and-join and the per-bot receiver registry.
/// Offline preflights operate on copies and do not claim shared data. It is not a distributed lock.</remarks>
internal sealed class HostWriterLease : IDisposable
{
    private readonly FileStream _users;
    private readonly FileStream _credentials;

    /// <summary>Owns both handles until the web server, receivers and workers have stopped.</summary>
    /// <param name="users">Exclusive handle next to the users store; ownership transfers to this lease.</param>
    /// <param name="credentials">Exclusive handle next to the credentials store; ownership transfers to this lease.</param>
    /// <remarks>Called only after both opens succeed; partial acquisition is released by the factory.</remarks>
    private HostWriterLease(FileStream users, FileStream credentials) =>
        (_users, _credentials) = (users, credentials);

    /// <summary>Claims one local writer and receiver generation before any migration or external effect.</summary>
    /// <param name="usersPath">Absolute validated users database path in persistent Data, never a connection string.</param>
    /// <param name="credentialsPath">Absolute, distinct credentials database path with its parent already created.</param>
    /// <returns>The exclusive lease to dispose after host shutdown. Never returned on partial acquisition.</returns>
    /// <exception cref="IOException">Another process owns a store or the filesystem cannot provide the required locks.</exception>
    /// <exception cref="UnauthorizedAccessException">A sidecar cannot be created or opened.</exception>
    /// <exception cref="ArgumentException">An input path is not absolute.</exception>
    /// <remarks>Open without waiting; abort startup rather than publishing a second receiver. No database is opened.</remarks>
    /// <example><code>using var lease = HostWriterLease.Acquire(settings.UserDatabasePath, settings.CredentialsDatabasePath);</code></example>
    internal static HostWriterLease Acquire(string usersPath, string credentialsPath)
    {
        var users = Open(usersPath);
        try { return new HostWriterLease(users, Open(credentialsPath)); }
        catch
        {
            users.Dispose();
            throw;
        }
    }

    /// <summary>Opens an exclusive sidecar, following existing database symlinks to keep one stable identity.</summary>
    /// <param name="path">Resolved local absolute SQLite filename, possibly absent for a new installation.</param>
    /// <returns>Exclusive stream held for the service lifetime, released on disposal or process exit.</returns>
    /// <exception cref="ArgumentException">The path is relative.</exception>
    /// <exception cref="IOException">A competing writer holds the file or the lock is inaccessible.</exception>
    /// <remarks>Parent directory symlinks are handled by the filesystem. Sidecars are never truncated or deleted.</remarks>
    /// <example><code>using var handle = Open(settings.UserDatabasePath);</code></example>
    private static FileStream Open(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("An absolute database path is required.", nameof(path));
        var file = new FileInfo(path);
        var target = file.LinkTarget is null ? file.FullName : file.ResolveLinkTarget(true)!.FullName;
        return new FileStream(target + ".host.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>Releases both process-scoped handles without deleting the shared lock paths or restoring data.</summary>
    /// <remarks>Do this after shutdown, not when the first cancellation signal arrives.</remarks>
    /// <example><code>using var generation = HostWriterLease.Acquire(users, credentials);</code></example>
    public void Dispose()
    {
        try { _credentials.Dispose(); }
        finally { _users.Dispose(); }
    }
}
