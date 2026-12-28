namespace Adminbot.Domain.Renewals;

/// <summary>Absolute pre-POST decision. Do not use this calculator for reconciliation or to regenerate lost requests.</summary>
/// <param name="Expired">True only for a reached positive Unix-millisecond expiry, not exhausted volume.</param>
/// <param name="RemainingDays">Nonnegative prior calendar-day equivalents, rounded upward.</param>
/// <param name="TotalBytes">Final quota in bytes; replace on calendar expiry and add otherwise.</param>
/// <param name="ExpiryTime">Final Unix milliseconds, negative first-use milliseconds, or zero for no time limit.</param>
/// <param name="AvailableBytes">FUP balance remaining after renewal, or the purchased quota for a metered service.</param>
/// <param name="FinalDays">Final duration for panel metadata in whole days.</param>
public readonly record struct RenewalTarget(bool Expired, int RemainingDays, long TotalBytes, long ExpiryTime,
    long AvailableBytes, int FinalDays)
{
    /// <summary>Exact duration of a panel day. No local calendar conversion is involved.</summary>
    private const long Day = 86_400_000L;

    /// <summary>Calculates one target from the admitted plan and one consistent clock observation.</summary>
    /// <param name="unlimited">True for fixed FUP plans, including Eco. Never inferred from a quota or name.</param>
    /// <param name="total">Current nonnegative panel quota in bytes; zero may represent an unbounded account.</param>
    /// <param name="used">Nonnegative uploaded and downloaded bytes, used for the displayed FUP remainder only.</param>
    /// <param name="expiry">Live signed panel expiry in milliseconds; negative denotes first-use duration.</param>
    /// <param name="addBytes">Accepted nonnegative increase in bytes; administrative changes may add zero.</param>
    /// <param name="days">Nonnegative plan duration in whole days. Zero means no metered time limit.</param>
    /// <param name="now">UTC instant at admission, captured once for expiration, extension and metadata.</param>
    /// <returns>The exact immutable usage and expiry terms to persist before a single panel mutation.</returns>
    /// <remarks>Expired accounts start with the purchased quota. Active fixed plans extend rather than
    /// reconstructing duration from a nearby plan. No price lookup, database access or traffic reset occurs.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">A quota, consumed counter or purchased duration is negative, or a timestamp exceeds the panel clock range.</exception>
    /// <exception cref="OverflowException">The calculated quota, duration or remaining days cannot be represented.</exception>
    /// <example><code>var target = RenewalTarget.Calculate(true, 10L &lt;&lt; 30, 0, 0, 50L &lt;&lt; 30, 31, clock.GetUtcNow());</code></example>
    public static RenewalTarget Calculate(bool unlimited, long total, long used, long expiry,
        long addBytes, int days, DateTimeOffset now)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(total);
        ArgumentOutOfRangeException.ThrowIfNegative(used);
        ArgumentOutOfRangeException.ThrowIfNegative(addBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(days);

        var stamp = now.ToUnixTimeMilliseconds();
        var expired = expiry > 0 && expiry <= stamp;
        var remaining = DaysLeft(expiry, stamp);
        var quota = expired ? addBytes : checked(total + addBytes);
        var end = unlimited
            ? CalculateUnlimitedExpiryTime(expiry, days, expired)
            : days == 0 ? 0 : DateTimeOffset.FromUnixTimeMilliseconds(Math.Max(expiry, stamp))
                .AddDays(days).ToUnixTimeMilliseconds();
        var available = unlimited && !expired ? Math.Max(0, quota - used) : addBytes;
        var duration = unlimited ? DaysLeft(end, stamp) : days == 0 ? 0 : checked(remaining + days);
        return new(expired, remaining, quota, end, available, duration);
    }

    /// <summary>Converts remaining milliseconds to complete or partial days without time-zone rounding.</summary>
    /// <param name="expiry">Signed panel milliseconds. Zero is unlimited.</param>
    /// <param name="now">Single observation in Unix milliseconds.</param>
    /// <returns>Zero for expired or indefinite; otherwise the whole-day ceiling.</returns>
    /// <remarks>First-use expiry is a negative duration; a positive value is an absolute Unix timestamp. Preserve that distinction before rounding.</remarks>
    /// <exception cref="OverflowException">The interval is outside the supported day count.</exception>
    /// <example><code>DaysLeft(-86_400_001, stamp); // 2</code></example>
    private static int DaysLeft(long expiry, long now)
    {
        var milliseconds = expiry < 0 ? checked(-expiry) : expiry == 0 ? 0 : Math.Max(0L, checked(expiry - now));
        return milliseconds == 0 ? 0 : checked((int)((milliseconds - 1) / Day + 1));
    }

    /// <summary>
    /// Calculates the XUI expiry value for an unlimited renewal without converting total days into a different plan.
    /// </summary>
    /// <param name="currentExpiryTime">
    /// Existing XUI expiry in milliseconds. A negative value means duration from first connection, a positive value
    /// is an absolute Unix timestamp, and zero has no usable remaining duration for this renewal calculation.
    /// </param>
    /// <param name="addedDurationDays">Exact number of plan days being added; values at or below zero add no duration.</param>
    /// <param name="resetFromFirstConnection">
    /// Whether the account is expired and must restart from first connection. When true, the previous timestamp is
    /// ignored and the result is the negative duration of the selected plan.
    /// </param>
    /// <returns>
    /// Negative duration milliseconds for first-connection accounts, an extended positive Unix timestamp for active
    /// connected accounts, or the unchanged/zero value when no duration is added.
    /// </returns>
    /// <remarks>
    /// This method preserves the panel's current expiry mode for active accounts. It intentionally does not round an
    /// absolute timestamp into whole days, preventing renewal from moving the user's expiration time of day.
    /// </remarks>
    /// <exception cref="OverflowException">The absolute expiration would wrap its signed millisecond representation.</exception>
    /// <example><code>var firstUse = CalculateUnlimitedExpiryTime(0, 31, true);</code></example>
    private static long CalculateUnlimitedExpiryTime(long currentExpiryTime, int addedDurationDays, bool resetFromFirstConnection)
    {
        if (addedDurationDays <= 0)
            return resetFromFirstConnection ? 0 : currentExpiryTime;

        var duration = Day * addedDurationDays;
        if (resetFromFirstConnection || currentExpiryTime == 0)
            return -duration;

        return currentExpiryTime < 0 ? checked(currentExpiryTime - duration) : checked(currentExpiryTime + duration);
    }
}
