using System.Text.Json;
using System.Text.Json.Nodes;

namespace Adminbot.Domain;

/// <summary>Owns the module, protection and editor contracts for the legacy AppConfig surface.</summary>
/// <remarks>Root keys stay flat so the existing typed binders, bot arrays and byte-preserving panel editors remain authoritative.</remarks>
internal static class ConfigurationSections
{
    /// <summary>Required settings documents; service-plans.json is independently typed, not another settings overlay.</summary>
    internal static readonly string[] Modules = ["application", "telegram", "payments", "xui", "notifications", "integrations"];

    /// <summary>Known root properties, used only for metadata and protection, never to project or prune input.</summary>
    private static readonly HashSet<string> Known = typeof(AppConfig).GetProperties().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Locates a host key for both export and atomic super-admin edits.</summary>
    /// <param name="key">Required original root property name, compared without regard to casing.</param>
    /// <returns>One fixed module stem, never a path taken from the document.</returns>
    /// <remarks>Unrecognized extensions travel with application settings and are private by default.</remarks>
    /// <example><code>var module = ConfigurationSections.Owner(nameof(AppConfig.HooshPayEnabled));</code></example>
    internal static string Owner(string key)
    {
        if (!Known.Contains(key)) return "application";
        if (Starts(key, "WeeklyUsage", "AccountExpiry", "VolumeExpiration", "XuiV3VolumeReminder", "TenantOrderNotification",
            "TenantStorefrontFunding", "TenantUnderfunded", "TrialAccountLogging")) return "notifications";
        if (Starts(key, "Gozargah", "Iransocks", "AbanTether")) return "integrations";
        if (Starts(key, "HooshPay", "AtlasPay", "UniquePay", "Tetraminator", "Zibal", "NowPayment", "Ipn", "TenantCard")) return "payments";
        if (Starts(key, "Xui", "Normal", "National", "Unlimited", "Price", "ColleagueDaily")) return "xui";
        if (Starts(key, "Telegram", "Admins", "Bot", "Owned", "LatestClient", "Broadcast", "SalesAssistant",
            "SupportAccount", "ChannelIds", "MainChannel", "LoggerChannel", "BackupChannel", "IosTutorial",
            "AndroidTutorial", "WindowsTutorial")) return "telegram";
        return "application";
    }

    /// <summary>Tests whether a root key belongs to any of a set of binder-compatible name families.</summary>
    /// <param name="key">Required CLR or JSON key, not its value.</param>
    /// <param name="prefixes">Fixed, nonempty family names in the typed host configuration.</param>
    /// <returns>True only for a matching family, irrespective of JSON casing.</returns>
    private static bool Starts(string key, params string[] prefixes) =>
        prefixes.Any(prefix => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>Identifies private subtrees, including URLs that may carry embedded credentials.</summary>
    /// <param name="key">Current setting or bot property name, never its value.</param>
    /// <param name="root">True for a global root; unknown root extensions are opaque private data.</param>
    /// <returns>True when a module must contain a reference rather than the original value.</returns>
    /// <remarks>Bot references move with the bot object, not an array position shared between tenants.</remarks>
    internal static bool Protected(string key, bool root) =>
        (root && !Known.Contains(key)) || Starts(key, "Iransocks") ||
        new[] { "Token", "Secret", "Password", "ApiKey", "MerchantCode", "CardNumber", "CardHolderName", "CreationKey", "Url", "Email" }
            .Any(part => key.Contains(part, StringComparison.OrdinalIgnoreCase));
}
