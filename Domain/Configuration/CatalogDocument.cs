using System.Text.Json.Nodes;

namespace Adminbot.Domain;

/// <summary>Compacts and expands shared placement and audience definitions without merging different service identities.</summary>
/// <remarks>Only values in the same catalog participate. Inbound order, price, service key, plan key and all extensions survive a round trip.</remarks>
internal static class CatalogDocument
{
    /// <summary>Optional unlimited plan policy flags. Missing flags retain their original typed defaults.</summary>
    private static readonly string[] Flags = ["ownedColleagueOnly", "tenantVisible", "tenantUsesUserPrice"];

    /// <summary>Resolves the selected representation and validates the shared typed price contract.</summary>
    /// <param name="path">Absolute location resolved by the active host layout.</param>
    /// <param name="split">True only for the compact format, never inferred from a service name.</param>
    /// <returns>A host-owned typed catalog; no payment, quote or order is written.</returns>
    /// <exception cref="InvalidDataException">No enabled services or invalid identifiers.</exception>
    /// <exception cref="InvalidOperationException">Existing pricing validation rejected a commercial setting.</exception>
    internal static XuiV3ServicePlanCatalog Load(string path, bool split)
    {
        var document = ConfigurationJson.Read(path);
        if (split) Expand(document);
        foreach (var service in Entries(document["services"]))
        {
            foreach (var field in new[] { "durationOptions", "unlimitedPlans" })
                if (service.ContainsKey(field)) _ = Entries(service[field]).Count();
            if (split && !service.ContainsKey("inboundIds"))
                throw new InvalidDataException("Missing inbound group.");
        }
        var catalog = Newtonsoft.Json.JsonConvert.DeserializeObject<XuiV3ServicePlanCatalog>(document.ToJsonString());
        if (catalog?.Services?.Any(s => s.IsEnabled) != true)
            throw new InvalidDataException("No active services.");
        // Reject structurally incomplete split edits before missing rates could bind to zero.
        if (split)
            foreach (var service in catalog.Services.Where(s => s.IsEnabled))
            {
                if (service.IsUnlimited)
                {
                    if (service.UnlimitedPlans.Count == 0 || service.UnlimitedPlans.Any(p => p.IsEnabled &&
                        (p.Price is not { User: > 0, Colleague: > 0 } || p.Days <= 0 || p.FairUsageGb <= 0 || p.MaxUsers < 1)))
                        throw new InvalidDataException("Incomplete unlimited offer.");
                }
                else if (!string.Equals(service.Kind, XuiV3ServiceKinds.Metered, StringComparison.OrdinalIgnoreCase) ||
                    service.PricePerGb is not { User: > 0, Colleague: > 0 } || service.DurationOptions.Count == 0)
                    throw new InvalidDataException("Incomplete metered offer.");
            }
        XuiV3PurchaseService.ValidateCatalogPricingConfiguration(catalog);
        return catalog;
    }

    /// <summary>Converts detached legacy JSON into the shared-definition representation used by split mode.</summary>
    /// <param name="catalog">Private working copy of the complete global service catalog, never a customer order.</param>
    /// <remarks>Identical arrays or flag sets share one definition. This never writes the original file or assigns a new plan key.</remarks>
    /// <exception cref="InvalidDataException">The legacy input already uses reserved definition names or invalid shapes.</exception>
    internal static void Compact(JsonObject catalog)
    {
        var groups = new JsonObject();
        var policies = new JsonObject();
        catalog.Add("inboundGroups", groups);
        catalog.Add("planPolicies", policies);
        foreach (var service in Entries(catalog["services"]))
        {
            if (service.Remove("inboundIds", out var ids))
                service.Add("inboundGroup", Reference(groups, ids, "group"));
            if (!service.ContainsKey("unlimitedPlans")) continue;
            foreach (var plan in Entries(service["unlimitedPlans"]))
            {
                var policy = new JsonObject();
                foreach (var flag in Flags)
                    if (plan.Remove(flag, out var value)) policy.Add(flag, value);
                plan.Add("policy", Reference(policies, policy, "policy"));
            }
        }
    }

