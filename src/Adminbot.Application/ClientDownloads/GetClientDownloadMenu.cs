using Adminbot.Domain;

namespace Adminbot.Application.ClientDownloads;

/// <summary>Closed navigation destinations that do not resolve or download release assets.</summary>
public enum ClientDownloadMenu
{
    /// <summary>The existing Android, iOS and Windows selector plus the Happ entry.</summary>
    Platforms,
    /// <summary>The six fixed vendor links for Happ, shared by owned and tenant bots.</summary>
    Happ
}

/// <summary>Read-only menu result for an authorized storefront request; contains no transport objects or URLs.</summary>
/// <remarks>Both storefronts use the same choices. The presenter owns localization, fixed links and navigation buttons.</remarks>
public abstract record DownloadMenuContent
{
    /// <summary>Restricts construction to the two supported page types.</summary>
    private DownloadMenuContent() { }

    /// <summary>Release choices to present before the separate Happ submenu.</summary>
    /// <param name="Options">Nonempty, ordered release platforms; selection alone never performs a lookup.</param>
    public sealed record Platforms(IReadOnlyList<ClientDownloadPlatform> Options) : DownloadMenuContent;

    /// <summary>Happ devices to present before the return action, with no dynamic release lookup.</summary>
    /// <param name="Options">Nonempty, ordered devices mapped to trusted links by the presenter.</param>
    public sealed record Happ(IReadOnlyList<HappDevice> Options) : DownloadMenuContent;
}

/// <summary>Queries the approved software choices for the current live feature decision.</summary>
/// <remarks>The query is pure and global. No actor, bot, tenant, cached switch value or provider data is retained.</remarks>
public static class GetClientDownloadMenu
{
    /// <summary>Fixed release choices in the existing customer-visible order.</summary>
    private static readonly DownloadMenuContent.Platforms Platforms = new(
        [ClientDownloadPlatform.Android, ClientDownloadPlatform.Ios, ClientDownloadPlatform.Windows]);

    /// <summary>Approved direct-link devices in the existing Happ order, separate from release platforms.</summary>
    private static readonly DownloadMenuContent.Happ Happ = new(
        [HappDevice.Android, HappDevice.Windows, HappDevice.MacOs, HappDevice.Linux, HappDevice.AppleTv, HappDevice.AndroidTv]);

    /// <summary>Returns only the choices that may be rendered for this request.</summary>
    /// <param name="menu">Closed destination selected by the caller after validating the incoming action.</param>
    /// <param name="enabled">Current global availability, read after acknowledgement for an inline action.</param>
    /// <returns>Immutable menu content, or null when disabled; never send a menu for a null result.</returns>
    /// <remarks>Caller retains bot-specific access checks and message delivery. No release, DB or HTTP call occurs.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">An enabled request supplied an undefined destination.</exception>
    /// <example><code>var page = GetClientDownloadMenu.Execute(ClientDownloadMenu.Platforms, enabled);</code></example>
    public static DownloadMenuContent? Execute(ClientDownloadMenu menu, bool enabled) =>
        !enabled ? null : menu switch
        {
            ClientDownloadMenu.Platforms => Platforms,
            ClientDownloadMenu.Happ => Happ,
            _ => throw new ArgumentOutOfRangeException(nameof(menu))
        };
}
