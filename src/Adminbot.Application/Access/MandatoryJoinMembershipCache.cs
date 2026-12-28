using System.Collections.Concurrent;
using System.Globalization;

namespace Adminbot.Application.Access;

/// <summary>
/// Process-local, positive-only cache of successful Telegram mandatory-join membership evaluations.
/// </summary>
/// <remarks>
/// Fail-closed by design: only a complete verified membership for an exact <c>(botId, telegramUserId, channelSet)</c>
/// tuple is cached. Non-membership, timeouts, unknown statuses, and API errors are never cached so the next request
/// always re-probes Telegram. Channel re-ordering and casing are canonicalized, while changing configured channels
/// automatically changes the composite key and invalidates older entries.
/// </remarks>
public interface IMandatoryJoinMembershipCache
{
    /// <summary>
    /// Checks whether a non-expired positive membership entry exists for the exact bot, user, and channel set.
    /// </summary>
    /// <param name="botId">Exact internal runtime bot id; blank values never match.</param>
    /// <param name="telegramUserId">Positive numeric Telegram user id; non-positive values never match.</param>
    /// <param name="channelIds">Configured mandatory-join channel ids; empty sequences never match.</param>
    /// <returns><c>true</c> only when a non-expired positive entry exists; otherwise <c>false</c>.</returns>
    bool TryGetPositive(string? botId, long telegramUserId, IEnumerable<string>? channelIds);

    /// <summary>
    /// Records one complete successful membership evaluation for the exact bot, user, and channel set.
    /// </summary>
    /// <param name="botId">Exact internal runtime bot id; blank values are ignored.</param>
    /// <param name="telegramUserId">Positive numeric Telegram user id; non-positive values are ignored.</param>
    /// <param name="channelIds">Complete verified channel set; empty sequences are ignored.</param>
    void RememberPositive(string? botId, long telegramUserId, IEnumerable<string>? channelIds);
}

/// <summary>
/// Bounded positive-only implementation of <see cref="IMandatoryJoinMembershipCache"/> using monotonic millisecond ticks.
/// </summary>
public sealed class MandatoryJoinMembershipCache : IMandatoryJoinMembershipCache
{
    /// <summary>Positive entry lifetime (30 seconds).</summary>
    public static readonly TimeSpan PositiveLifetime = TimeSpan.FromSeconds(30);

    /// <summary>Maximum number of distinct composite keys retained before wholesale eviction.</summary>
    public const int MaxEntries = 8192;

    /// <summary>Control character separator that cannot appear in bot ids or Telegram channel identifiers.</summary>
    private const char KeySeparator = '\u001f';

    private readonly ConcurrentDictionary<string, long> _positiveExpiryByKey = new(StringComparer.Ordinal);

    /// <summary>Gets the current number of cached positive entries for diagnostics and tests.</summary>
    public int Count => _positiveExpiryByKey.Count;

    /// <inheritdoc />
    public bool TryGetPositive(string? botId, long telegramUserId, IEnumerable<string>? channelIds) =>
        TryGetPositiveAt(botId, telegramUserId, channelIds, Environment.TickCount64);

    /// <summary>
    /// Looks up one positive membership entry at an explicit monotonic millisecond timestamp for deterministic tests.
    /// </summary>
    /// <param name="botId">Exact internal runtime bot id.</param>
    /// <param name="telegramUserId">Positive numeric Telegram user id.</param>
    /// <param name="channelIds">Configured mandatory-join channel set.</param>
    /// <param name="nowTicks">Monotonic millisecond timestamp used to evaluate expiry.</param>
    /// <returns><c>true</c> when a non-expired positive entry exists; otherwise <c>false</c>.</returns>
    public bool TryGetPositiveAt(string? botId, long telegramUserId, IEnumerable<string>? channelIds, long nowTicks)
    {
        var key = TryBuildKey(botId, telegramUserId, channelIds);
        if (key == null)
            return false;

        if (!_positiveExpiryByKey.TryGetValue(key, out var expiryTicks))
            return false;

        if (nowTicks - expiryTicks < 0)
            return true;

        _positiveExpiryByKey.TryRemove(key, out _);
        return false;
    }

    /// <inheritdoc />
    public void RememberPositive(string? botId, long telegramUserId, IEnumerable<string>? channelIds) =>
        RememberPositiveAt(botId, telegramUserId, channelIds, Environment.TickCount64);

    /// <summary>
    /// Stores one positive membership entry starting at an explicit monotonic millisecond timestamp.
    /// </summary>
    /// <param name="botId">Exact internal runtime bot id.</param>
    /// <param name="telegramUserId">Positive numeric Telegram user id.</param>
    /// <param name="channelIds">Complete verified channel set.</param>
    /// <param name="nowTicks">Monotonic millisecond timestamp when verification succeeded.</param>
    public void RememberPositiveAt(string? botId, long telegramUserId, IEnumerable<string>? channelIds, long nowTicks)
    {
        var key = TryBuildKey(botId, telegramUserId, channelIds);
        if (key == null)
            return;

        if (_positiveExpiryByKey.Count >= MaxEntries)
            _positiveExpiryByKey.Clear();

        _positiveExpiryByKey[key] = nowTicks + (long)PositiveLifetime.TotalMilliseconds;
    }

    /// <summary>
    /// Produces an order-independent, case-insensitive normalized key for one configured channel set.
    /// </summary>
    /// <param name="channelIds">Configured channel identifiers; blank entries are ignored.</param>
    /// <returns>Comma-joined sorted lowercase channel identifiers, or an empty string when none exist.</returns>
    public static string NormalizeChannelSet(IEnumerable<string>? channelIds)
    {
        if (channelIds == null)
            return string.Empty;

        return string.Join(
            ",",
            channelIds
                .Select(channel => (channel ?? string.Empty).Trim().ToLowerInvariant())
                .Where(channel => channel.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(channel => channel, StringComparer.Ordinal));
    }

    /// <summary>Builds a positive membership cache key from the exact bot, viewer and required channel set.</summary>
    /// <param name="botId">Logical bot ID for the requesting owned or tenant bot. Missing or blank disables caching.</param>
    /// <param name="telegramUserId">Positive Telegram sender ID; nonpositive IDs must bypass the cache.</param>
    /// <param name="channelIds">Current required channels for this bot. An absent or empty normalized set disables caching.</param>
    /// <returns>An internal key, or null when the membership context cannot be identified.</returns>
    /// <remarks>Never reuse a positive result across stores or different required channel sets. The key is not for logs.</remarks>
    /// <example><code>var key = TryBuildKey(botId, senderId, channels);</code></example>
    private static string? TryBuildKey(string? botId, long telegramUserId, IEnumerable<string>? channelIds)
    {
        var normalizedBotId = (botId ?? string.Empty).Trim();
        if (normalizedBotId.Length == 0 || telegramUserId <= 0)
            return null;

        var channelKey = NormalizeChannelSet(channelIds);
        if (channelKey.Length == 0)
            return null;

        return normalizedBotId + KeySeparator +
               telegramUserId.ToString(CultureInfo.InvariantCulture) + KeySeparator +
               channelKey;
    }
}
