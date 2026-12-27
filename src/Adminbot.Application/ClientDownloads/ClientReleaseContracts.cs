using Adminbot.Domain;

namespace Adminbot.Application.ClientDownloads;

/// <summary>
/// One resolved, customer-presentable client download target.
/// </summary>
/// <param name="Platform">Compile-time closed platform the link belongs to.</param>
/// <param name="Version">Release version as published by the vendor, without a leading <c>v</c>; may be empty for fixed store links.</param>
/// <param name="Architecture">Human-readable architecture label shown to the customer.</param>
/// <param name="FileName">Exact asset file name or application title that will be downloaded.</param>
/// <param name="DownloadUrl">
/// Absolute HTTPS download URL taken verbatim from the authoritative release asset. It is never constructed locally.
/// </param>
/// <param name="IsStale">
/// <c>true</c> when the values come from a cache entry that could not be refreshed inside the freshness window. Callers
/// must not present a stale link as freshly verified.
/// </param>
/// <remarks>
/// Immutable application DTO shared between release resolution adapters and Telegram presentation. Contains no secrets,
/// tenant identifiers, or Telegram transport types.
/// </remarks>
public sealed record ClientReleaseLink(
    ClientDownloadPlatform Platform,
    string Version,
    string Architecture,
    string FileName,
    string DownloadUrl,
    bool IsStale);

/// <summary>
/// Outcome of resolving the latest release for one platform.
/// </summary>
/// <param name="Success">Whether a safe, trusted download target was resolved.</param>
/// <param name="Link">Resolved target when <paramref name="Success"/> is <c>true</c>; otherwise <c>null</c>.</param>
/// <param name="ErrorCode">
/// Stable closed-vocabulary reason code when resolution failed, or <c>null</c> on success. Never raw provider text or a response body.
/// </param>
/// <remarks>
/// Presenters inspect <paramref name="Success"/> and <paramref name="Link"/> to render either the download link or a
/// safe unavailability notice without leaking provider diagnostics.
/// </remarks>
public sealed record ClientReleaseResolution(bool Success, ClientReleaseLink? Link, string? ErrorCode);

/// <summary>
/// Outbound application port that resolves the latest official client software download for one platform.
/// </summary>
/// <remarks>
/// This is the single release-resolution contract for both owned and tenant bots, so the selection rules cannot diverge
/// between storefronts. Resolution is read-only and network-bounded; it never mutates orders, payments, wallets, tenants,
/// or panel state.
/// </remarks>
public interface IClientReleaseService
{
    /// <summary>
    /// Resolves the latest safe download target for a platform.
    /// </summary>
    /// <param name="platform">Compile-time known platform; customer input cannot widen this set.</param>
    /// <param name="cancellationToken">Cancellation token that aborts the provider request and any cache wait.</param>
    /// <returns>
    /// A successful resolution carrying a trusted absolute HTTPS URL, or a failure carrying a stable reason code. A
    /// failed resolution must be surfaced to the customer as temporarily unavailable rather than as a guessed link.
    /// </returns>
    /// <remarks>
    /// iOS is answered from a fixed App Store listing and performs no network call. Dynamic platforms use the GitHub
    /// <c>/releases/latest</c> endpoint with a process-local cache and single-flight refresh, so a large multi-bot
    /// deployment cannot turn simultaneous customer clicks into a request storm.
    /// </remarks>
    Task<ClientReleaseResolution> GetLatestAsync(
        ClientDownloadPlatform platform,
        CancellationToken cancellationToken);
}

/// <summary>
/// Closed-vocabulary reason codes reported when a client release cannot be resolved safely.
/// </summary>
/// <remarks>
/// The codes are logged and audited, so they must stay stable and must never embed a raw provider message, response body,
/// or URL.
/// </remarks>
public static class ClientReleaseErrorCodes
{
    /// <summary>The provider could not be reached, timed out, or returned a transport-level failure.</summary>
    public const string ProviderUnreachable = "client_release_provider_unreachable";

    /// <summary>The provider answered with a non-success HTTP status.</summary>
    public const string ProviderHttpError = "client_release_provider_http_error";

    /// <summary>The provider response was not the expected JSON shape.</summary>
    public const string InvalidPayload = "client_release_invalid_payload";

    /// <summary>The release was flagged as a draft or prerelease.</summary>
    public const string NotStableRelease = "client_release_not_stable";

    /// <summary>No asset matched the platform's required file name.</summary>
    public const string AssetNotFound = "client_release_asset_not_found";

    /// <summary>More than one asset matched the platform's fallback rules.</summary>
    public const string AssetAmbiguous = "client_release_asset_ambiguous";

    /// <summary>The selected asset's download URL was not a trusted absolute GitHub HTTPS URL.</summary>
    public const string UntrustedDownloadUrl = "client_release_download_url_untrusted";
}
