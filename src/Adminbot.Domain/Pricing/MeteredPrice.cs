namespace Adminbot.Domain.Pricing;

/// <summary>Unrounded components for one finite or lifetime account, independent of catalog and transport.</summary>
/// <param name="TrafficToman">Traffic subtotal in decimal toman before any lifetime multiplier.</param>
/// <param name="DurationToman">Daily subtotal in decimal toman, zero for lifetime.</param>
/// <param name="RawToman">Combined decimal total, including the lifetime multiplier when applicable.</param>
/// <remarks>Fractional marked-up display rates are explanatory. Charge from role or manual totals only.</remarks>
public readonly record struct MeteredPrice(decimal TrafficToman, decimal DurationToman, decimal RawToman)
{
    /// <summary>Whole-toman unit charge. A subtotal must fit even when a lifetime multiplier reduces the final amount.</summary>
    /// <exception cref="OverflowException">A component or the rounded account price exceeds signed 64-bit toman.</exception>
    public long TotalToman => TrafficToman > long.MaxValue || DurationToman > long.MaxValue
        ? throw new OverflowException("Metered subtotal exceeds the supported toman range.")
        : (long)decimal.Ceiling(RawToman);

    /// <summary>Calculates metered components once for catalog, manual and explanatory rates.</summary>
    /// <param name="trafficGb">Positive selected whole GB after catalog and audience validation.</param>
    /// <param name="days">Nonnegative term in days. Zero selects lifetime instead of daily pricing.</param>
    /// <param name="perGb">Nonnegative toman per GB from the same role or storefront.</param>
    /// <param name="perDay">Nonnegative toman per finite day; ignored for lifetime.</param>
    /// <param name="lifetimeMultiplier">Finite positive catalog multiplier for zero days; ignored for finite terms.</param>
    /// <returns>Exact subtotals and total in decimal toman; read TotalToman for the unit ceiling.</returns>
    /// <remarks>Does not look up rates, change an order, debit a wallet or validate an audience.</remarks>
    /// <exception cref="InvalidOperationException">The quantity, term or an applicable rate is invalid.</exception>
    /// <exception cref="OverflowException">The multiplier or intermediate calculation exceeds decimal range.</exception>
    /// <example><code>var unit = MeteredPrice.Calculate(1, 0, 3501, 0, 1.125).TotalToman; // 3939</code></example>
    public static MeteredPrice Calculate(int trafficGb, int days, decimal perGb, decimal perDay, double lifetimeMultiplier)
    {
        if (trafficGb <= 0 || days < 0 || perGb < 0 || (days > 0 && perDay < 0))
            throw new InvalidOperationException("Invalid metered quantity, duration or rate.");

        var traffic = trafficGb * perGb;
        if (days > 0)
        {
            var duration = days * perDay;
            return new(traffic, duration, traffic + duration);
        }

        if (!double.IsFinite(lifetimeMultiplier) || lifetimeMultiplier <= 0)
            throw new InvalidOperationException("Lifetime multiplier must be finite and positive.");

        // Convert the catalog double before multiplication, never the monetary result afterwards.
        return new(traffic, 0, traffic * Convert.ToDecimal(lifetimeMultiplier));
    }

    /// <summary>Prices a paid colleague trial from its exact byte quota, not the rounded display size.</summary>
    /// <param name="bytes">Positive trial quota in bytes from the validated grant.</param>
    /// <param name="days">Positive trial duration in whole days.</param>
    /// <param name="perGb">Nonnegative colleague toman per 1,073,741,824 bytes.</param>
    /// <param name="perDay">Nonnegative colleague toman per day.</param>
    /// <returns>Positive whole-toman charge, rounded up once after adding both components.</returns>
    /// <exception cref="InvalidOperationException">The grant or rate is invalid or the paid trial would be free.</exception>
    /// <exception cref="OverflowException">The calculation cannot fit in signed 64-bit toman.</exception>
    /// <example><code>var amount = MeteredPrice.Trial(104857600, 3, 3500, 500);</code></example>
    public static long Trial(long bytes, int days, long perGb, long perDay)
    {
        if (bytes <= 0 || days <= 0 || perGb < 0 || perDay < 0)
            throw new InvalidOperationException("Invalid paid trial quantity or rate.");
        var price = (long)decimal.Ceiling((decimal)bytes / (1L << 30) * perGb + (decimal)days * perDay);
        return price > 0 ? price : throw new InvalidOperationException("A paid colleague test must have a positive price.");
    }
}
