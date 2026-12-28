using Adminbot.Application.Routing;
using Adminbot.Domain;

/// <summary>Compact store-addressed owner callbacks with revision and ten-minute expiry.</summary>
/// <remarks>These values are routing data, not authorization. Callers must reload by authenticated owner and store number. Delegates encoding and freshness validation to <see cref="TenantOwnerCallbackEnvelope"/>.</remarks>
public static class TenantOwnerCallback
{
    /// <summary>Wraps a legacy internal action for one explicitly selected store.</summary>
    /// <param name="store">Detached authenticated store; requires a positive stable store number.</param>
    /// <param name="action">Internal TBM action, without secrets. Gateway revisions are replaced by the current envelope.</param>
    /// <returns>UTF-8 callback data of at most 64 bytes.</returns>
    /// <exception cref="ArgumentException">The store/action is missing or invalid, or the action exceeds Telegram's payload limit.</exception>
    /// <example><code>var data = TenantOwnerCallback.Encode(store, "TBM:panel");</code></example>
    public static string Encode(BotInstance store, string action)
    {
        if (store?.TenantStoreNumber is not > 0 || string.IsNullOrWhiteSpace(action))
            throw new ArgumentException("A numbered store and owner action are required.");

        return TenantOwnerCallbackEnvelope.Encode(
            store.TenantStoreNumber.Value,
            (store.UpdatedAtUtc ?? store.CreatedAtUtc).Ticks,
            action);
    }

    /// <summary>Parses an addressed callback and expands its internal action without granting access.</summary>
    /// <param name="data">Untrusted Telegram callback text.</param>
    /// <param name="number">Receives the positive owner-scoped storefront number.</param>
    /// <param name="revision">Receives persisted store revision ticks.</param>
    /// <param name="action">Receives the internal action only when the envelope is valid and fresh.</param>
    /// <returns>False for legacy, malformed, oversized or expired buttons.</returns>
    public static bool TryDecode(string data, out int number, out long revision, out string action)
    {
        if (!TenantOwnerCallbackEnvelope.TryDecode(data, out var payload))
        {
            number = 0;
            revision = 0;
            action = null;
            return false;
        }

        number = payload.StoreNumber;
        revision = payload.RevisionTicks;
        action = payload.Action;
        return true;
    }
}
