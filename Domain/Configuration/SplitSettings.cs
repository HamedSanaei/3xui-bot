using System.Text.Json.Nodes;

namespace Adminbot.Domain;

/// <summary>Lossless adapter between six flat host modules, a protected value store and the existing options binder.</summary>
/// <remarks>Private values are not encrypted. Both directories belong to the service account and must stay outside source control.</remarks>
internal static class SplitSettings
{
    /// <summary>Path to the restricted reference payload relative to the split root, not an eighth options source.</summary>
    internal const string PrivateFile = "private/values.json";

    /// <summary>Partitions every root property, including unknown extensions, into a fresh staging directory.</summary>
    /// <param name="directory">New private directory created by the converter, never an active source.</param>
    /// <param name="settings">Detached legacy JSON; catalog location is supplied separately by the host.</param>
    /// <remarks>The required-key inventory detects truncated modules without backfilling omitted model defaults.</remarks>
    /// <exception cref="IOException">A staging file could not be created.</exception>
    internal static void Write(string directory, JsonObject settings)
    {
        var values = new JsonObject();
        var modules = ConfigurationSections.Modules.ToDictionary(name => name, name => new JsonObject { ["$module"] = name });
        foreach (var (key, value) in settings)
        {
            if (key.Equals("$module", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Reserved module marker.");
            modules[ConfigurationSections.Owner(key)].Add(key, Transform(key, value, values, exporting: true, root: true));
        }
        foreach (var (module, document) in modules)
            ConfigurationJson.Create(Path.Combine(directory, module + ".json"), document);

        var required = new JsonArray();
        foreach (var field in settings) required.Add(field.Key);
        Directory.CreateDirectory(Path.Combine(directory, "private"));
        ConfigurationJson.Create(Path.Combine(directory, PrivateFile), new JsonObject { ["required"] = required, ["values"] = values });
    }

    /// <summary>Resolves only the split files as a single configuration, with no legacy overlay.</summary>
    /// <param name="directory">Absolute selected module directory under the host's Data root.</param>
    /// <returns>Complete unredacted, detached binder input; never log or send to Telegram.</returns>
    /// <remarks>Consumption removes each private entry so stale, duplicated or dangling references cannot silently pass.</remarks>
    /// <exception cref="InvalidDataException">A section, key, private reference or owner is invalid.</exception>
    internal static JsonObject Read(string directory)
    {
        var store = ConfigurationJson.Read(Path.Combine(directory, PrivateFile));
        if (store["values"] is not JsonObject values || store["required"] is not JsonArray required)
            throw new InvalidDataException("Invalid private value store.");
        var settings = new JsonObject(ConfigurationJson.Names);
        foreach (var name in ConfigurationSections.Modules)
        {
            var module = ConfigurationJson.Read(Path.Combine(directory, name + ".json"));
            if (!module.Remove("$module", out var marker) || marker?.GetValue<string>() != name)
                throw new InvalidDataException("Incorrect configuration module.");
            foreach (var (key, value) in module)
            {
                if (ConfigurationSections.Owner(key) != name || settings.ContainsKey(key))
                    throw new InvalidDataException("Misplaced or repeated setting.");
                settings.Add(key, Transform(key, value, values, exporting: false, root: true));
            }
        }
        if (values.Count != 0 || required.Any(k => k == null || !settings.ContainsKey(k.GetValue<string>())))
            throw new InvalidDataException("Incomplete split configuration.");
        return settings;
    }

    /// <summary>Replaces sensitive values with opaque local references on export and reverses that mapping on read.</summary>
    /// <param name="key">Field name within its enclosing object; array positions have no field name.</param>
    /// <param name="value">Optional original JSON value, possibly an entire unknown subtree.</param>
    /// <param name="values">Per-conversion private dictionary, never shared across hosts or requests.</param>
    /// <param name="exporting">True to allocate new references; false to consume existing ones.</param>
    /// <param name="root">True only for a host-level setting, not a nested bot field.</param>
    /// <returns>A detached JSON value with array order and nulls intact.</returns>
    /// <remarks>References are single-use and cannot interpolate environment variables or address arbitrary files.</remarks>
    /// <exception cref="InvalidDataException">An inline secret, missing reference or reused reference was found.</exception>
    private static JsonNode Transform(string key, JsonNode value, JsonObject values, bool exporting, bool root)
    {
        if (ConfigurationSections.Protected(key, root))
        {
            if (exporting)
            {
                var id = "v" + (values.Count + 1);
                values.Add(id, value?.DeepClone());
                return new JsonObject { ["$private"] = id };
            }
            if (value is not JsonObject { Count: 1 } reference || reference["$private"]?.GetValue<string>() is not { } name ||
                !values.Remove(name, out var secret))
                throw new InvalidDataException("Invalid private reference.");
            return secret;
        }
        if (value is JsonObject obj)
        {
            var result = new JsonObject(ConfigurationJson.Names);
            foreach (var field in obj)
                result.Add(field.Key, Transform(field.Key, field.Value, values, exporting, false));
            return result;
        }
        if (value is JsonArray array)
        {
            var result = new JsonArray();
            foreach (var element in array) result.Add(Transform("", element, values, exporting, false));
            return result;
        }
        return value?.DeepClone();
    }
}
