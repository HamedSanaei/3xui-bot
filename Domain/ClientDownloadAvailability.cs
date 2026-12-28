namespace Adminbot.Domain;

/// <summary>
/// Immutable process-local view of the single global latest-client-download switch.
/// </summary>
/// <param name="Enabled">
/// Whether owned and tenant bots currently advertise the download menu to customers.
/// </param>
/// <param name="Revision">
/// Monotonically increasing process-local revision used to reject stale super-admin callback buttons.
/// </param>
public sealed record ClientDownloadAvailabilitySnapshot(bool Enabled, long Revision);

/// <summary>
/// Result of one requested global latest-client-download state transition.
/// </summary>
/// <param name="Applied">Whether the requested state was durably written and published to runtime readers.</param>
/// <param name="Snapshot">Current snapshot after the operation, including when the request was rejected.</param>
/// <param name="Message">Safe operational explanation suitable for a super-admin Telegram alert.</param>
public sealed record ClientDownloadToggleResult(
    bool Applied,
    ClientDownloadAvailabilitySnapshot Snapshot,
    string Message);

/// <summary>
/// Provides the live global latest-client-download switch and persists super-admin changes to configuration JSON.
/// </summary>
/// <remarks>
/// The switch is global by design: it is not per tenant, not per owned bot, and never stored in users.db. Callers must read
/// <see cref="Snapshot"/> at render and at handling time instead of capturing the startup <c>AppConfig</c> value, so an
/// administrator toggle takes effect on the next keyboard render without an application restart.
/// </remarks>
public interface IClientDownloadAvailability
{
    /// <summary>Gets an immutable, lock-free snapshot of the current global switch.</summary>
    ClientDownloadAvailabilitySnapshot Snapshot { get; }

    /// <summary>
    /// Atomically persists and immediately publishes the desired global state.
    /// </summary>
    /// <param name="enabled">Desired target state.</param>
    /// <param name="expectedRevision">
    /// Revision encoded in the super-admin panel button. A mismatch rejects a stale or replayed callback without writing.
    /// </param>
    /// <param name="cancellationToken">Cancellation token for the serialized file write.</param>
    /// <returns>
    /// A result containing the current snapshot and a safe user-facing explanation. Runtime state is left untouched when
    /// the durable write fails.
    /// </returns>
    /// <remarks>
    /// Only the ASCII boolean token of the single root property <c>latestClientDownloadEnabled</c> is replaced. Existing
    /// secret values, Persian text, emoji, whitespace, casing, key order, and unrelated bytes are preserved exactly.
    /// </remarks>
    Task<ClientDownloadToggleResult> SetEnabledAsync(
        bool enabled,
        long expectedRevision,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Thread-safe implementation of <see cref="IClientDownloadAvailability"/> backed by <c>configuration.json</c>.
/// </summary>
/// <remarks>
/// The implementation deliberately mirrors the payment-gateway switch service: one serialized write gate, one immutable
/// published snapshot, and a byte-preserving root-boolean editor. Reusing that editor is what keeps a super-admin toggle
/// from reserializing the whole configuration file and disturbing Persian text, tokens, or formatting.
/// </remarks>
public sealed class ClientDownloadAvailabilityService : IClientDownloadAvailability
{
    /// <summary>Exact case-sensitive root JSON property persisted for this global switch.</summary>
    public const string ConfigurationPropertyName = "latestClientDownloadEnabled";

    private readonly string _configurationPath;
    private readonly ILogger<ClientDownloadAvailabilityService> _logger;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private ClientDownloadAvailabilitySnapshot _snapshot;

    /// <summary>
    /// Creates the live switch store from the startup configuration value.
    /// </summary>
    /// <param name="configuration">
    /// Startup options. The property is optional in configuration JSON, so a missing key leaves the feature disabled.
    /// </param>
    /// <param name="configurationPath">
    /// Absolute or content-root-relative path of the JSON file whose root boolean is persisted on toggle.
    /// </param>
    /// <param name="logger">Operational logger used for safe toggle audit events.</param>
    /// <exception cref="ArgumentNullException">Any required argument is <c>null</c>.</exception>
    public ClientDownloadAvailabilityService(
        AppConfig configuration,
        string configurationPath,
        ILogger<ClientDownloadAvailabilityService> logger)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        _configurationPath = Path.GetFullPath(configurationPath ?? throw new ArgumentNullException(nameof(configurationPath)));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _snapshot = new ClientDownloadAvailabilitySnapshot(configuration.LatestClientDownloadEnabled, Revision: 1);
    }

    /// <inheritdoc />
    public ClientDownloadAvailabilitySnapshot Snapshot => Volatile.Read(ref _snapshot);

    /// <inheritdoc />
    public async Task<ClientDownloadToggleResult> SetEnabledAsync(
        bool enabled,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            var current = Snapshot;
            if (expectedRevision != current.Revision)
            {
                return new ClientDownloadToggleResult(
                    false,
                    current,
                    "این پنل قدیمی شده است؛ وضعیت جدید نمایش داده شد.");
            }

            if (current.Enabled == enabled)
                return new ClientDownloadToggleResult(true, current, "وضعیت دانلود نرم‌افزار از قبل همین مقدار بود.");

            await RootBooleanJsonFileEditor.SetAsync(
                _configurationPath,
                ConfigurationPropertyName,
                enabled,
                cancellationToken);

            var next = current with { Enabled = enabled, Revision = current.Revision + 1 };
            Volatile.Write(ref _snapshot, next);

            _logger.LogInformation(
                "Global latest-client-download state changed. enabled={Enabled}, revision={Revision}",
                enabled,
                next.Revision);

            return new ClientDownloadToggleResult(
                true,
                next,
                enabled
                    ? "دانلود آخرین نسخه نرم‌افزار روشن شد و تغییر در کانفیگ ذخیره شد."
                    : "دانلود آخرین نسخه نرم‌افزار خاموش شد و تغییر در کانفیگ ذخیره شد.");
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "Failed to persist global latest-client-download state.");
            return new ClientDownloadToggleResult(false, Snapshot, "ذخیره فایل کانفیگ ناموفق بود؛ وضعیت runtime تغییر نکرد.");
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogError(ex, "Access denied while persisting global latest-client-download state.");
            return new ClientDownloadToggleResult(false, Snapshot, "دسترسی نوشتن فایل کانفیگ وجود ندارد؛ وضعیت runtime تغییر نکرد.");
        }
        catch (InvalidDataException ex)
        {
            _logger.LogError(ex, "Invalid configuration JSON prevented latest-client-download persistence.");
            return new ClientDownloadToggleResult(false, Snapshot, "ساختار فایل کانفیگ معتبر نیست؛ وضعیت runtime تغییر نکرد.");
        }
        finally
        {
            _writeGate.Release();
        }
    }
}
