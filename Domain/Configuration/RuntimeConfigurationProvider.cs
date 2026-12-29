using Microsoft.Extensions.Configuration;
using System.Text.Json;

namespace Adminbot.Domain;

/// <summary>Publishes complete validated host snapshots and retains the last usable one on a bad edit.</summary>
/// <param name="source">Required layout pinned at startup for all bots served by this host.</param>
/// <param name="validate">True for the host and preflight; false only for standalone settings readers.</param>
/// <param name="watch">Enable change detection for a running host, not for offline comparison.</param>
/// <remarks>One writer gate covers validation and publication. Existing startup-bound options do not become live merely because their source changed.</remarks>
internal sealed class RuntimeConfigurationProvider(ApplicationConfigurationSource source, bool validate, bool watch)
    : ConfigurationProvider, IDisposable
{
    /// <summary>File identities used to avoid reparsing documents on every selection or timer tick.</summary>
    /// <param name="Length">Observed file length in bytes, not the number of settings.</param>
    /// <param name="Modified">Last write time in UTC ticks as reported by the host filesystem.</param>
    /// <param name="Created">Creation time in UTC ticks, also checked to detect an atomic replacement.</param>
    private readonly record struct Stamp(long Length, long Modified, long Created);

    /// <summary>Serializes publication, quote capture and disposal for this host, not per customer.</summary>
    private readonly object _gate = new();
    /// <summary>Absolute settings paths pinned once, excluding the catalog locator.</summary>
    private readonly string[] _files = source.SettingsPaths;
    /// <summary>Last accepted settings stamps, followed by the catalog stamp when validated.</summary>
    private Stamp[] _accepted;
    /// <summary>Absolute catalog of the published generation, or null for settings-only reads.</summary>
    private string _catalogPath;
    /// <summary>Host-owned catalog treated as immutable. Consumers receive detached copies.</summary>
    private XuiV3ServicePlanCatalog _catalog;
    /// <summary>Single host change monitor, absent for offline operations.</summary>
    private Timer _timer;
    /// <summary>Coalesces failed reads into one sanitized diagnostic until the next successful publication.</summary>
    private bool _rejected;
    private bool _disposed;

    /// <summary>Layout pinned to this root, including the correct owner for administrator writes.</summary>
    internal ApplicationConfigurationSource Source => source;

    /// <summary>Returns the most recent validated catalog for a single pricing operation.</summary>
    /// <returns>Borrowed host snapshot, or null for a settings-only reader. Never mutate or return it to a caller.</returns>
    /// <remarks>A file replacement is checked immediately at quote time as well as on the background tick.</remarks>
    /// <example><code>var catalog = provider.Capture()?.Detached();</code></example>
    internal XuiV3ServicePlanCatalog Capture()
    {
        if (watch && validate) Refresh(quote: true);
        lock (_gate) return _catalog;
    }

    /// <summary>Validates the initial snapshot or performs an explicit synchronous reload.</summary>
    /// <remarks>Explicit failure propagates without publishing partial data. Only a successful initial load starts monitoring.</remarks>
    /// <exception cref="InvalidDataException">Settings or catalog failed validation.</exception>
    /// <exception cref="IOException">An input was missing or changed during validation.</exception>
    public override void Load()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Publish();
            if (watch) _timer ??= new Timer(_ => Refresh(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
        }
    }

    /// <summary>Reloads changed documents as one candidate; reports the first rejection without leaking values.</summary>
    /// <param name="quote">True to stat just the catalog on a pricing path. The timer covers every source.</param>
    /// <remarks>Retry on subsequent ticks, including after an atomic file repair. Subscriber calls run outside the writer lock.</remarks>
    private void Refresh(bool quote = false)
    {
        try
        {
            lock (_gate)
            {
                if (_disposed || (quote ? ReadStamp(_catalogPath) == _accepted[^1] : Stamps(_catalogPath).SequenceEqual(_accepted))) return;
                Publish();
            }
            OnReload();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lock (_gate)
            {
                if (!_rejected && !_disposed)
                    Console.Error.WriteLine($"Configuration reload rejected. ErrorType={ex.GetType().Name}");
                _rejected = true;
            }
        }
    }

    /// <summary>Captures settings and optional catalog fingerprints without opening or logging their contents.</summary>
    /// <param name="catalog">Resolved global catalog path, or null for settings alone.</param>
    /// <returns>Ordered metadata stamps for this attempt, never a cross-process revision number.</returns>
    /// <remarks>Files must be atomically replaced; explicit Reload also supports editors preserving timestamps.</remarks>
    private Stamp[] Stamps(string catalog) =>
        (catalog == null ? _files : _files.Append(catalog)).Select(ReadStamp).ToArray();

    /// <summary>Reads cheap file metadata without parsing or opening configuration contents.</summary>
    /// <param name="path">Required absolute private path from the pinned source.</param>
    /// <returns>Byte length and UTC modification and creation ticks for equality checks.</returns>
    /// <exception cref="IOException">The candidate is missing or inaccessible.</exception>
    private static Stamp ReadStamp(string path)
    {
        var file = new FileInfo(path);
        return new Stamp(file.Length, file.LastWriteTimeUtc.Ticks, file.CreationTimeUtc.Ticks);
    }

    /// <summary>Validates JSON engine selection and the complete candidate before publishing settings and prices.</summary>
    /// <remarks>Called under the writer lock. A change during the read aborts this attempt. Paths and secret-shaped parse errors are not printed.</remarks>
    /// <exception cref="InvalidDataException">A selected source or feature is invalid.</exception>
    /// <exception cref="IOException">A required file is unavailable or unstable.</exception>
    private void Publish()
    {
        try
        {
            var before = Stamps(null);
            var settings = source.ReadSettings(out var path);
            if (validate) DatabaseSettings.Validate(settings);
            var candidate = validate ? path : null;
            var stamps = Stamps(candidate);
            if (!before.SequenceEqual(stamps.Take(before.Length)))
                throw new IOException("Configuration changed during read.");
            settings["xuiV3ServicePlansPath"] = path;
            using var stream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(settings));
            using var parsed = (ConfigurationRoot)new ConfigurationBuilder().AddJsonStream(stream).Build();
            var data = parsed.AsEnumerable().ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
            XuiV3ServicePlanCatalog catalog = null;
            if (validate)
            {
                Program.ValidateConfiguration(parsed);
                catalog = CatalogDocument.Load(path, source.IsSplit);
            }
            if (!stamps.SequenceEqual(Stamps(candidate)))
                throw new IOException("Configuration changed during validation.");

            _catalog = catalog;
            _catalogPath = candidate;
            _accepted = stamps;
            _rejected = false;
            Data = data;
        }
        catch (Exception ex) when (ex is not (IOException or OutOfMemoryException))
        {
            throw new InvalidDataException("Configuration validation failed: " + ex.GetType().Name);
        }
    }

    /// <summary>Stops monitoring when the owning configuration root is disposed.</summary>
    /// <remarks>Queued ticks check disposal under the same gate as publication.</remarks>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _timer?.Dispose();
        }
    }
}
