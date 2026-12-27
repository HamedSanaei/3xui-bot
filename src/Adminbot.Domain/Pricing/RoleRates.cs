namespace Adminbot.Domain.Pricing;

/// <summary>Two whole-toman rates for the same catalog unit or the same resolved account.</summary>
/// <param name="PublicToman">Customer rate for that unit, before storefront policy or discounts.</param>
/// <param name="ColleagueToman">Colleague rate from the same catalog snapshot, also the storefront cost.</param>
/// <remarks>These amounts carry no audience permission. Callers authorize the offering separately.</remarks>
public readonly record struct RoleRates(long PublicToman, long ColleagueToman)
{
    /// <summary>Selects the catalog amount without applying storefront rules.</summary>
    /// <param name="isColleague">True for an owned colleague or a tenant cost lookup; false for public pricing.</param>
    /// <returns>The requested role's whole-toman amount, not necessarily a tenant customer's price.</returns>
    /// <example><code>var cost = new RoleRates(65000, 50000).ForRole(true);</code></example>
    public long ForRole(bool isColleague) => isColleague ? ColleagueToman : PublicToman;

    /// <summary>Applies storefront markup without rounding per-unit display rates.</summary>
    /// <param name="markupPercent">Whole percentage points from the selected store. Nonpositive uses public pricing.</param>
    /// <returns>Exact decimal toman for display or subsequent whole-account rounding.</returns>
    /// <remarks>For a payable price supply the already rounded role totals, never the sum of rounded marked-up rates.</remarks>
    /// <example><code>var rate = new RoleRates(5000, 3501).WithMarkup(50); // 5251.5</code></example>
    public decimal WithMarkup(int markupPercent) =>
        markupPercent > 0 ? ColleagueToman * (1M + markupPercent / 100M) : PublicToman;
}
