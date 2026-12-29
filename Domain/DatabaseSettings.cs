using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Adminbot.Domain;

/// <summary>Startup-only engine selection from the validated JSON snapshot. No secrets or connection strings.</summary>
/// <remarks>Only omission of the entire section selects legacy defaults. A malformed selection cannot create empty file stores.</remarks>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class DatabaseSettings
{
    /// <summary>Explicit SQLite or PostgreSQL; changing this requires a fenced host restart.</summary>
    public string Provider { get; set; }
    /// <summary>Maximum pooled application sessions including the host lease, between 4 and 64.</summary>
    public int MaximumPoolSize { get; set; } = 12;
    /// <summary>Connection acquisition timeout in seconds, between 2 and 30.</summary>
    public int TimeoutSeconds { get; set; } = 5;
    /// <summary>Server command timeout in seconds, between 5 and 120. Does not authorize retries.</summary>
    public int CommandTimeoutSeconds { get; set; } = 30;

    /// <summary>Checks JSON types and a closed set of provider names before binding or opening a file.</summary>
    /// <param name="root">Required merged JSON object, with case-insensitive root property lookup.</param>
    /// <remarks>Reject misspelled fields inside the section and explicit null. No environment or callback overlay.</remarks>
    /// <exception cref="InvalidDataException">The engine or a resource budget is invalid.</exception>
    /// <example><code>DatabaseSettings.Validate(settings);</code></example>
    internal static void Validate(JsonObject root)
    {
        if (!root.TryGetPropertyValue(nameof(AppConfig.Database), out var node)) return;
        var value = node?.Deserialize<DatabaseSettings>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (value == null || value.Provider is not ("SQLite" or "PostgreSQL") ||
            value.MaximumPoolSize is < 4 or > 64 || value.TimeoutSeconds is < 2 or > 30 ||
            value.CommandTimeoutSeconds is < 5 or > 120)
            throw new InvalidDataException("Invalid database provider or pool limits.");
    }
}
