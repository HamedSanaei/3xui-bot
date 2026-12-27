using System.Globalization;
using System.Text;

namespace Adminbot.Application.Routing;

/// <summary>
/// Decoded routing metadata carried by a store-addressed <c>TBM:</c> owner panel callback.
/// </summary>
/// <param name="StoreNumber">Positive stable one-based storefront number within the owner's account.</param>
/// <param name="RevisionTicks">Persisted store revision ticks captured when the panel was rendered.</param>
/// <param name="Action">Expanded internal owner action string (without the leading <c>TBM:</c> prefix).</param>
/// <remarks>
/// Routing metadata only: callers must reload the store by authenticated Telegram sender id and
/// <see cref="StoreNumber"/> and verify <see cref="RevisionTicks"/> through
/// <see cref="Adminbot.Domain.Access.TelegramAccessPolicy.IsStorefrontOwnerCallbackAuthorized"/> before any mutation.
/// </remarks>
public readonly record struct TenantOwnerCallbackPayload(int StoreNumber, long RevisionTicks, string Action);

/// <summary>
/// Encodes and decodes compact store-addressed owner callbacks with store revision and ten-minute freshness checks.
/// </summary>
/// <remarks>
/// Keeps callback payloads within Telegram's 64-byte UTF-8 limit while rejecting legacy unaddressed, malformed,
/// oversized, future-dated, or expired buttons (ADR-007 and risk R1).
/// </remarks>
public static class TenantOwnerCallbackEnvelope
{
    /// <summary>Canonical prefix identifying tenant-owner management callbacks.</summary>
    public const string Prefix = "TBM:";

    /// <summary>Maximum UTF-8 byte length permitted by the Telegram Bot API for inline callback data.</summary>
    public const int MaxCallbackBytes = 64;

    /// <summary>Timestamp quantization bucket in seconds (5 minutes) used when stamping callbacks.</summary>
    public const long IssuedBucketSeconds = 300;

    /// <summary>Maximum negative clock skew allowed when validating a callback timestamp (60 seconds).</summary>
    public const long MaxNegativeSkewSeconds = -60;

    /// <summary>Maximum callback lifetime in seconds before a stale panel button is rejected (10 minutes).</summary>
    public const long MaxAgeSeconds = 600;

    /// <summary>
    /// Encodes an internal owner action for one numbered storefront and store revision.
    /// </summary>
    /// <param name="storeNumber">Positive one-based <c>BotInstance.TenantStoreNumber</c>.</param>
    /// <param name="revisionTicks">Current store revision ticks (<c>(UpdatedAtUtc ?? CreatedAtUtc).Ticks</c>).</param>
    /// <param name="action">Internal <c>TBM</c> action with or without the leading <c>TBM:</c> prefix; no secrets.</param>
    /// <param name="utcNow">Optional UTC clock value for deterministic testing; <c>null</c> uses <see cref="DateTimeOffset.UtcNow"/>.</param>
    /// <returns>Compact UTF-8 callback string of at most 64 bytes.</returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="storeNumber"/> is not positive, <paramref name="action"/> is blank, or the encoded
    /// callback exceeds 64 UTF-8 bytes.
    /// </exception>
    /// <example>
    /// <code>
    /// var callbackData = TenantOwnerCallbackEnvelope.Encode(1, storeTicks, "TBM:panel");
    /// </code>
    /// </example>
    public static string Encode(int storeNumber, long revisionTicks, string action, DateTimeOffset? utcNow = null)
    {
        if (storeNumber <= 0 || string.IsNullOrWhiteSpace(action))
            throw new ArgumentException("A numbered store and owner action are required.");

        var normalizedAction = action.StartsWith(Prefix, StringComparison.Ordinal) ? action[Prefix.Length..] : action;
        var parts = normalizedAction.Split(':');
        if (parts[0] == "set-setting" && parts.Length >= 3)
            normalizedAction = $"s:{parts[1]}:{parts[2]}";
        else if (parts[0] == "set-enabled" && parts.Length >= 2)
            normalizedAction = $"e:{parts[1]}";
        else if (parts[0] == "broadcast-send" && parts.Length >= 2)
            normalizedAction = "b:" + parts[1];

        var now = utcNow ?? DateTimeOffset.UtcNow;
        var issued = (now.ToUnixTimeSeconds() / IssuedBucketSeconds * IssuedBucketSeconds)
            .ToString("X", CultureInfo.InvariantCulture);
        var data = $"{Prefix}{storeNumber:X}:{revisionTicks:X}:{issued}:{normalizedAction}";
        if (Encoding.UTF8.GetByteCount(data) > MaxCallbackBytes)
            throw new ArgumentException("Owner callback exceeds 64 bytes.", nameof(action));

        return data;
    }

    /// <summary>
    /// Parses and validates the freshness of an addressed <c>TBM:</c> owner callback without granting authorization.
    /// </summary>
    /// <param name="data">Untrusted Telegram callback data string.</param>
    /// <param name="payload">Receives decoded store number, revision ticks, and expanded internal action on success.</param>
    /// <param name="utcNow">Optional UTC clock value for deterministic expiry testing; <c>null</c> uses <see cref="DateTimeOffset.UtcNow"/>.</param>
    /// <returns>
    /// <c>true</c> only when the envelope is well-formed, within 64 UTF-8 bytes, and within its 10-minute freshness
    /// window; otherwise <c>false</c>.
    /// </returns>
    /// <example>
    /// <code>
    /// if (TenantOwnerCallbackEnvelope.TryDecode(callback.Data, out var payload)) { ... }
    /// </code>
    /// </example>
    public static bool TryDecode(string? data, out TenantOwnerCallbackPayload payload, DateTimeOffset? utcNow = null)
    {
        payload = default;
        if (data == null || Encoding.UTF8.GetByteCount(data) > MaxCallbackBytes)
            return false;

        var parts = data.Split(':', 5);
        if (parts.Length != 5 ||
            !string.Equals(parts[0], "TBM", StringComparison.Ordinal) ||
            !int.TryParse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var number) ||
            number <= 0 ||
            !long.TryParse(parts[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var revision) ||
            !long.TryParse(parts[3], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var issued))
        {
            return false;
        }

        var age = (utcNow ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds() - issued;
        if (issued < 0 || age < MaxNegativeSkewSeconds || age > MaxAgeSeconds)
            return false;

        var action = parts[4];
        if (action.StartsWith("s:", StringComparison.Ordinal))
            action = $"set-setting:{action[2..]}:{parts[2]}:{parts[3]}";
        else if (action.StartsWith("e:", StringComparison.Ordinal))
            action = $"set-enabled:{action[2..]}:{parts[2]}:{parts[3]}";
        else if (action.StartsWith("b:", StringComparison.Ordinal))
            action = "broadcast-send:" + action[2..];

        payload = new TenantOwnerCallbackPayload(number, revision, action);
        return true;
    }
}
