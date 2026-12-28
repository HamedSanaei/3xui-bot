using Adminbot.Application.Pricing;
using Adminbot.Domain;
using Adminbot.Domain.Discounts;
using Adminbot.Domain.Pricing;
using Adminbot.Services;
using Xunit;

/// <summary>Regression vectors for prices before a payment, reservation, wallet movement or XUI mutation.</summary>
/// <remarks>All money is whole toman except explanatory tariff components. No live configuration or database.</remarks>
public sealed class PricingPolicyTests
{
    /// <summary>Checks one authorized public/colleague pair, with fixed public precedence even below cost.</summary>
    /// <param name="customer">Synthetic public unit price in whole toman.</param>
    /// <param name="cost">Colleague price for the same unit in whole toman.</param>
    /// <param name="markup">Store percentage points; negative exercises legacy nonpositive handling.</param>
    /// <param name="fixedPublic">True to ignore the markup and ordinary sale floor.</param>
    /// <param name="sale">Expected customer gross before discounts, in whole toman.</param>
    /// <param name="profit">Expected nonnegative quoted margin in whole toman.</param>
    [Theory]
    [InlineData(159500, 127600, 0, false, 159500, 31900)]
    [InlineData(159500, 127600, 20, false, 153120, 25520)]
    [InlineData(159500, 127600, 100, false, 255200, 127600)]
    [InlineData(159500, 127600, 100, true, 159500, 31900)]
    [InlineData(90, 100, 5, true, 90, 0)]
    [InlineData(90, 100, 0, false, 100, 0)]
    [InlineData(150, 100, -10, false, 150, 50)]
    [InlineData(150, 101, 1, false, 103, 2)]
    public void Storefront_percentage_applies_to_the_account(long customer, long cost, int markup,
        bool fixedPublic, long sale, long profit)
    {
        var quote = StorefrontQuote.Percentage(customer, cost, markup, fixedPublic);
        Assert.Equal((sale, cost, profit), (quote.SalePriceToman, quote.BaseCostToman, quote.ProfitToman));
    }

    /// <summary>Preserves the different rounding stages of finite rates, lifetime sales, batches and trials.</summary>
    /// <remarks>Rounding individual tariff lines, bulk totals or fractional trial GB would change these results.</remarks>
    [Fact]
    public void Metered_role_and_quantity_boundaries_are_distinct()
    {
        var rates = new RoleRates(5000, 3501);
        Assert.Equal(5000, rates.ForRole(false));
        Assert.Equal(3501, rates.ForRole(true));
        Assert.Equal(5000, rates.WithMarkup(0));
        Assert.Equal(5251.5M, rates.WithMarkup(50));
        var finite = MeteredPrice.Calculate(2, 3, rates.WithMarkup(50), 750, double.NaN);
        Assert.Equal(new MeteredPrice(10503, 2250, 12753), finite);
        var lifetime = MeteredPrice.Calculate(1, 0, 3501, 250, 1.125);
        Assert.Equal(new MeteredPrice(3501, 0, 3938.625M), lifetime);
        Assert.Equal(7878, PricePolicy.ForAccounts(lifetime.TotalToman, 2));
        Assert.Equal(0, PricePolicy.ForAccounts(lifetime.TotalToman, 0));
        Assert.Equal(1842, MeteredPrice.Trial(100 * 1024 * 1024, 3, 3500, 500));
    }

    /// <summary>Checks manual amount and rate floors, including a national offering with no daily override.</summary>
    /// <remarks>The authenticated store's normal daily rate must never leak into national or another store.</remarks>
    [Fact]
    public void Manual_rates_are_isolated_and_cannot_fall_back_to_percent()
    {
        Assert.Null(StorefrontQuote.Manual(0, 0));
        Assert.Null(StorefrontQuote.Manual(100, 101));
        Assert.Null(StorefrontQuote.ManualMetered(101, 1, 0, 100, 0, 1));
        Assert.Equal(0, StorefrontQuote.Manual(101, 101)!.ProfitToman);
        Assert.True(PricePolicy.CoversCost(0, 0, allowZero: true));
        Assert.False(PricePolicy.CoversCost(null, 0, allowZero: true));

        var national = new XuiV3ServiceDefinition
        {
            Key = "national", PricePerGb = new() { User = 150, Colleague = 101 },
            PricePerDay = new() { User = 10, Colleague = 5 }
        };
        var store = new BotInstance
        {
            TenantPricingMode = TenantPricingModes.Manual, TenantNormalPricePerDayToman = 250,
            TenantNationalPricePerGbToman = 125, TenantPriceMarkupPercent = 100
        };
        var cost = new XuiV3ResolvedPurchase { Service = national, PriceToman = 217, TrafficGb = 2, DurationDays = 3 };
        Assert.Equal(5, TenantStorefrontPricing.EffectiveRate(store, national, true));
        Assert.Equal(125, TenantStorefrontPricing.EffectiveRate(store, national, false));
        Assert.Equal(265, TenantStorefrontPricing.CalculateManualSale(store, cost, null));
        store.TenantNationalPricePerGbToman = 100;
        Assert.Throws<TenantPriceUnavailableException>(() => TenantStorefrontPricing.CalculateManualSale(store, cost, null));
        store.TenantNationalPricePerGbToman = null;
        Assert.Throws<TenantPriceUnavailableException>(() => TenantStorefrontPricing.EffectiveRate(store, national, false));
        store.TenantNationalPricePerGbToman = long.MaxValue;
        Assert.Throws<TenantPriceUnavailableException>(() => TenantStorefrontPricing.Quote(store, cost, cost, null));
        store.TenantPricingMode = "unknown";
        Assert.Throws<TenantPriceUnavailableException>(() => TenantStorefrontPricing.Quote(store, cost, cost, null));
    }

