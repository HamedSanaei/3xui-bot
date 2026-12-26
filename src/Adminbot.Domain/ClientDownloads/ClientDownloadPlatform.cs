namespace Adminbot.Domain;

/// <summary>
/// Stable identifiers for the client software download targets offered to customers.
/// </summary>
/// <remarks>
/// The set is compile-time closed. A release-platform callback can only select one of these three values, so no Telegram user
/// input can choose a GitHub owner, repository, tag, asset, or arbitrary external URL.
/// Happ menu navigation is a separate contract and never reaches this resolver enum.
/// </remarks>
public enum ClientDownloadPlatform
{
    /// <summary>Android client, served from the official v2rayNG repository.</summary>
    Android,

    /// <summary>iOS client, served from the fixed V2Box App Store listing.</summary>
    Ios,

    /// <summary>Windows client, served from the official v2rayN repository.</summary>
    Windows
}

/// <summary>Supported devices for the fixed Happ catalog, independent of dynamic release lookups.</summary>
/// <remarks>These are device choices, not URLs or user-provided repository names.</remarks>
public enum HappDevice
{
    /// <summary>Android mobile application.</summary>
    Android,
    /// <summary>Windows x64 installer.</summary>
    Windows,
    /// <summary>Desktop macOS application.</summary>
    MacOs,
    /// <summary>Linux x64 Debian package.</summary>
    Linux,
    /// <summary>Apple TV application.</summary>
    AppleTv,
    /// <summary>Android TV application.</summary>
    AndroidTv
}
