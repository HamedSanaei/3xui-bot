using System.Text.Json.Nodes;
using Adminbot.Domain;
using Adminbot.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

/// <summary>Exercises conversion and promotion using disposable host roots, never the operator's private settings.</summary>
/// <remarks>Only the tracked illustrative defaults and public catalog are copied. No database, bot or payment is started.</remarks>
public sealed class ConfigurationLayoutTests : IDisposable
{
    /// <summary>Unique temporary content root used by this test only.</summary>
    private readonly string _root = Directory.CreateTempSubdirectory("layout-").FullName;

    /// <summary>Absolute legacy source whose original bytes must survive conversion and panel edits.</summary>
    private string Legacy => Path.Combine(_root, "Data", "configuration.json");

    /// <summary>Candidate module directory, inert until the separate parity gate succeeds.</summary>
    private string Split => Path.Combine(_root, "Data", "Configuration");

    /// <summary>Builds a synthetic deployment with a custom relative catalog and an unknown extension.</summary>
    /// <remarks>Includes a nested token to catch accidental credential copies into the Telegram module.</remarks>
    public ConfigurationLayoutTests()
    {
        var data = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Data"));
        Directory.CreateDirectory(Path.GetDirectoryName(Legacy)!);
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(data, "configuration.example.json")))!.AsObject();
        json["xuiV3ServicePlansPath"] = "custom.json";
        json["extension"] = new JsonObject { ["future"] = "synthetic-secret" };
        json["bots"]![0]!["token"] = "synthetic-token";
        File.WriteAllText(Legacy, json.ToJsonString());
        File.Copy(Path.Combine(data, "xui-v3-service-plans.json"), Path.Combine(_root, "custom.json"));
    }

    /// <summary>Discards only the synthetic directory owned by the current test instance.</summary>
    public void Dispose() => Directory.Delete(_root, true);

    /// <summary>Every typed setting has one editor owner, except the fixed split catalog location.</summary>
    /// <remarks>An omitted setting keeps its CLR default. Credential fields in generated schemas contain references only.</remarks>
    [Fact]
    public void Generated_schemas_cover_the_real_options_without_exposing_secret_defaults()
    {
        var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var module in ConfigurationSections.Modules)
        {
            var schema = ConfigurationSchema.Create(module);
            foreach (var (key, value) in schema["properties"]!.AsObject())
            {
                if (key == "$module") continue;
                Assert.True(all.Add(key));
                Assert.Equal(module, ConfigurationSections.Owner(key));
                Assert.NotNull(value!["x-apply"]);
                if (ConfigurationSections.Protected(key, true)) Assert.Equal("#/$defs/private", (string?)value["$ref"]);
            }
        }
        var expected = typeof(AppConfig).GetProperties().Select(p => p.Name).Where(key => key != nameof(AppConfig.XuiV3ServicePlansPath));
        Assert.True(all.SetEquals(expected));
        Assert.Throws<ArgumentException>(() => ConfigurationSchema.Create("unknown"));
    }

    /// <summary>Export is non-destructive, preserves unknown fields and binds the same defaults and both price roles.</summary>
    /// <remarks>Shared placement must not merge service identity or grant owned buyers access to colleague-only Eco.</remarks>
    [Fact]
    public void Export_and_explicit_cutover_preserve_effective_settings_and_quotes()
    {
        var original = File.ReadAllBytes(Legacy);
        ConfigurationTransfer.Export(_root);
        Assert.False(new ApplicationConfigurationSource(_root).IsSplit);
        Assert.Throws<IOException>(() => ConfigurationTransfer.Export(_root));
        foreach (var file in Directory.GetFiles(Split, "*.json"))
            Assert.DoesNotContain("synthetic-", File.ReadAllText(file));
        var catalog = File.ReadAllText(Path.Combine(Split, "service-plans.json"));
        Assert.Contains("inboundGroup", catalog);
        Assert.Contains("planPolicies", catalog);
        using var before = new ApplicationConfigurationSource(_root).LoadValidated(watch: false);
        ConfigurationTransfer.Verify(_root, activate: true);
        using var after = new ApplicationConfigurationSource(_root).LoadValidated(watch: false);
        Assert.Equal("synthetic-secret", after["extension:future"]);
        Assert.Equal("synthetic-token", after["bots:0:token"]);
        Assert.Equal(original, File.ReadAllBytes(Legacy));
        var left = new XuiV3PurchaseService(before);
        var right = new XuiV3PurchaseService(after);
        Assert.Equal(left.LoadCatalog().Services.Count, right.LoadCatalog().Services.Count);
        var eco = new XuiV3PurchaseSelection { ServiceKey = "unlimited", UnlimitedPlanKey = "eco-m1" };
        Assert.Throws<InvalidOperationException>(() => right.ResolveOwnedPurchase(eco, false));
        Assert.Equal(left.ResolveOwnedPurchase(eco, true).PriceToman, right.ResolveOwnedPurchase(eco, true).PriceToman);
        foreach (var selection in new[] { eco, new XuiV3PurchaseSelection { ServiceKey = "normal", TrafficGb = 10, DurationKey = "m1" } })
        {
            var pair = right.ResolveTenantQuote(selection);
            Assert.Equal(left.ResolveTenantPurchase(selection, false).PriceToman, pair.Public.PriceToman);
            Assert.Equal(left.ResolveTenantPurchase(selection, true).PriceToman, pair.Cost.PriceToman);
            Assert.Same(pair.Public.Service, pair.Cost.Service);
        }
    }

    /// <summary>Proves partial edits, bad references, duplicated keys and even valid but unequal settings cannot activate.</summary>
    /// <param name="fault">Synthetic corruption applied only to the private candidate tree.</param>
    /// <remarks>The original layout must remain usable and no cutover marker may exist after any failure.</remarks>
    [Theory]
    [InlineData("missing")]
    [InlineData("truncated")]
    [InlineData("duplicate")]
    [InlineData("wrong-owner")]
    [InlineData("group")]
    [InlineData("policy")]
    [InlineData("secret")]
    [InlineData("different")]
    public void Incomplete_or_different_configuration_never_activates(string fault)
    {
        ConfigurationTransfer.Export(_root);
        var module = Path.Combine(Split, "telegram.json");
        var plans = Path.Combine(Split, "service-plans.json");
        var catalog = JsonNode.Parse(File.ReadAllText(plans))!;
        var settings = JsonNode.Parse(File.ReadAllText(module))!;
        switch (fault)
        {
            case "missing": File.Delete(module); break;
            case "truncated": File.WriteAllText(module, """{"$module":"telegram"}"""); break;
            case "duplicate": File.WriteAllText(module, """{"$module":"telegram","bots":[],"BOTS":[]}"""); break;
            case "wrong-owner":
                settings["atlasPayEnabled"] = false;
                File.WriteAllText(module, settings.ToJsonString());
                break;
            case "group": catalog["services"]![0]!["inboundGroup"] = "unknown"; break;
            case "policy": catalog["planPolicies"] = new JsonObject(); break;
            case "secret": File.Delete(Path.Combine(Split, SplitSettings.PrivateFile)); break;
            case "different": catalog["services"]![0]!["pricePerGb"]!["user"] = 1; break;
        }
        File.WriteAllText(plans, catalog.ToJsonString());
        var error = Record.Exception(() => ConfigurationTransfer.Verify(_root, activate: true));
        Assert.True(error is InvalidDataException or IOException);
        Assert.DoesNotContain("synthetic-", error.ToString());
        Assert.False(new ApplicationConfigurationSource(_root).IsSplit);
    }

    /// <summary>One rejected generation must not publish its valid settings or displace the validated catalog.</summary>
    /// <remarks>After repair both documents reload; an earlier quote and a mutated detached DTO cannot affect the new price.</remarks>
    [Fact]
    public void Invalid_reload_preserves_both_settings_and_quotes_until_repaired()
    {
        ConfigurationTransfer.Export(_root);
        ConfigurationTransfer.Verify(_root, true);
        var source = new ApplicationConfigurationSource(_root);
        using var root = source.LoadValidated(false);
        var purchase = new XuiV3PurchaseService(root);
        var selection = new XuiV3PurchaseSelection { ServiceKey = "normal", TrafficGb = 10, DurationKey = "m1" };
        var quote = purchase.ResolveTenantQuote(selection);
        var old = quote.Public.PriceToman;
        quote.Public.Service.PricePerGb.User = 0;
        var file = Path.Combine(Split, "service-plans.json");
        var catalog = JsonNode.Parse(File.ReadAllText(file))!;
        var telegram = source.EditorPath("latestClientDownloadEnabled");
        var module = JsonNode.Parse(File.ReadAllText(telegram))!;
        var initial = root.Get<AppConfig>()!.LatestClientDownloadEnabled;
        module["latestClientDownloadEnabled"] = !initial;
        File.WriteAllText(telegram, module.ToJsonString());
        File.WriteAllText(file, "{}");
        Assert.Throws<InvalidDataException>(() => root.Reload());
        Assert.Equal(initial, root.Get<AppConfig>()!.LatestClientDownloadEnabled);
        Assert.Equal(old, purchase.ResolveTenantQuote(selection).Public.PriceToman);
        var rate = catalog["services"]!.AsArray().Single(s => (string?)s!["key"] == "normal")!["pricePerGb"]!;
        rate["user"] = rate["user"]!.GetValue<long>() + 1;
        File.WriteAllText(file, catalog.ToJsonString());
        root.Reload();
        Assert.NotEqual(initial, root.Get<AppConfig>()!.LatestClientDownloadEnabled);
        Assert.Equal(old + 10, purchase.ResolveTenantQuote(selection).Public.PriceToman);
        Assert.Equal(old, quote.Public.PriceToman);
        File.Delete(telegram);
        Assert.Throws<FileNotFoundException>(() => new ApplicationConfigurationSource(_root).LoadValidated(false));
    }

    /// <summary>Concurrent panel writes share one file gate; a failed save never changes the live permission revision.</summary>
    /// <returns>A task after both edits, a fresh read and a simulated failed phone-control save.</returns>
    /// <remarks>Neither the original nor a sibling module may be rewritten during a Telegram toggle.</remarks>
    [Fact]
    public async Task Concurrent_panel_edits_only_change_their_owner_and_failed_save_keeps_state()
    {
        ConfigurationTransfer.Export(_root);
        ConfigurationTransfer.Verify(_root, true);
        var source = new ApplicationConfigurationSource(_root);
        var path = source.EditorPath(PhoneVerificationSettings.ConfigurationPropertyName);
        var unchanged = Directory.GetFiles(Split, "*", SearchOption.AllDirectories)
            .Append(Legacy).Where(file => file != path).ToDictionary(file => file, File.ReadAllBytes);
        await Task.WhenAll(
            RootBooleanJsonFileEditor.SetAsync(path, "OwnedPhoneVerificationRequired", false),
            RootBooleanJsonFileEditor.SetAsync(path, "LatestClientDownloadEnabled", true));
        using var current = source.LoadValidated(false);
        var options = current.Get<AppConfig>()!;
        Assert.False(options.OwnedPhoneVerificationRequired);
        Assert.True(options.LatestClientDownloadEnabled);
        foreach (var file in unchanged) Assert.Equal(file.Value, File.ReadAllBytes(file.Key));
        var phone = new PhoneVerificationSettings(options, path);
        var snapshot = phone.Snapshot;
        File.Delete(path);
        Assert.False(await phone.SetRequiredAsync(true, snapshot.Revision));
        Assert.Same(snapshot, phone.Snapshot);
    }

    /// <summary>Compares actual tenant purchase and renewal quote inputs before and after switching layouts.</summary>
    /// <param name="mode">The tenant's persisted percentage or manual scheme, independent of owned visibility.</param>
    /// <param name="expected">Expected sale for ten GB and thirty days, in whole toman.</param>
    /// <returns>A task after both isolated dependency scopes have been disposed.</returns>
    /// <remarks>Prices are checked at the real calculator, not by recomputing production formulas in the test.</remarks>
    [Theory]
    [InlineData(TenantPricingModes.Percent, 75000)]
    [InlineData(TenantPricingModes.Manual, 78000)]
    public async Task Tenant_price_and_cost_are_stable_across_cutover(string mode, long expected)
    {
        ConfigurationTransfer.Export(_root);
        foreach (var activate in new[] { false, true })
        {
            ConfigurationTransfer.Verify(_root, activate);
            using var config = new ApplicationConfigurationSource(_root).LoadValidated(false);
            var settings = config.Get<AppConfig>()!;
            settings.UserDatabasePath = Path.Combine(_root, "users.db");
            settings.CredentialsDatabasePath = Path.Combine(_root, "credentials.db");
            var services = new ServiceCollection();
            Program.RegisterApplicationServices(services, config, settings, _root);
            // Don't instantiate the unrelated persistent Telegram logging outbox in a pure pricing fixture.
            services.AddLogging(logging => logging.ClearProviders());
            await using var provider = services.BuildServiceProvider();
            await using var scope = provider.CreateAsyncScope();
            var tenant = new BotInstance
            {
                TenantPricingMode = mode, TenantPriceMarkupPercent = 50,
                TenantNormalPricePerGbToman = 6000, TenantNormalPricePerDayToman = 600
            };
            var selected = new XuiV3PurchaseSelection { ServiceKey = "normal", TrafficGb = 10, DurationKey = "m1" };
            var bot = scope.ServiceProvider.GetRequiredService<TenantBotService>();
            var price = typeof(TenantBotService).GetMethod("CalculateTenantPrice",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(bot, [tenant, selected, null])!;
            Assert.Equal(expected, price.GetType().GetProperty("SalePriceToman")!.GetValue(price));
            Assert.Equal(50000L, price.GetType().GetProperty("BaseCostToman")!.GetValue(price));
        }
    }

    /// <summary>Alternating price pairs during concurrent reads must never yield a mixed customer and base cost.</summary>
    /// <returns>Completes after the live reader rejects a missing price, observes a repair and all racing readers finish.</returns>
    /// <remarks>The atomic replacements use distinct timestamps to avoid filesystem precision affecting this regression.</remarks>
    [Fact]
    public async Task Live_quotes_never_mix_two_catalog_generations()
    {
        ConfigurationTransfer.Export(_root);
        ConfigurationTransfer.Verify(_root, true);
        using var config = new ApplicationConfigurationSource(_root).LoadValidated(true);
        var purchase = new XuiV3PurchaseService(config);
        var selected = new XuiV3PurchaseSelection { ServiceKey = "unlimited", UnlimitedPlanKey = "eco-m1" };
        var path = Path.Combine(Split, "service-plans.json");
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        var plans = json["services"]!.AsArray().Single(s => (string?)s!["key"] == "unlimited")!["unlimitedPlans"]!;
        var plan = plans.AsArray().Single(p => (string?)p!["key"] == selected.UnlimitedPlanKey)!;
        var original = plan["price"]!.DeepClone();
        plan["price"] = null;
        File.WriteAllText(path, json.ToJsonString());
        Assert.Equal(127600, purchase.ResolveTenantQuote(selected).Cost.PriceToman);

        using var start = new ManualResetEventSlim();
        var readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            start.Wait();
            for (var attempt = 0; attempt < 100; attempt++)
            {
                var (sale, cost) = purchase.ResolveTenantQuote(selected);
                Assert.True((sale.PriceToman, cost.PriceToman) is (159500, 127600) or (210000, 170000));
            }
        })).ToArray();
        start.Set();
        for (var i = 0; i < 12; i++)
        {
            plan["price"] = i % 2 == 0 ? original.DeepClone() : new JsonObject { ["user"] = 210000, ["colleague"] = 170000 };
            File.WriteAllText(path + ".tmp", json.ToJsonString());
            File.SetLastWriteTimeUtc(path + ".tmp", DateTime.UnixEpoch.AddDays(20000 + i));
            File.Replace(path + ".tmp", path, null, ignoreMetadataErrors: true);
        }
        await Task.WhenAll(readers);
        Assert.Equal(170000, purchase.ResolveTenantQuote(selected).Cost.PriceToman);
    }
}
