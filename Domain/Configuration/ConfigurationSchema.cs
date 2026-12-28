using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;

namespace Adminbot.Domain;

/// <summary>Builds editor schemas and an inventory of actual host defaults without reading a deployment.</summary>
/// <remarks>Schema generation uses the same owner and secret policies as runtime. Existing case variants remain binder-compatible.</remarks>
internal static class ConfigurationSchema
{
    /// <summary>Returns the JSON Schema for one operator-selected module, never a projection of live values.</summary>
    /// <param name="module">One of the six fixed settings stems. The catalog has its own reference-aware schema.</param>
    /// <returns>An independent draft 2020-12 document with defaults and update semantics for each known root key.</returns>
    /// <remarks>Only conventional camel-case names appear as editor suggestions. Private fields use references instead of values.</remarks>
    /// <exception cref="ArgumentException">The requested module is unknown.</exception>
    /// <example><code>var schema = ConfigurationSchema.Create("telegram");</code></example>
    internal static JsonObject Create(string module)
    {
        if (!ConfigurationSections.Modules.Contains(module)) throw new ArgumentException("Unknown module.");
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type != typeof(AppConfig)) return;
            foreach (var property in info.Properties.ToArray())
                if (ConfigurationSections.Owner(property.Name) != module ||
                    property.Name.Equals(nameof(AppConfig.XuiV3ServicePlansPath), StringComparison.OrdinalIgnoreCase))
                    info.Properties.Remove(property);
        });
        var options = new JsonSerializerOptions { TypeInfoResolver = resolver, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var schema = options.GetJsonSchemaAsNode(typeof(AppConfig), new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = (context, node) =>
                context.PropertyInfo is { } field && ConfigurationSections.Protected(field.Name, false)
                    ? new JsonObject { ["$ref"] = "#/$defs/private" } : node
        }).AsObject();
        schema["$schema"] = "https://json-schema.org/draft/2020-12/schema";
        schema["$defs"] = JsonNode.Parse("""
            {"private":{"type":"object","properties":{"$private":{"type":"string","minLength":1}},
                        "required":["$private"],"additionalProperties":false}}
            """);
        var properties = schema["properties"].AsObject();
        var defaults = JsonSerializer.SerializeToNode(new AppConfig(), options).AsObject();
        foreach (var (key, definition) in properties)
        {
            if (definition is not JsonObject field) continue;
            field["x-apply"] = ApplicationMode(key);
            // Do not publish secrets or imply that an object default should replace an operator's subtree.
            if (!ConfigurationSections.Protected(key, true) && defaults[key] is not JsonObject)
                field["default"] = defaults[key]?.DeepClone();
        }
        properties["$module"] = new JsonObject { ["const"] = module };
        schema["required"] = new JsonArray("$module");
        return schema;
    }

    /// <summary>Describes the authoritative path for applying one host option.</summary>
    /// <param name="key">Canonical root JSON name from the typed contract, never an operator value.</param>
    /// <returns>Panel-save, live reader or restart guidance for operators.</returns>
    /// <remarks>Startup snapshots still require a restart even where a live administrator check can revoke access sooner.</remarks>
    private static string ApplicationMode(string key) => key switch
    {
        "latestClientDownloadEnabled" or "trialAccountLoggingEnabled" or "ownedPhoneVerificationRequired" or
        "normalSaleEnabled" or "normalRenewalEnabled" or "nationalSaleEnabled" or "nationalRenewalEnabled" or
        "unlimitedSaleEnabled" or "unlimitedRenewalEnabled" or "hooshPayEnabled" or "atlasPayEnabled" or
        "nowPaymentsEnabled" or "uniquePayEnabled" or "tetraminatorEnabled" => "panel-save; restart after manual edit",
        "adminsUserIds" or "tenantCardProvisionalDeliveryEnabled" => "live guards; restart for bound consumers",
        _ => "restart"
    };
}