    /// <summary>Interns one exact JSON value within the current catalog.</summary>
    /// <param name="definitions">In-memory definition table for one category only.</param>
    /// <param name="value">Detached inbound array or explicitly configured policy object.</param>
    /// <param name="prefix">Fixed readable identifier prefix, unrelated to any plan or service identity.</param>
    /// <returns>A deterministic local reference. No price or customer data is encoded.</returns>
    private static string Reference(JsonObject definitions, JsonNode value, string prefix)
    {
        foreach (var pair in definitions)
            if (JsonNode.DeepEquals(pair.Value, value)) return pair.Key;
        var name = prefix + (definitions.Count + 1);
        definitions.Add(name, value);
        return name;
    }

    /// <summary>Resolves split-only references before comparison or binding to the legacy catalog model.</summary>
    /// <param name="catalog">Detached document read from the active or staged service-plans.json.</param>
    /// <remarks>Reject ambiguous inline overrides, including overrides that happen to have the same value today.</remarks>
    /// <exception cref="InvalidDataException">An entry, reference, definition or policy is malformed or missing.</exception>
    internal static void Expand(JsonObject catalog)
    {
        if (!catalog.Remove("inboundGroups", out var ids) || ids is not JsonObject groups ||
            !catalog.Remove("planPolicies", out var flags) || flags is not JsonObject policies)
            throw new InvalidDataException("Missing catalog definitions.");
        foreach (var item in groups)
            if (item.Value is not JsonArray array || array.Any(id => id?.GetValue<int>() is not > 0))
                throw new InvalidDataException("Invalid inbound group.");
        foreach (var item in policies)
            if (item.Value is not JsonObject policy ||
                policy.Any(p => !Flags.Contains(p.Key, StringComparer.OrdinalIgnoreCase) || p.Value?.GetValue<bool>() == null))
                throw new InvalidDataException("Invalid plan policy.");
        foreach (var service in Entries(catalog["services"]))
        {
            if (service.ContainsKey("inboundIds")) throw new InvalidDataException("Expected an inbound group reference.");
            if (service.Remove("inboundGroup", out var group))
                service.Add("inboundIds", Lookup(groups, group).DeepClone());
            if (!service.ContainsKey("unlimitedPlans")) continue;
            foreach (var plan in Entries(service["unlimitedPlans"]))
            {
                if (Flags.Any(plan.ContainsKey)) throw new InvalidDataException("Expected a plan policy reference.");
                if (!plan.Remove("policy", out var name)) throw new InvalidDataException("Missing plan policy.");
                foreach (var pair in Lookup(policies, name).AsObject())
                    plan.Add(pair.Key, pair.Value.DeepClone());
            }
        }
    }

    /// <summary>Looks up a mandatory reference by local definition name, never by filesystem path.</summary>
    /// <param name="definitions">One catalog's validated groups or policies.</param>
    /// <param name="reference">Required nonblank JSON string supplied by the service or plan.</param>
    /// <returns>The borrowed value; clone before attaching to another object.</returns>
    /// <exception cref="InvalidDataException">The reference has no non-null definition.</exception>
    private static JsonNode Lookup(JsonObject definitions, JsonNode reference) =>
        reference?.GetValue<string>() is { Length: > 0 } name && definitions[name] is { } value
            ? value : throw new InvalidDataException("Unknown catalog reference.");

    /// <summary>Rejects duplicate business keys before any first-match lookup can mask them.</summary>
    /// <param name="entries">Required array of services or plans from the same catalog scope.</param>
    /// <returns>Original mutable entries in display order, possibly empty.</returns>
    /// <exception cref="InvalidDataException">The array or a required unique key is invalid.</exception>
    private static IEnumerable<JsonObject> Entries(JsonNode entries)
    {
        if (entries is not JsonArray array) throw new InvalidDataException("Expected a catalog array.");
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in array)
        {
            if (entry is not JsonObject item || item["key"]?.GetValue<string>() is not { } key ||
                string.IsNullOrWhiteSpace(key) || !keys.Add(key))
                throw new InvalidDataException("Invalid or duplicate catalog key.");
            yield return item;
        }
    }
}
