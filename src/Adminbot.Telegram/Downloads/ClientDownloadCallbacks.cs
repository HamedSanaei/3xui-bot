using Adminbot.Application.ClientDownloads;
using Adminbot.Domain;

namespace Adminbot.Telegram.Downloads;

/// <summary>
/// Shared Telegram wire contract for the latest-client-software download menu in owned and tenant bots.
/// </summary>
/// <remarks>
/// Both bot families use these exact constants and closed platform/navigation parsers so customer callbacks and labels
/// stay identical across owned bots and tenant storefronts without drifting apart.
/// </remarks>
public static class ClientDownloadCallbacks
{
    /// <summary>Callback namespace shared by owned and tenant bots.</summary>
    public const string Prefix = "APPDL:";

    /// <summary>Reply-keyboard label that opens the platform selector.</summary>
    public const string OpenCommand = "📥 دریافت آخرین نسخه نرم‌افزار";

    /// <summary>Opens the fixed Happ submenu without selecting a release-resolver platform.</summary>
    public const string HappMenuCallback = Prefix + "happ";

    /// <summary>Returns from Happ to the existing software/platform selector.</summary>
    public const string PlatformMenuCallback = Prefix + "menu";

    /// <summary>Message shown when a customer asks for the menu while the feature is globally disabled.</summary>
    /// <remarks>
    /// A stale Telegram reply keyboard survives an administrator disabling the feature, so the text handler itself has to
    /// answer with this instead of silently doing nothing.
    /// </remarks>
    public const string DisabledMessage = "دریافت آخرین نسخه نرم‌افزار در حال حاضر غیرفعال است.";

    /// <summary>Parses only the two fixed submenu-navigation callbacks, independently of release platforms.</summary>
    /// <param name="data">Untrusted Telegram callback data; null, URLs, suffixes, and unknown actions are rejected.</param>
    /// <param name="menu">Closed navigation destination when true; default when false and must not be used.</param>
    /// <returns><c>true</c> only for <c>APPDL:happ</c> or <c>APPDL:menu</c>; no provider or tenant state is accessed.</returns>
    /// <remarks>Callers retain live feature and access checks. Navigation never widens the release-platform enum.</remarks>
    /// <example><code>if (ClientDownloadCallbacks.TryParseNavigation(query.Data, out var menu)) { /* Gate and render. */ }</code></example>
    public static bool TryParseNavigation(string? data, out ClientDownloadMenu menu)
    {
        menu = default;
        if (data == HappMenuCallback)
        {
            menu = ClientDownloadMenu.Happ;
            return true;
        }

        return data == PlatformMenuCallback;
    }

    /// <summary>Builds the callback payload for one platform.</summary>
    /// <param name="platform">Compile-time known platform selected by the inline button.</param>
    /// <returns>A payload in <c>APPDL:&lt;platform&gt;</c> form using a lowercase invariant name.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="platform"/> is not a supported download platform.</exception>
    public static string Build(ClientDownloadPlatform platform) =>
        Prefix + platform switch
        {
            ClientDownloadPlatform.Android => "android",
            ClientDownloadPlatform.Ios => "ios",
            ClientDownloadPlatform.Windows => "windows",
            _ => throw new ArgumentOutOfRangeException(nameof(platform), platform, "Unknown download platform.")
        };

    /// <summary>Parses a callback payload into one of the three known release platforms.</summary>
    /// <param name="data">Raw Telegram callback payload; null, empty, or any unknown value is rejected.</param>
    /// <param name="platform">Parsed platform when the payload is valid.</param>
    /// <returns><c>true</c> only for the three recognized platform payloads.</returns>
    /// <remarks>Closed switch so crafted payloads cannot smuggle paths, URLs, or repository names.</remarks>
    public static bool TryParse(string? data, out ClientDownloadPlatform platform)
    {
        platform = default;
        if (string.IsNullOrWhiteSpace(data) || !data.StartsWith(Prefix, StringComparison.Ordinal))
            return false;

        var value = data[Prefix.Length..].Trim();
        if (value.Equals("android", StringComparison.OrdinalIgnoreCase))
        {
            platform = ClientDownloadPlatform.Android;
            return true;
        }

        if (value.Equals("ios", StringComparison.OrdinalIgnoreCase))
        {
            platform = ClientDownloadPlatform.Ios;
            return true;
        }

        if (value.Equals("windows", StringComparison.OrdinalIgnoreCase))
        {
            platform = ClientDownloadPlatform.Windows;
            return true;
        }

        return false;
    }

    /// <summary>Gets the customer-facing inline button label for one platform.</summary>
    /// <param name="platform">Platform whose label is rendered.</param>
    /// <returns>The exact Persian/English label shown on the platform selector and connection guide.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="platform"/> is not a supported download platform.</exception>
    public static string GetButtonLabel(ClientDownloadPlatform platform) => platform switch
    {
        ClientDownloadPlatform.Android => "🤖 Android - v2rayNG",
        ClientDownloadPlatform.Ios => "🍎 iOS - V2Box",
        ClientDownloadPlatform.Windows => "🪟 Windows - v2rayN",
        _ => throw new ArgumentOutOfRangeException(nameof(platform), platform, "Unknown download platform.")
    };
}