    /// <summary>Exercises invalid terms, zero-cost paid trials and maximum-range math without any funding action.</summary>
    /// <remarks>Invalid amounts and overflows must stop before a caller receives a payable total.</remarks>
    [Fact]
    public void Invalid_inputs_never_wrap_into_a_price()
    {
        Assert.Throws<InvalidOperationException>(() => MeteredPrice.Calculate(0, 1, 10, 1, 1));
        Assert.Throws<InvalidOperationException>(() => MeteredPrice.Calculate(1, -1, 10, 1, 1));
        Assert.Throws<InvalidOperationException>(() => MeteredPrice.Calculate(1, 1, -1, 1, 1));
        Assert.Throws<InvalidOperationException>(() => MeteredPrice.Calculate(1, 1, 10, -1, 1));
        Assert.Throws<InvalidOperationException>(() => MeteredPrice.Calculate(1, 0, 10, 1, double.NaN));
        Assert.Throws<InvalidOperationException>(() => MeteredPrice.Calculate(1, 0, 10, 1, 0));
        Assert.Throws<InvalidOperationException>(() => MeteredPrice.Trial(1, 1, 0, 0));
        Assert.Throws<InvalidOperationException>(() => MeteredPrice.Trial(0, 1, 1, 1));
        Assert.Throws<InvalidOperationException>(() => MeteredPrice.Trial(1, 0, 1, 1));
        Assert.Throws<InvalidOperationException>(() => MeteredPrice.Trial(1, 1, -1, 1));
        Assert.Throws<InvalidOperationException>(() => MeteredPrice.Trial(1, 1, 1, -1));
        Assert.Throws<OverflowException>(() => MeteredPrice.Calculate(2, 0, long.MaxValue, 0, 0.25).TotalToman);
        Assert.Throws<OverflowException>(() => MeteredPrice.Calculate(1, 2, 1, long.MaxValue, 1).TotalToman);
        Assert.Throws<OverflowException>(() => MeteredPrice.Calculate(1, 1, long.MaxValue, 1, 1).TotalToman);
        Assert.Throws<OverflowException>(() => StorefrontQuote.Percentage(1, long.MaxValue, 1, false));
        Assert.Throws<OverflowException>(() => PricePolicy.ForAccounts(long.MaxValue, 2));
    }

    /// <summary>Protects the failure precedence and floor-before-cap rules used during discount admission.</summary>
    /// <remarks>Even a valid price does not reserve capacity. An altered net or below-cost quote cannot be confirmed.</remarks>
    [Fact]
    public void Discount_minimum_kind_cap_and_margin_are_checked_in_order()
    {
        var invalid = new DiscountTerms("other", 1, null, null);
        Assert.Equal(DiscountDecision.MinimumOrder, invalid.Evaluate(0, 0, 0, out _));
        Assert.Equal(DiscountDecision.MinimumOrder, invalid.Evaluate(1, -1, 0, out _));
        Assert.Equal(DiscountDecision.MinimumOrder, invalid.Evaluate(1, 1, 2, out _));
        Assert.Equal(DiscountDecision.NoAvailableMargin, invalid.Evaluate(1, 1, 1, out _));
        Assert.Equal(DiscountDecision.InvalidDefinition, invalid.Evaluate(2, 1, 1, out _));
        Assert.False(new DiscountTerms("fixed", 1, 20, null).IsValid);
        Assert.False(new DiscountTerms("fixed", 0, null, null).IsValid);
        Assert.False(new DiscountTerms("percent", 1, 25, null).IsValid);
        Assert.False(new DiscountTerms("percent", null, 0, null).IsValid);
        Assert.False(new DiscountTerms("percent", null, 101, null).IsValid);
        Assert.False(new DiscountTerms("percent", null, 25, 0).IsValid);
        var percent = new DiscountTerms("percent", null, 25, null);
        Assert.Equal(DiscountDecision.NoAvailableMargin, percent.Evaluate(3, 1, 0, out var zero));
        Assert.Equal(0, zero);
        Assert.Equal(DiscountDecision.Eligible, percent.Evaluate(long.MaxValue, 0, 0, out var share));
        Assert.Equal(long.MaxValue / 4, share);
        var capped = new DiscountTerms("fixed", 90, null, 50);
        Assert.Equal(DiscountDecision.Eligible, capped.Evaluate(100, 60, 100, out var cut));
        Assert.Equal(40, cut);
        Assert.True(DiscountTerms.Matches(100, 60, 40, 60));
        Assert.False(DiscountTerms.Matches(100, 60, 40, 61));
        Assert.False(DiscountTerms.Matches(100, 60, 41, 59));
        Assert.False(DiscountTerms.Matches(100, 60, 0, 100));
        Assert.False(DiscountTerms.Matches(100, -1, 40, 60));
    }
}
