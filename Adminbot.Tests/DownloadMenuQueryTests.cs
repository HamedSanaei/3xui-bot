using Adminbot.Application.ClientDownloads;
using Adminbot.Domain;
using Xunit;

/// <summary>Exercises the global software query without bot services, configuration files or network access.</summary>
public sealed class DownloadMenuQueryTests
{
    /// <summary>Both entry points must honor the current switch rather than any earlier successful request.</summary>
    /// <remarks>A disabled result must not retain either set of choices or suppress subsequent enabled requests.</remarks>
    [Fact]
    public void Only_the_current_switch_and_requested_page_select_download_options()
    {
        var platforms = Assert.IsType<DownloadMenuContent.Platforms>(
            GetClientDownloadMenu.Execute(ClientDownloadMenu.Platforms, enabled: true));
        Assert.Equal([ClientDownloadPlatform.Android, ClientDownloadPlatform.Ios, ClientDownloadPlatform.Windows],
            platforms.Options);
        Assert.Null(GetClientDownloadMenu.Execute(ClientDownloadMenu.Platforms, enabled: false));
        Assert.Null(GetClientDownloadMenu.Execute(ClientDownloadMenu.Happ, enabled: false));

        var happ = Assert.IsType<DownloadMenuContent.Happ>(
            GetClientDownloadMenu.Execute(ClientDownloadMenu.Happ, enabled: true));
        Assert.Equal([HappDevice.Android, HappDevice.Windows, HappDevice.MacOs, HappDevice.Linux,
            HappDevice.AppleTv, HappDevice.AndroidTv], happ.Options);
    }

    /// <summary>Prevents an unknown destination from silently falling through to an approved menu.</summary>
    /// <remarks>The disabled path never exposes any content. Enabled invalid input is a programming error.</remarks>
    [Fact]
    public void Unknown_page_never_returns_a_download_target()
    {
        const ClientDownloadMenu invalid = (ClientDownloadMenu)999;
        Assert.Null(GetClientDownloadMenu.Execute(invalid, enabled: false));
        Assert.Throws<ArgumentOutOfRangeException>(() => GetClientDownloadMenu.Execute(invalid, enabled: true));
    }
}
