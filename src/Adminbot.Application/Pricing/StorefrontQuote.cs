using Adminbot.Domain.Pricing;

namespace Adminbot.Application.Pricing;

/// <summary>Quotes a single authorized tenant purchase or renewal before any optional discount.</summary>
/// <remarks>Both roles must describe the same catalog snapshot. No store, customer or order is retained;
/// callers bind the result to the current tenant and revalidate before admission, never after payment.</remarks>
public sealed record StorefrontQuote
{
    /// <summary>Customer gross in whole toman before any code or provider fee.</summary>
    public long SalePriceToman { get; }

    /// <summary>Owner's colleague cost in whole toman; never exposed in customer messages.</summary>
    public long BaseCostToman { get; }

    /// <summary>Nonnegative quoted gross profit; a discount reduces this before settlement.</summary>
    public long ProfitToman => Math.Max(0, PricePolicy.Margin(SalePriceToman, BaseCostToman));

    /// <summary>Captures the two whole-toman amounts after the chosen strategy succeeds.</summary>
    /// <param name="sale">Final undiscounted customer amount.</param>
    /// <param name="cost">Same-selection colleague amount, not a wallet debit.</param>
    private StorefrontQuote(long sale, long cost) => (SalePriceToman, BaseCostToman) = (sale, cost);

    /// <summary>Applies the selected storefront's percentage policy to already rounded catalog totals.</summary>
    /// <param name="publicToman">Global public whole-toman total for this account.</param>
    /// <param name="costToman">Matching nonnegative colleague total in whole toman.</param>
    /// <param name="markupPercent">Store markup in whole percentage points. Nonpositive selects public pricing.</param>
    /// <param name="fixedPublic">True only for a plan explicitly configured to bypass both markup and the cost floor.</param>
    /// <returns>Immutable gross, cost and profit. Authorization and subsequent discounts are separate.</returns>
    /// <remarks>Ceiling applies to the marked-up account, not individual display rates. No reservation or wallet mutation.</remarks>
    /// <exception cref="OverflowException">Marked-up sale exceeds signed 64-bit toman.</exception>
    /// <example><code>var quote = StorefrontQuote.Percentage(159500, 127600, 20, false);</code></example>
    public static StorefrontQuote Percentage(long publicToman, long costToman, int markupPercent, bool fixedPublic)
    {
        if (fixedPublic) return new(publicToman, costToman);
        var raw = new RoleRates(publicToman, costToman).WithMarkup(markupPercent);
        return new(Math.Max(costToman, (long)decimal.Ceiling(raw)), costToman);
    }

    /// <summary>Prices a manual metered selection after the store's individual rates have passed their floors.</summary>
    /// <param name="costToman">Matching whole-account colleague cost in toman.</param>
    /// <param name="trafficGb">Positive catalog-approved whole GB.</param>
    /// <param name="days">Nonnegative term; zero means lifetime.</param>
    /// <param name="perGb">Store-specific positive whole toman per GB.</param>
    /// <param name="perDay">Validated store daily price in whole toman; national uses the colleague rate.</param>
    /// <param name="multiplier">Catalog lifetime factor, ignored for a finite term.</param>
    /// <returns>Quote or null for a zero or below-cost total; never falls back to markup.</returns>
    /// <exception cref="InvalidOperationException">The metered selection or applicable multiplier is invalid.</exception>
    /// <exception cref="OverflowException">A subtotal or total exceeds supported monetary range.</exception>
    /// <example><code>var quote = StorefrontQuote.ManualMetered(50000, 10, 30, 6000, 600, 1);</code></example>
    public static StorefrontQuote? ManualMetered(long costToman, int trafficGb, int days, long perGb, long perDay, double multiplier) =>
        Manual(MeteredPrice.Calculate(trafficGb, days, perGb, perDay, multiplier).TotalToman, costToman);

    /// <summary>Checks a manual fixed plan or rounded metered total against the current account cost.</summary>
    /// <param name="saleToman">Manual whole-toman total belonging to the selected tenant only.</param>
    /// <param name="costToman">Matching nonnegative whole-toman colleague cost.</param>
    /// <returns>Quote when positive and at least cost; null means unavailable, not a free or public-priced sale.</returns>
    /// <example><code>var quote = StorefrontQuote.Manual(256000, 255000);</code></example>
    public static StorefrontQuote? Manual(long saleToman, long costToman) =>
        PricePolicy.CoversCost(saleToman, costToman) ? new(saleToman, costToman) : null;
}
