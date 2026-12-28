using System.Security.Cryptography;
using System.Text.Json;

namespace Adminbot.Application.Orders;

/// <summary>Commercial facts in an owned confirmation. No comment, credential, callback or live object is persisted here.</summary>
/// <param name="Service">Catalog service category key.</param>
/// <param name="Plan">Duration or unlimited-plan key, including a custom day count.</param>
/// <param name="Quantity">Normalized number of accounts from one through ten.</param>
/// <param name="TrafficBytes">Actual per-item quota in bytes.</param>
/// <param name="Days">Accepted whole days, zero for no time limit.</param>
/// <param name="LimitIp">Configured simultaneous users per item, zero for unrestricted.</param>
/// <param name="FirstUse">True when the expiry duration starts at first connection.</param>
/// <param name="Colleague">Current authorized owned price role.</param>
/// <param name="UnitToman">Nonnegative whole-toman price per account.</param>
/// <remarks>The random ID binds the button to one durable conversation. The suffix detects changed terms; it never grants authorization.</remarks>
public readonly record struct PurchaseQuote(string Service, string Plan, int Quantity, long TrafficBytes, int Days,
    int LimitIp, bool FirstUse, bool Colleague, long UnitToman)
{
    /// <summary>Issues a fresh 52-byte ASCII session identity fitting the longest 64-byte wallet callback.</summary>
    /// <returns>An opaque, bot-scoped quote identifier to save before sending its buttons.</returns>
    /// <remarks>Persist the returned ID in the active bot's buyer state. Reissuing a quote creates a distinct checkout even at the same price.</remarks>
    /// <example><code>var id = quote.Issue();</code></example>
    public string Issue() => $"q2.{Guid.NewGuid():N}.{Fingerprint()}";

    /// <summary>Checks that a versioned preview still has the same terms after a restart or price/role change.</summary>
    /// <param name="session">Required ID from the active bot and sender's persisted confirmation, not from a button.</param>
    /// <returns>True only for the current format and exact current commercial facts.</returns>
    /// <remarks>Compare the complete live terms before accepting a new order. This check never reprices or reauthorizes an existing purchase.</remarks>
    /// <example><code>if (!quote.Matches(stateId)) return;</code></example>
    public bool Matches(string session) => IsBound(session) && session.Length == 52 && session[35] == '.' &&
        Guid.TryParseExact(session.AsSpan(3, 32), "N", out _) && session.AsSpan(36).SequenceEqual(Fingerprint());

    /// <summary>Identifies new confirmation state, including malformed new values that must not downgrade to a legacy callback.</summary>
    /// <param name="session">Optional persisted purchase session from the current bot and buyer.</param>
    /// <returns>True for the versioned preview family; false for historical or absent state.</returns>
    /// <remarks>The prefix distinguishes historical sessions. It is not evidence of a matching quote or of the user's role.</remarks>
    /// <example><code>var pinned = PurchaseQuote.IsBound(session);</code></example>
    public static bool IsBound(string? session) => session?.StartsWith("q2.", StringComparison.Ordinal) == true;

    /// <summary>Builds a stable, culture-independent change detector over ordered, non-secret commercial fields.</summary>
    /// <returns>Sixteen uppercase ASCII characters, not a credential or authentication tag.</returns>
    /// <remarks>Version the format if the serialized fields change. A mismatch requires new customer confirmation.</remarks>
    /// <example><code>var stamp = Fingerprint();</code></example>
    private string Fingerprint() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this)).AsSpan(0, 8));
}
