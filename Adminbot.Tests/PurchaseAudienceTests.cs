using Adminbot.Domain;
using Xunit;

public sealed partial class ConcurrencyTests
{
    /// <summary>Characterizes owned and tenant authorization for the same saved unlimited selection and both price roles.</summary>
    /// <remarks>
    /// Reclassifies a normal unlimited key in a private catalog copy. Neither its name nor the requested price role
    /// grants access. A stale colleague button must fail after role loss, before provisioning or wallet work.
    /// </remarks>
    [Fact]
    public void Unlimited_selection_rechecks_audience_independently_of_role_price_and_key()
    {
        using var databases = new Databases();
        var catalog = WriteTenantCatalog(databases, root =>
        {
            var service = root["services"]!.Single(s => (string?)s["key"] == "unlimited");
            var plan = service["unlimitedPlans"]!.Single(p => (string?)p["key"] == "u2-m1");
            plan["ownedColleagueOnly"] = true;
            plan["tenantVisible"] = true;
            plan["price"]!["user"] = 120_000;
            plan["price"]!["colleague"] = 100_000;
        });
        var service = BuildPurchaseService(databases, catalog, "http://127.0.0.1:1");
        var selection = new XuiV3PurchaseSelection { ServiceKey = "unlimited", UnlimitedPlanKey = "u2-m1" };
        const string callback = "x3:upl:unlimited:u2-m1";
        Assert.Contains(service.BuildUnlimitedPlanKeyboard("unlimited", true).InlineKeyboard.SelectMany(r => r),
            button => button.CallbackData == callback);
        Assert.DoesNotContain(service.BuildUnlimitedPlanKeyboard("unlimited", false).InlineKeyboard.SelectMany(r => r),
            button => button.CallbackData == callback);
        Assert.Equal(100_000L, service.ResolveOwnedPurchase(selection, true).PriceToman);
        Assert.Throws<InvalidOperationException>(() => service.ResolveOwnedPurchase(selection, false));
        Assert.Equal(120_000L, service.ResolveTenantPurchase(selection, false).PriceToman);
        Assert.Equal(100_000L, service.ResolveTenantPurchase(selection, true).PriceToman);
    }
}
