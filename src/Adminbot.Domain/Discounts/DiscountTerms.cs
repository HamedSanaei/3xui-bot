using Adminbot.Domain.Pricing;

namespace Adminbot.Domain.Discounts;

/// <summary>Numerical decision for an active, in-scope code; does not imply a reservation.</summary>
public enum DiscountDecision
{
    /// <summary>The gross amount or colleague cost is invalid, or the minimum was not reached.</summary>
    MinimumOrder,
    /// <summary>No whole toman can be removed without crossing the cost floor.</summary>
    NoAvailableMargin,
    /// <summary>Kind, amount, percentage or optional cap contradict one another.</summary>
    InvalidDefinition,
    /// <summary>A positive reduction was calculated; checkout still needs a current reservation.</summary>
    Eligible
}

/// <summary>Immutable numeric terms of one tenant code, independent of its identity and capacity.</summary>
/// <param name="Kind">Exact persisted code kind, not a customer-facing label.</param>
/// <param name="FixedToman">Positive whole-toman reduction for a fixed code only.</param>
/// <param name="Percent">Whole percentage points from 1 to 100 for a percentage code only.</param>
/// <param name="MaximumToman">Optional positive whole-toman cap, applicable to either kind.</param>
public readonly record struct DiscountTerms(string Kind, long? FixedToman, int? Percent, long? MaximumToman)
{
    /// <summary>Stable persisted kind for a fixed reduction.</summary>
    public const string Fixed = "fixed";

    /// <summary>Stable persisted kind for a percentage reduction.</summary>
    public const string Percentage = "percent";

    /// <summary>Whether the owner supplied exactly one compatible reduction and a valid optional cap.</summary>
    public bool IsValid => MaximumToman is null or > 0 && Kind switch
    {
        Fixed => FixedToman > 0 && Percent is null,
        Percentage => Percent is >= 1 and <= 100 && FixedToman is null,
        _ => false
    };

    /// <summary>Prices a single eligible storefront code using the same failure order at preview and admission.</summary>
    /// <param name="gross">Storefront sale after markup and ceiling, in whole toman.</param>
    /// <param name="cost">Nonnegative colleague cost for this order in whole toman.</param>
    /// <param name="minimum">Code minimum in whole toman; zero means no minimum.</param>
    /// <param name="reduction">Positive whole-toman discount on eligibility, zero on any failure.</param>
    /// <returns>Numeric eligibility only. Recheck the active code revision, scope, capacity and exact quote before reserving.</returns>
    /// <remarks>Floor a percentage of gross, then cap by the optional maximum and remaining margin. No writes.</remarks>
    /// <example><code>var result = terms.Evaluate(129603, 108002, 0, out var discount);</code></example>
    public DiscountDecision Evaluate(long gross, long cost, long minimum, out long reduction)
    {
        reduction = 0;
        if (gross <= 0 || cost < 0 || gross < minimum) return DiscountDecision.MinimumOrder;
        if (gross <= cost) return DiscountDecision.NoAvailableMargin;
        if (!IsValid) return DiscountDecision.InvalidDefinition;

        // Decimal multiplication keeps the percentage safe even at the upper end of the long range.
        var amount = FixedToman ?? (long)decimal.Floor((decimal)gross * Percent!.Value / 100M);
        reduction = Math.Min(Math.Min(amount, MaximumToman ?? amount), PricePolicy.Margin(gross, cost));
        return reduction > 0 ? DiscountDecision.Eligible : DiscountDecision.NoAvailableMargin;
    }

    /// <summary>Checks arithmetic evidence in a previously displayed discounted quote before admission.</summary>
    /// <param name="gross">Fresh positive pre-discount sale in whole toman.</param>
    /// <param name="cost">Matching nonnegative colleague cost in whole toman.</param>
    /// <param name="reduction">Displayed positive discount in whole toman.</param>
    /// <param name="net">Displayed payable amount in whole toman.</param>
    /// <returns>True only for a balanced, positive reduction that preserves cost. Not proof of ownership or availability.</returns>
    /// <example><code>var valid = DiscountTerms.Matches(129603, 108002, 12960, 116643);</code></example>
    public static bool Matches(long gross, long cost, long reduction, long net) =>
        cost >= 0 && gross > cost && reduction > 0 && reduction <= PricePolicy.Margin(gross, cost)
        && net == gross - reduction;
}
