namespace Adminbot.Domain.Pricing;

/// <summary>Shared whole-toman boundaries for one sale, without access to state or payment methods.</summary>
public static class PricePolicy
{
    /// <summary>Validates one manually entered rate against the matching current colleague rate.</summary>
    /// <param name="rate">Optional whole-toman rate from this storefront's draft or active settings.</param>
    /// <param name="cost">Nonnegative whole-toman colleague rate for the same unit or plan.</param>
    /// <param name="allowZero">True only for a daily component, which may be free if its cost is zero.</param>
    /// <returns>True if the rate exists, covers cost and is positive when required.</returns>
    /// <example><code>if (!PricePolicy.CoversCost(planPrice, colleaguePrice)) return;</code></example>
    public static bool CoversCost(long? rate, long cost, bool allowZero = false) =>
        rate >= cost && (allowZero || rate > 0);

    /// <summary>Returns the remaining margin after any reduction to the customer price.</summary>
    /// <param name="sale">Gross or discounted sale in whole toman, from one tenant order.</param>
    /// <param name="cost">Nonnegative colleague cost in whole toman for the same order.</param>
    /// <returns>Signed difference; an explicitly fixed public tariff may be below cost before the quote's profit floor.</returns>
    /// <remarks>Does not post a ledger entry. Admission revalidates the net amount separately.</remarks>
    /// <example><code>var margin = PricePolicy.Margin(116643, 108002);</code></example>
    public static long Margin(long sale, long cost) => sale - cost;

    /// <summary>Totals an already rounded unit price for a requested or successful set of identical accounts.</summary>
    /// <param name="unitToman">Whole-toman price from an authorized selection or an explicit issuance override.</param>
    /// <param name="count">Normalized request count or actual successful count; zero successes cost zero.</param>
    /// <returns>Whole-toman amount for the given accounts, without any new rounding or wallet activity.</returns>
    /// <exception cref="OverflowException">The total cannot fit in signed 64-bit toman.</exception>
    /// <example><code>var total = PricePolicy.ForAccounts(3939, 2);</code></example>
    public static long ForAccounts(long unitToman, int count) => checked(unitToman * count);
}
