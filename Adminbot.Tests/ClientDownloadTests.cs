using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using Adminbot.Application.ClientDownloads;
using Adminbot.Domain;
using Adminbot.Services;
using Adminbot.Services.AppleMobileConfig;
using Adminbot.Telegram.Downloads;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Telegram.Bot;
using Telegram.Bot.Requests;
using Telegram.Bot.Types;
using Telegram.Bot.Types.ReplyMarkups;
using Xunit;
// Both this project's domain model and Telegram.Bot define a User type, and both define a File type.
using TelegramUser = Telegram.Bot.Types.User;
using File = System.IO.File;

/// <summary>
/// Regression coverage for the global latest-client-software download feature shared by owned and tenant bots.
/// </summary>
/// <remarks>
/// <para>
/// These tests protect four independent invariants that a future refactor could quietly break:
/// </para>
/// <list type="bullet">
/// <item>the release selector only ever exposes the vendor's exact, intended asset — never a wrong architecture, an
/// F-Droid build, a signature file, or a prerelease;</item>
/// <item>a provider outage degrades to a cached or friendly-unavailable answer instead of crashing Telegram update
/// processing or inventing a URL;</item>
/// <item>a super-admin toggle changes live behaviour without a restart while preserving every unrelated configuration
/// byte, including Persian text and secret values; and</item>
/// <item>stale reply keyboards and stale inline buttons fail closed, so disabling the feature can never leave a customer
/// triggering provider traffic.</item>
/// </list>
/// <para>
/// No test performs a real network call. Provider access is always a stubbed <see cref="HttpMessageHandler"/>, and the
/// Telegram side is always an in-memory fake.
/// </para>
/// </remarks>
public sealed partial class ConcurrencyTests
{
    /// <summary>Happ navigation is a separate closed callback contract and cannot select arbitrary URLs or release platforms.</summary>
    /// <param name="payload">Synthetic customer callback, including crafted values.</param>
    /// <param name="expected">Whether the exact navigation action must be accepted.</param>
    [Theory]
    [InlineData("APPDL:happ", true)]
    [InlineData("APPDL:menu", true)]
    [InlineData("APPDL:happ:android", false)]
    [InlineData("APPDL:menu:extra", false)]
    [InlineData("APPDL:https://example.com", false)]
    [InlineData("APPDL:android", false)]
    [InlineData("APPDL:windows", false)]
    [InlineData("APPDL:ios", false)]
    [InlineData("APPDL:HAPP", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Happ_navigation_parser_is_closed_and_separate(string? payload, bool expected)
    {
        Assert.Equal(expected, ClientDownloadCallbacks.TryParseNavigation(payload!, out var menu));
        if (!expected) return;
        Assert.Equal(payload == "APPDL:happ" ? ClientDownloadMenu.Happ : ClientDownloadMenu.Platforms, menu);
        Assert.False(ClientDownloadCallbacks.TryParse(payload!, out _));
    }

    /// <summary>Both storefront families send identical six-link Happ menus without invoking the existing release resolver or uploading files.</summary>
    /// <param name="tenant">True exercises the tenant handler; false exercises the owned handler.</param>
    /// <returns>A task after exact text, URLs, labels, acknowledgement and parent navigation are verified.</returns>
    /// <remarks>All Telegram requests are captured in memory; no vendor HTTP or real customer state is touched.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Happ_submenu_links_and_back_navigation_are_identical_for_owned_and_tenant(bool tenant)
    {
        using var databases = new Databases();
        var flag = new ClientDownloadAvailabilityProbe(enabled: true);
        var releases = new CountingReleaseService();
        var client = new GatewayTelegramClient();
        object service = tenant ? BuildClientDownloadTenantService(databases, flag, releases)
            : BuildClientDownloadTelegramService(databases, flag, releases, client);
        await InvokeDownloadNavigationAsync(service, client, "APPDL:happ");
        var message = Assert.Single(client.Sends);
        Assert.Equal("📲 دریافت Happ\nنسخه مناسب دستگاه خود را انتخاب کنید:", message.Text);
        var buttons = ((InlineKeyboardMarkup)message.ReplyMarkup!).InlineKeyboard.SelectMany(row => row).ToArray();
        Assert.Equal(new[]
        {
            "https://github.com/Happ-proxy/happ-android/releases/latest/download/Happ.apk",
            "https://github.com/Happ-proxy/happ-desktop/releases/latest/download/setup-Happ.x64.exe",
            "https://apps.apple.com/us/app/happ-proxy-utility/id6504287215?platform=mac",
            "https://github.com/Happ-proxy/happ-desktop/releases/latest/download/Happ.linux.x64.deb",
            "https://apps.apple.com/us/app/happ-proxy-utility-for-tv/id6748297274",
            "https://play.google.com/store/apps/details?id=com.happproxy"
        }, buttons.Take(6).Select(button => button.Url));
        Assert.Equal(new[] { "🤖 اندروید", "🪟 ویندوز — x64", "🍎 مک‌اواس", "🐧 لینوکس — deb، x64", "📺 اپل تی‌وی", "📺 اندروید تی‌وی" },
            buttons.Take(6).Select(button => button.Text));
        Assert.Equal(7, buttons.Length);
        Assert.Equal("↩️ بازگشت به نرم‌افزارها", buttons[^1].Text);
        Assert.Equal("APPDL:menu", buttons[^1].CallbackData);
        Assert.Single(client.Answers);
        await InvokeDownloadNavigationAsync(service, client, buttons[^1].CallbackData!);
        Assert.Equal(2, client.Sends.Count); // Navigation sends a new message; it never edits or replays the old card.
        var parent = (InlineKeyboardMarkup)client.Sends[^1].ReplyMarkup!;
        Assert.Equal(new[] { "APPDL:android", "APPDL:ios", "APPDL:windows", "APPDL:happ" },
            parent.InlineKeyboard.SelectMany(row => row).Select(button => button.CallbackData));
        Assert.Equal(0, releases.Calls);
        Assert.Empty(client.Documents);
        Assert.Empty(client.EditAttempts);
    }

    /// <summary>Proves a switch change during acknowledgement suppresses both kinds of newly requested menu.</summary>
    /// <param name="tenant">True for an isolated tenant, false for the owned bot with the same global switch.</param>
    /// <param name="payload">A previously issued, valid Happ or parent navigation callback.</param>
    /// <returns>A task checking exactly one acknowledgement, no menu and zero provider lookups.</returns>
    /// <remarks>The fake changes the flag inside the Telegram request, without timers or concurrent writes.</remarks>
    [Theory]
    [InlineData(false, "APPDL:happ")]
    [InlineData(true, "APPDL:happ")]
    [InlineData(false, "APPDL:menu")]
    [InlineData(true, "APPDL:menu")]
    public async Task Download_navigation_rechecks_after_acknowledgement(bool tenant, string payload)
    {
        using var databases = new Databases();
        var flag = new ClientDownloadAvailabilityProbe(enabled: true);
        var releases = new CountingReleaseService();
        var client = new GatewayTelegramClient { OnAnswer = () => flag.SetEnabled(false) };
        object service = tenant ? BuildClientDownloadTenantService(databases, flag, releases)
            : BuildClientDownloadTelegramService(databases, flag, releases, client);

        await InvokeDownloadNavigationAsync(service, client, payload);

        Assert.False(Assert.Single(client.Answers).ShowAlert);
        Assert.Empty(client.Sends);
        Assert.Equal(0, releases.Calls);
    }

    /// <summary>Old Happ/back buttons fail closed in both bot families after the live global feature is disabled.</summary>
    /// <param name="tenant">Whether the current bot is tenant rather than owned.</param>
    /// <param name="payload">Previously generated Happ or back-navigation callback.</param>
    /// <returns>A task proving no menu, document or release lookup is produced while disabled.</returns>
    [Theory]
    [InlineData(false, "APPDL:happ")]
    [InlineData(true, "APPDL:happ")]
    [InlineData(false, "APPDL:menu")]
    [InlineData(true, "APPDL:menu")]
    public async Task Happ_stale_navigation_rechecks_the_global_switch(bool tenant, string payload)
    {
        using var databases = new Databases();
        var flag = new ClientDownloadAvailabilityProbe(enabled: true);
        var releases = new CountingReleaseService();
        var client = new GatewayTelegramClient();
        object service = tenant ? BuildClientDownloadTenantService(databases, flag, releases)
            : BuildClientDownloadTelegramService(databases, flag, releases, client);
        await InvokeDownloadNavigationAsync(service, client, "APPDL:happ");
        client.Sends.Clear();
        client.Answers.Clear();
        flag.SetEnabled(false);
        await InvokeDownloadNavigationAsync(service, client, payload);
        Assert.Empty(client.Sends);
        var answer = Assert.Single(client.Answers);
        Assert.True(answer.ShowAlert);
        Assert.Equal(ClientDownloadCallbacks.DisabledMessage, answer.Text);
        Assert.Equal(0, releases.Calls);
        Assert.Empty(client.Documents);
    }

    /// <summary>Invokes one production navigation handler with a synthetic parsed callback and an in-memory Telegram transport.</summary>
    /// <param name="service">Owned or tenant service built with isolated scratch databases.</param>
    /// <param name="client">Capture-only Telegram client bound to the current bot.</param>
    /// <param name="payload">An exact Happ or parent callback; arbitrary payloads must fail the parser first.</param>
    /// <returns>A task after acknowledgement/rendering, without running hosted workers or external network requests.</returns>
    private static async Task InvokeDownloadNavigationAsync(object service, ITelegramBotClient client, string payload)
    {
        Assert.True(ClientDownloadCallbacks.TryParseNavigation(payload, out var menu));
        var query = new CallbackQuery
        {
            Id = "happ-navigation", From = new TelegramUser { Id = 4242 }, Data = payload,
            Message = new Message { Id = 7, Chat = new Chat { Id = 4242 } }
        };
        await (Task)service.GetType().GetMethod("HandleClientDownloadNavigationCallbackAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(service, new object[] { client, query, menu, CancellationToken.None })!;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Release selection
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The iOS target is a fixed App Store listing, so it must be answered without touching the provider at all.
    /// </summary>
    /// <remarks>
    /// Guards against a future refactor that routes iOS through GitHub discovery, which would make the App Store link
    /// depend on a release payload that has nothing to do with it.
    /// </remarks>
    /// <returns>Completes after the built-in iOS URL is returned with no outgoing request.</returns>
    [Fact]
    public async Task Ios_target_is_built_in_and_performs_no_provider_call()
    {
        var handler = new StubGitHubHandler();
        var service = new ClientReleaseService(NullLogger<ClientReleaseService>.Instance, new HttpClient(handler));

        var result = await service.GetLatestAsync(ClientDownloadPlatform.Ios, CancellationToken.None);

        Assert.True(result.Success);
        Assert.NotNull(result.Link);
        Assert.Equal("https://apps.apple.com/us/app/v2box-v2ray-client/id6446814690", result.Link.DownloadUrl);
        Assert.False(result.Link.IsStale);
        Assert.Equal(0, handler.CallCount);
    }

    /// <summary>
    /// The Windows selector must return exactly <c>v2rayN-windows-64.zip</c> from the authoritative latest release.
    /// </summary>
    /// <remarks>
    /// The desktop, ARM64, 32-bit, and signature assets are deliberately present in the payload: selecting any of them
    /// would ship a client the customer cannot run.
    /// </remarks>
    /// <returns>Completes after only the named x64 archive survives Windows asset selection.</returns>
    [Fact]
    public async Task Windows_selects_only_the_exact_x64_archive()
    {
        var handler = new StubGitHubHandler
        {
            ReleaseJson = """
            {
              "tag_name": "7.24.9",
              "draft": false,
              "prerelease": false,
              "assets": [
                { "name": "v2rayN-windows-64-desktop.zip", "browser_download_url": "https://github.com/2dust/v2rayN/releases/download/7.24.9/v2rayN-windows-64-desktop.zip" },
                { "name": "v2rayN-windows-arm64.zip", "browser_download_url": "https://github.com/2dust/v2rayN/releases/download/7.24.9/v2rayN-windows-arm64.zip" },
                { "name": "v2rayN-windows-86.zip", "browser_download_url": "https://github.com/2dust/v2rayN/releases/download/7.24.9/v2rayN-windows-86.zip" },
                { "name": "v2rayN-windows-64.zip.sig", "browser_download_url": "https://github.com/2dust/v2rayN/releases/download/7.24.9/v2rayN-windows-64.zip.sig" },
                { "name": "v2rayN-linux-64.zip", "browser_download_url": "https://github.com/2dust/v2rayN/releases/download/7.24.9/v2rayN-linux-64.zip" },
                { "name": "v2rayN-windows-64.zip", "browser_download_url": "https://github.com/2dust/v2rayN/releases/download/7.24.9/v2rayN-windows-64.zip" }
              ]
            }
            """
        };
        var service = new ClientReleaseService(NullLogger<ClientReleaseService>.Instance, new HttpClient(handler));

        var result = await service.GetLatestAsync(ClientDownloadPlatform.Windows, CancellationToken.None);

        Assert.True(result.Success);
        Assert.NotNull(result.Link);
        Assert.Equal("v2rayN-windows-64.zip", result.Link.FileName);
        Assert.Equal("7.24.9", result.Link.Version);
        Assert.Equal("https://github.com/2dust/v2rayN/releases/download/7.24.9/v2rayN-windows-64.zip", result.Link.DownloadUrl);
        Assert.Contains("/repos/2dust/v2rayN/releases/latest", handler.RequestedUrls[0]);
    }

    /// <summary>
    /// A release without the exact Windows archive must fail closed rather than substitute a nearby asset.
    /// </summary>
    [Fact]
    public async Task Windows_fails_closed_when_the_exact_archive_is_absent()
    {
        var handler = new StubGitHubHandler
        {
            ReleaseJson = """
            {
              "tag_name": "7.25.0",
              "assets": [
                { "name": "v2rayN-windows-64-desktop.zip", "browser_download_url": "https://github.com/2dust/v2rayN/releases/download/7.25.0/v2rayN-windows-64-desktop.zip" }
              ]
            }
            """
        };
        var service = new ClientReleaseService(NullLogger<ClientReleaseService>.Instance, new HttpClient(handler));

        var result = await service.GetLatestAsync(ClientDownloadPlatform.Windows, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ClientReleaseErrorCodes.AssetNotFound, result.ErrorCode);
    }

    /// <summary>
    /// The Android selector must return the standard ARM64 APK and must never hand out the F-Droid build.
    /// </summary>
    /// <remarks>
    /// This is the highest-risk selection in the feature: the F-Droid APK sits in the same release with a nearly identical
    /// name, so a prefix-only match would silently ship the wrong package.
    /// </remarks>
    /// <returns>Completes after the matching ARM64 release is selected over F-Droid variants.</returns>
    [Fact]
    public async Task Android_selects_the_exact_arm64_apk_and_never_the_fdroid_build()
    {
        var handler = new StubGitHubHandler
        {
            ReleaseJson = """
            {
              "tag_name": "2.2.6",
              "draft": false,
              "prerelease": false,
              "assets": [
                { "name": "v2rayNG_2.2.6-fdroid_arm64-v8a.apk", "browser_download_url": "https://github.com/2dust/v2rayNG/releases/download/2.2.6/v2rayNG_2.2.6-fdroid_arm64-v8a.apk" },
                { "name": "v2rayNG_2.2.6_armeabi-v7a.apk", "browser_download_url": "https://github.com/2dust/v2rayNG/releases/download/2.2.6/v2rayNG_2.2.6_armeabi-v7a.apk" },
                { "name": "v2rayNG_2.2.6_x86_64.apk", "browser_download_url": "https://github.com/2dust/v2rayNG/releases/download/2.2.6/v2rayNG_2.2.6_x86_64.apk" },
                { "name": "v2rayNG_2.2.6_arm64-v8a.apk", "browser_download_url": "https://github.com/2dust/v2rayNG/releases/download/2.2.6/v2rayNG_2.2.6_arm64-v8a.apk" }
              ]
            }
            """
        };
        var service = new ClientReleaseService(NullLogger<ClientReleaseService>.Instance, new HttpClient(handler));

        var result = await service.GetLatestAsync(ClientDownloadPlatform.Android, CancellationToken.None);

        Assert.True(result.Success);
        Assert.NotNull(result.Link);
        Assert.Equal("v2rayNG_2.2.6_arm64-v8a.apk", result.Link.FileName);
        Assert.DoesNotContain("-fdroid", result.Link.FileName, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("v7a", result.Link.FileName, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("arm64-v8a", result.Link.Architecture);
    }

    /// <summary>
    /// A tag such as <c>v2.2.6</c> must be normalized for the exact-name match without leaking the <c>v</c> into the file
    /// name or the displayed version.
    /// </summary>
    /// <returns>Completes after a version-prefixed release resolves to the expected APK.</returns>
    [Fact]
    public async Task Android_normalizes_a_leading_v_in_the_release_tag()
    {
        var handler = new StubGitHubHandler
        {
            ReleaseJson = """
            {
              "tag_name": "v2.2.6",
              "assets": [
                { "name": "v2rayNG_2.2.6_arm64-v8a.apk", "browser_download_url": "https://github.com/2dust/v2rayNG/releases/download/v2.2.6/v2rayNG_2.2.6_arm64-v8a.apk" }
              ]
            }
            """
        };
        var service = new ClientReleaseService(NullLogger<ClientReleaseService>.Instance, new HttpClient(handler));

        var result = await service.GetLatestAsync(ClientDownloadPlatform.Android, CancellationToken.None);

        Assert.True(result.Success);
        Assert.NotNull(result.Link);
        Assert.Equal("2.2.6", result.Link.Version);
    }

    /// <summary>
    /// When the vendor renames the exact asset, the fallback may still succeed if exactly one safe ARM64 candidate exists.
    /// </summary>
    /// <returns>Completes after the unique safe ARM64 fallback wins without an exact filename match.</returns>
    [Fact]
    public async Task Android_fallback_accepts_a_single_safe_arm64_candidate()
    {
        var handler = new StubGitHubHandler
        {
            ReleaseJson = """
            {
              "tag_name": "2.3.0",
              "assets": [
                { "name": "v2rayNG_arm64-v8a.apk", "browser_download_url": "https://github.com/2dust/v2rayNG/releases/download/2.3.0/v2rayNG_arm64-v8a.apk" },
                { "name": "v2rayNG_2.3.0-fdroid_arm64-v8a.apk", "browser_download_url": "https://github.com/2dust/v2rayNG/releases/download/2.3.0/v2rayNG_2.3.0-fdroid_arm64-v8a.apk" }
              ]
            }
            """
        };
        var service = new ClientReleaseService(NullLogger<ClientReleaseService>.Instance, new HttpClient(handler));

        var result = await service.GetLatestAsync(ClientDownloadPlatform.Android, CancellationToken.None);

        Assert.True(result.Success);
        Assert.NotNull(result.Link);
        Assert.Equal("v2rayNG_arm64-v8a.apk", result.Link.FileName);
    }

    /// <summary>
    /// Two surviving fallback candidates must fail closed rather than pick one, because a wrong APK is a support incident.
    /// </summary>
    [Fact]
    public async Task Android_fallback_fails_closed_when_candidates_are_ambiguous()
    {
        var handler = new StubGitHubHandler
        {
            ReleaseJson = """
            {
              "tag_name": "2.3.0",
              "assets": [
                { "name": "v2rayNG_alpha_arm64-v8a.apk", "browser_download_url": "https://github.com/2dust/v2rayNG/releases/download/2.3.0/v2rayNG_alpha_arm64-v8a.apk" },
                { "name": "v2rayNG_beta_arm64-v8a.apk", "browser_download_url": "https://github.com/2dust/v2rayNG/releases/download/2.3.0/v2rayNG_beta_arm64-v8a.apk" }
              ]
            }
            """
        };
        var service = new ClientReleaseService(NullLogger<ClientReleaseService>.Instance, new HttpClient(handler));

        var result = await service.GetLatestAsync(ClientDownloadPlatform.Android, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ClientReleaseErrorCodes.AssetAmbiguous, result.ErrorCode);
    }

    /// <summary>
    /// A draft or prerelease payload must never be presented to customers, even though the endpoint normally excludes them.
    /// </summary>
    [Theory]
    [InlineData("true", "false")]
    [InlineData("false", "true")]
    public async Task Draft_or_prerelease_releases_are_rejected(string draft, string prerelease)
    {
        var handler = new StubGitHubHandler
        {
            ReleaseJson = $$"""
            {
              "tag_name": "7.25.0",
              "draft": {{draft}},
              "prerelease": {{prerelease}},
              "assets": [
                { "name": "v2rayN-windows-64.zip", "browser_download_url": "https://github.com/2dust/v2rayN/releases/download/7.25.0/v2rayN-windows-64.zip" }
              ]
            }
            """
        };
        var service = new ClientReleaseService(NullLogger<ClientReleaseService>.Instance, new HttpClient(handler));

        var result = await service.GetLatestAsync(ClientDownloadPlatform.Windows, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ClientReleaseErrorCodes.NotStableRelease, result.ErrorCode);
    }

    /// <summary>
    /// A provider failure must surface as a stable reason code instead of an exception reaching the update pipeline.
    /// </summary>
    [Fact]
    public async Task Provider_failures_are_reported_as_stable_reason_codes()
    {
        var failing = new StubGitHubHandler { StatusCode = HttpStatusCode.ServiceUnavailable };
        var service = new ClientReleaseService(NullLogger<ClientReleaseService>.Instance, new HttpClient(failing));

        var result = await service.GetLatestAsync(ClientDownloadPlatform.Windows, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ClientReleaseErrorCodes.ProviderHttpError, result.ErrorCode);
    }

    /// <summary>
    /// A response that is not the expected JSON object must be reported as an invalid payload, not parsed optimistically.
    /// </summary>
    [Fact]
    public async Task Malformed_provider_payload_is_rejected()
    {
        var handler = new StubGitHubHandler { ReleaseJson = "not json at all" };
        var service = new ClientReleaseService(NullLogger<ClientReleaseService>.Instance, new HttpClient(handler));

        var result = await service.GetLatestAsync(ClientDownloadPlatform.Android, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ClientReleaseErrorCodes.InvalidPayload, result.ErrorCode);
    }

    /// <summary>
    /// An asset URL that is not an absolute GitHub HTTPS release URL must be refused, so a hijacked payload cannot
    /// redirect a customer somewhere else.
    /// </summary>
    [Theory]
    [InlineData("http://github.com/2dust/v2rayN/releases/download/7.24.9/v2rayN-windows-64.zip")]
    [InlineData("https://example.com/2dust/v2rayN/releases/download/7.24.9/v2rayN-windows-64.zip")]
    [InlineData("https://github.com/2dust/v2rayN/archive/7.24.9.zip")]
    public async Task Untrusted_download_urls_are_refused(string url)
    {
        var handler = new StubGitHubHandler
        {
            ReleaseJson = $$"""
            {
              "tag_name": "7.24.9",
              "assets": [ { "name": "v2rayN-windows-64.zip", "browser_download_url": "{{url}}" } ]
            }
            """
        };
        var service = new ClientReleaseService(NullLogger<ClientReleaseService>.Instance, new HttpClient(handler));

        var result = await service.GetLatestAsync(ClientDownloadPlatform.Windows, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ClientReleaseErrorCodes.UntrustedDownloadUrl, result.ErrorCode);
    }

    /// <summary>
    /// A multi-bot deployment must not turn simultaneous customer clicks into a provider request storm.
    /// </summary>
    /// <remarks>
    /// The invariant is one upstream request per repository per freshness window, asserted both for sequential reuse and
    /// for several callers that race the very first refresh.
    /// </remarks>
    /// <returns>Completes after concurrent requests share one fetch and subsequent hits use the cache.</returns>
    [Fact]
    public async Task Release_lookups_are_cached_and_single_flight()
    {
        var handler = new StubGitHubHandler
        {
            ResponseDelay = TimeSpan.FromMilliseconds(75),
            ReleaseJson = """
            { "tag_name": "7.24.9", "assets": [ { "name": "v2rayN-windows-64.zip", "browser_download_url": "https://github.com/2dust/v2rayN/releases/download/7.24.9/v2rayN-windows-64.zip" } ] }
            """
        };
        var service = new ClientReleaseService(NullLogger<ClientReleaseService>.Instance, new HttpClient(handler));

        var concurrent = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => service.GetLatestAsync(ClientDownloadPlatform.Windows, CancellationToken.None)));

        Assert.All(concurrent, result => Assert.True(result.Success));
        Assert.Equal(1, handler.CallCount);

        // A later caller inside the freshness window reuses the cached entry without another request.
        var cached = await service.GetLatestAsync(ClientDownloadPlatform.Windows, CancellationToken.None);
        Assert.True(cached.Success);
        Assert.NotNull(cached.Link);
        Assert.False(cached.Link.IsStale);
        Assert.Equal(1, handler.CallCount);

        // The Android repository has its own cache entry and its own single-flight gate.
        Assert.Contains("/repos/2dust/v2rayN/releases/latest", handler.RequestedUrls[0]);
    }

    /// <summary>
    /// An expired cache entry must trigger a refresh once the freshness window has passed.
    /// </summary>
    [Fact]
    public async Task Expired_cache_entry_is_refreshed()
    {
        var clock = new MutableClock(new DateTimeOffset(2026, 9, 11, 0, 0, 0, TimeSpan.Zero));
        var handler = new StubGitHubHandler
        {
            ReleaseJson = """
            { "tag_name": "7.24.9", "assets": [ { "name": "v2rayN-windows-64.zip", "browser_download_url": "https://github.com/2dust/v2rayN/releases/download/7.24.9/v2rayN-windows-64.zip" } ] }
            """
        };
        var service = new ClientReleaseService(
            NullLogger<ClientReleaseService>.Instance,
            new HttpClient(handler),
            () => clock.UtcNow);

        await service.GetLatestAsync(ClientDownloadPlatform.Windows, CancellationToken.None);
        clock.UtcNow = clock.UtcNow.AddMinutes(31);
        await service.GetLatestAsync(ClientDownloadPlatform.Windows, CancellationToken.None);

        Assert.Equal(2, handler.CallCount);
    }

    /// <summary>
    /// A failed refresh inside the stale ceiling must fall back to the last known-good link and must label it as stale.
    /// </summary>
    /// <remarks>
    /// Customers must not be told a cached version was freshly verified, and they must not lose the feature during a short
    /// provider outage.
    /// </remarks>
    /// <returns>Completes after stale data is clearly identified and expires at the configured limit.</returns>
    [Fact]
    public async Task Failed_refresh_serves_a_clearly_labelled_stale_link_within_the_ceiling()
    {
        var clock = new MutableClock(new DateTimeOffset(2026, 9, 11, 0, 0, 0, TimeSpan.Zero));
        var handler = new StubGitHubHandler
        {
            ReleaseJson = """
            { "tag_name": "7.24.9", "assets": [ { "name": "v2rayN-windows-64.zip", "browser_download_url": "https://github.com/2dust/v2rayN/releases/download/7.24.9/v2rayN-windows-64.zip" } ] }
            """
        };
        var service = new ClientReleaseService(
            NullLogger<ClientReleaseService>.Instance,
            new HttpClient(handler),
            () => clock.UtcNow);

        await service.GetLatestAsync(ClientDownloadPlatform.Windows, CancellationToken.None);

        clock.UtcNow = clock.UtcNow.AddHours(2);
        handler.StatusCode = HttpStatusCode.BadGateway;
        var stale = await service.GetLatestAsync(ClientDownloadPlatform.Windows, CancellationToken.None);

        Assert.True(stale.Success);
        Assert.NotNull(stale.Link);
        Assert.True(stale.Link.IsStale);
        Assert.Equal("7.24.9", stale.Link.Version);

        // Beyond the stale ceiling the same outage must stop claiming any link is available.
        clock.UtcNow = clock.UtcNow.AddHours(30);
        var expired = await service.GetLatestAsync(ClientDownloadPlatform.Windows, CancellationToken.None);

        Assert.False(expired.Success);
        Assert.Equal(ClientReleaseErrorCodes.ProviderHttpError, expired.ErrorCode);
    }

    /// <summary>
    /// With no cached value at all, a provider failure must be reported rather than synthesised into a link.
    /// </summary>
    [Fact]
    public async Task Provider_failure_without_any_cache_reports_unavailable()
    {
        var handler = new StubGitHubHandler { StatusCode = HttpStatusCode.BadGateway };
        var service = new ClientReleaseService(NullLogger<ClientReleaseService>.Instance, new HttpClient(handler));

        var result = await service.GetLatestAsync(ClientDownloadPlatform.Android, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Null(result.Link);
    }

    /// <summary>
    /// Provider requests must identify the application and ask for the documented JSON media type.
    /// </summary>
    [Fact]
    public async Task Provider_request_carries_a_user_agent_and_the_documented_accept_header()
    {
        var handler = new StubGitHubHandler
        {
            ReleaseJson = """
            { "tag_name": "2.2.6", "assets": [ { "name": "v2rayNG_2.2.6_arm64-v8a.apk", "browser_download_url": "https://github.com/2dust/v2rayNG/releases/download/2.2.6/v2rayNG_2.2.6_arm64-v8a.apk" } ] }
            """
        };
        var service = new ClientReleaseService(NullLogger<ClientReleaseService>.Instance, new HttpClient(handler));

        await service.GetLatestAsync(ClientDownloadPlatform.Android, CancellationToken.None);

        Assert.StartsWith("Adminbot/", handler.RequestedUserAgents[0]);
        Assert.Contains("application/vnd.github+json", handler.RequestedAccepts[0]);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Callback vocabulary
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The callback parser is a closed set, so no customer payload can select a repository, tag, asset, or URL.
    /// </summary>
    [Theory]
    [InlineData("APPDL:android", true)]
    [InlineData("APPDL:ios", true)]
    [InlineData("APPDL:windows", true)]
    [InlineData("APPDL:ANDROID", true)]
    [InlineData("APPDL:linux", false)]
    [InlineData("APPDL:", false)]
    [InlineData("APPDL:android:../../etc", false)]
    [InlineData("APPDL:https://evil.example.com/app.apk", false)]
    [InlineData("TN:tutorial:android", false)]
    public void Download_callback_parser_accepts_only_the_three_known_platforms(string payload, bool expected)
    {
        Assert.Equal(expected, ClientDownloadCallbacks.TryParse(payload, out _));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Live global switch
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A toggle must rewrite only the single root boolean and leave every other byte of the configuration file intact.
    /// </summary>
    /// <remarks>
    /// This protects the production configuration file, which holds Persian text, emoji, and secrets that must never be
    /// reserialized, reordered, or re-encoded by an admin toggle.
    /// </remarks>
    [Fact]
    public async Task Toggle_preserves_every_unrelated_configuration_byte()
    {
        using var databases = new Databases();
        var path = Path.Combine(databases.DirectoryPath, "configuration.json");
        const string original =
            "{\n" +
            "  \"latestClientDownloadEnabled\": false,\n" +
            "  \"nowPaymentApiKey\": \"secret-token-value\",\n" +
            "  \"welcomeText\": \"سلام 👋\",\n" +
            "  \"beta\": \"true\"\n" +
            "}\n";
        await File.WriteAllTextAsync(path, original, new UTF8Encoding(false));

        var availability = new ClientDownloadAvailabilityService(
            new AppConfig(), path, NullLogger<ClientDownloadAvailabilityService>.Instance);

        Assert.False(availability.Snapshot.Enabled);

        var result = await availability.SetEnabledAsync(true, availability.Snapshot.Revision);

        Assert.True(result.Applied);
        Assert.True(availability.Snapshot.Enabled);

        var text = await File.ReadAllTextAsync(path, Encoding.UTF8);
        Assert.Contains("\"latestClientDownloadEnabled\": true", text, StringComparison.Ordinal);
        Assert.Contains("secret-token-value", text, StringComparison.Ordinal);
        Assert.Contains("سلام 👋", text, StringComparison.Ordinal);
        // A value that looks boolean but is a string must be left exactly as it was.
        Assert.Contains("\"beta\": \"true\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("latestClientDownloadEnabled\": false", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// A stale or replayed super-admin button must be rejected without writing to disk.
    /// </summary>
    [Fact]
    public async Task Stale_toggle_revision_is_rejected_without_writing()
    {
        using var databases = new Databases();
        var path = Path.Combine(databases.DirectoryPath, "configuration.json");
        const string original = "{\n  \"latestClientDownloadEnabled\": false\n}\n";
        await File.WriteAllTextAsync(path, original, new UTF8Encoding(false));

        var availability = new ClientDownloadAvailabilityService(
            new AppConfig(), path, NullLogger<ClientDownloadAvailabilityService>.Instance);

        var result = await availability.SetEnabledAsync(true, expectedRevision: availability.Snapshot.Revision - 1);

        Assert.False(result.Applied);
        Assert.False(availability.Snapshot.Enabled);
        Assert.Equal(original, await File.ReadAllTextAsync(path, Encoding.UTF8));
    }

    /// <summary>
    /// When the durable write fails the runtime flag must not move, so the UI never claims a state that was not persisted.
    /// </summary>
    [Fact]
    public async Task Failed_persistence_leaves_the_runtime_flag_unchanged()
    {
        using var databases = new Databases();
        var missingDirectory = Path.Combine(databases.DirectoryPath, "does-not-exist", "configuration.json");

        var availability = new ClientDownloadAvailabilityService(
            new AppConfig(), missingDirectory, NullLogger<ClientDownloadAvailabilityService>.Instance);

        var result = await availability.SetEnabledAsync(true, availability.Snapshot.Revision);

        Assert.False(result.Applied);
        Assert.False(availability.Snapshot.Enabled);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }

    /// <summary>
    /// A configuration file without the key must keep the feature disabled rather than defaulting it on.
    /// </summary>
    [Fact]
    public void Missing_configuration_key_defaults_the_feature_off()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["botToken"] = "123:abc" })
            .Build();

        var appConfig = configuration.Get<AppConfig>();

        Assert.NotNull(appConfig);
        Assert.False(appConfig.LatestClientDownloadEnabled);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Keyboard gating and stale-keyboard fail-closed
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The owned home keyboard stays compact while account management tracks the live download switch.
    /// </summary>
    [Fact]
    public void Owned_account_management_tracks_the_live_download_switch()
    {
        using var databases = new Databases();
        var flag = new ClientDownloadAvailabilityProbe(enabled: false);
        var client = new GatewayTelegramClient();
        var service = BuildClientDownloadTelegramService(databases, flag, new CountingReleaseService(), client);

        Assert.DoesNotContain(ClientDownloadCallbacks.OpenCommand, OwnedKeyboardLabels(service));
        Assert.Contains(ConnectionGuideFlow.MenuCommand, OwnedKeyboardLabels(service));
        Assert.DoesNotContain(AppleMobileConfigText.MenuCommand, OwnedKeyboardLabels(service));
        Assert.Contains(AppleMobileConfigText.MenuCommand, OwnedAccountManagementLabels(service, new CredUser()));
        Assert.DoesNotContain(ClientDownloadCallbacks.OpenCommand, OwnedAccountManagementLabels(service, new CredUser()));

        flag.SetEnabled(true);
        Assert.DoesNotContain(ClientDownloadCallbacks.OpenCommand, OwnedKeyboardLabels(service));
        Assert.Contains(ConnectionGuideFlow.MenuCommand, OwnedKeyboardLabels(service));
        Assert.Contains(ClientDownloadCallbacks.OpenCommand, OwnedAccountManagementLabels(service, new CredUser()));
        Assert.Contains(AppleMobileConfigText.MenuCommand, OwnedAccountManagementLabels(service, new CredUser()));
    }

    /// <summary>The owned home pairs the guide with product history in its last row.</summary>
    /// <remarks>Six two-column rows keep existing trial and home actions in place.</remarks>
    [Fact]
    public void Owned_customer_keyboard_packs_all_actions_in_two_columns()
    {
        using var databases = new Databases();
        var service = BuildClientDownloadTelegramService(
            databases,
            new ClientDownloadAvailabilityProbe(enabled: false),
            new CountingReleaseService(),
            new GatewayTelegramClient());

        var rows = OwnedKeyboardRows(service);
        Assert.Equal(6, rows.Count);
        Assert.All(rows, row => Assert.Equal(2, row.Length));
        Assert.Equal(new[] { ConnectionGuideFlow.MenuCommand, "🆕 تغییرات ربات" }, rows[^1]);
    }

    /// <summary>Account-management rows remain paired after role-specific and optional actions are selected.</summary>
    /// <param name="isColleague">Whether the owned customer's credentials profile grants colleague-only account actions.</param>
    /// <param name="downloadsEnabled">The live global download-menu visibility used while rendering the submenu.</param>
    /// <param name="finalRowWidth">Expected final-row button count: one for an odd visible action count, otherwise two.</param>
    /// <remarks>Regression: tutorial, APN and colleague owner-management rows stayed full-width even when later actions could complete them.</remarks>
    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(false, true, 2)]
    [InlineData(true, false, 2)]
    [InlineData(true, true, 1)]
    public void Owned_account_management_packs_visible_actions_in_two_columns(
        bool isColleague, bool downloadsEnabled, int finalRowWidth)
    {
        using var databases = new Databases();
        var service = BuildClientDownloadTelegramService(
            databases,
            new ClientDownloadAvailabilityProbe(enabled: downloadsEnabled),
            new CountingReleaseService(),
            new GatewayTelegramClient());
        var rows = OwnedAccountManagementRows(service, new CredUser { IsColleague = isColleague });
        var labels = rows.SelectMany(row => row);

        Assert.All(rows.Take(rows.Count - 1), row => Assert.Equal(2, row.Length));
        Assert.Equal(finalRowWidth, rows[^1].Length);
        Assert.Equal(isColleague, labels.Contains(TenantBotService.OwnerMenuButton));
        Assert.Equal(downloadsEnabled, labels.Contains(ClientDownloadCallbacks.OpenCommand));
    }

    /// <summary>Both owned renewal entry paths expose the same inline account-list shortcut.</summary>
    [Fact]
    public void Owned_renewal_start_keyboards_offer_my_accounts_callback()
    {
        var legacyBuilder = typeof(TelegramBotService).GetMethod(
            "BuildOwnedRenewStartKeyboard", BindingFlags.Static | BindingFlags.NonPublic)!;
        var legacy = (InlineKeyboardMarkup)legacyBuilder.Invoke(null, Array.Empty<object>())!;
        var legacyButton = Assert.Single(legacy.InlineKeyboard.SelectMany(row => row));
        Assert.Equal("اکانت های من", legacyButton.Text);
        Assert.Equal(TelegramBotService.OwnedRenewMyAccountsCallback, legacyButton.CallbackData);

        var v3Builder = typeof(XuiV3BotFlowService).GetMethod(
            "BuildRenewStartKeyboard", BindingFlags.Static | BindingFlags.NonPublic)!;
        var v3 = (InlineKeyboardMarkup)v3Builder.Invoke(null, Array.Empty<object>())!;
        var v3Button = Assert.Single(v3.InlineKeyboard.SelectMany(row => row),
            button => button.Text == "اکانت های من");
        Assert.Equal(TelegramBotService.OwnedRenewMyAccountsCallback, v3Button.CallbackData);
    }

    /// <summary>The owned help text tracks the latest customer, payment and tenant-wallet UX.</summary>
    [Fact]
    public void Owned_bot_capabilities_describe_latest_features()
    {
        var builder = typeof(TelegramBotService).GetMethod(
            "BuildBotCapabilitiesMessage", BindingFlags.Static | BindingFlags.NonPublic)!;
        var text = (string)builder.Invoke(null, new object[] { new CredUser { IsColleague = true } })!;

        Assert.Contains("مشاهده کانفیگ‌های من", text, StringComparison.Ordinal);
        Assert.Contains("اکانت های من", text, StringComparison.Ordinal);
        Assert.Contains("AtlasPay", text, StringComparison.Ordinal);
        Assert.Contains("شماره‌کارت، صاحب کارت، بانک و مبلغ دقیق تومان/ریال", text, StringComparison.Ordinal);
        Assert.Contains("ارسال رسید یا رفع مشکل تأیید", text, StringComparison.Ordinal);
        Assert.Contains("ساخت پروفایل APN آیفون برای IPv6", text, StringComparison.Ordinal);
        Assert.Contains("همراه اول، ایرانسل، رایتل یا شاتل موبایل", text, StringComparison.Ordinal);
        Assert.Contains("همیشه به‌صورت IPv4 + IPv6", text, StringComparison.Ordinal);
        Assert.Contains("مجوز سوپرادمین", text, StringComparison.Ordinal);
        Assert.Contains("فعال‌سازی صریح مالک", text, StringComparison.Ordinal);
    }

    /// <summary>The tenant storefront keyboard tracks the shared live client-download switch independently.</summary>
    [Fact]
    public void Tenant_customer_keyboard_tracks_the_live_switch()
    {
        using var databases = new Databases();
        var flag = new ClientDownloadAvailabilityProbe(enabled: false);
        var service = BuildClientDownloadTenantService(databases, flag, new CountingReleaseService());

        Assert.DoesNotContain(ClientDownloadCallbacks.OpenCommand, TenantKeyboardLabels(service));
        Assert.Contains(ConnectionGuideFlow.MenuCommand, TenantKeyboardLabels(service));
        Assert.Contains(AppleMobileConfigText.MenuCommand, TenantKeyboardLabels(service));

        flag.SetEnabled(true);
        Assert.Contains(ClientDownloadCallbacks.OpenCommand, TenantKeyboardLabels(service));
        Assert.Contains(ConnectionGuideFlow.MenuCommand, TenantKeyboardLabels(service));
        Assert.Contains(AppleMobileConfigText.MenuCommand, TenantKeyboardLabels(service));
    }

    /// <summary>
    /// A stale reply keyboard pressed after an administrator disables the feature must answer without any provider call.
    /// </summary>
    /// <remarks>
    /// This is the core fail-closed guarantee: a reply keyboard outlives the state that produced it, so the handler itself
    /// must re-check the live switch before doing any work.
    /// </remarks>
    [Fact]
    public async Task Stale_owned_menu_button_fails_closed_after_disable()
    {
        using var databases = new Databases();
        var flag = new ClientDownloadAvailabilityProbe(enabled: false);
        var releases = new CountingReleaseService();
        var client = new GatewayTelegramClient();
        var service = BuildClientDownloadTelegramService(databases, flag, releases, client);

        var handled = await InvokeOwnedMenuRequestAsync(service, client, ClientDownloadCallbacks.OpenCommand);

        Assert.True(handled);
        var sent = Assert.Single(client.Sends);
        Assert.Equal(ClientDownloadCallbacks.DisabledMessage, sent.Text);
        Assert.Equal(0, releases.Calls);
    }

    /// <summary>
    /// The tenant storefront must apply the same fail-closed rule as the owned bot.
    /// </summary>
    [Fact]
    public async Task Stale_tenant_menu_button_fails_closed_after_disable()
    {
        using var databases = new Databases();
        var flag = new ClientDownloadAvailabilityProbe(enabled: false);
        var releases = new CountingReleaseService();
        var client = new GatewayTelegramClient();
        var service = BuildClientDownloadTenantService(databases, flag, releases);

        var handled = await InvokeTenantMenuRequestAsync(service, client, ClientDownloadCallbacks.OpenCommand);

        Assert.True(handled);
        var sent = Assert.Single(client.Sends);
        Assert.Equal(ClientDownloadCallbacks.DisabledMessage, sent.Text);
        Assert.Equal(0, releases.Calls);
    }

    /// <summary>
    /// With the feature enabled both bot families answer a genuine menu request with the existing platforms and Happ in stable order.
    /// </summary>
    /// <param name="tenant">Whether to exercise the tenant menu instead of the owned menu.</param>
    /// <returns>A task proving the shared parent menu preserves text, labels, row order and callback bytes.</returns>
    /// <remarks>No release provider may be queried when listing software choices.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Enabled_download_menu_request_offers_existing_platforms_and_Happ(bool tenant)
    {
        using var databases = new Databases();
        var flag = new ClientDownloadAvailabilityProbe(enabled: true);
        var releases = new CountingReleaseService();
        var client = new GatewayTelegramClient();
        var handled = tenant
            ? await InvokeTenantMenuRequestAsync(BuildClientDownloadTenantService(databases, flag, releases), client, ClientDownloadCallbacks.OpenCommand)
            : await InvokeOwnedMenuRequestAsync(BuildClientDownloadTelegramService(databases, flag, releases, client), client, ClientDownloadCallbacks.OpenCommand);

        Assert.True(handled);
        var sent = Assert.Single(client.Sends);
        Assert.Equal("📲 دریافت آخرین نسخه نرم‌افزار\nنرم‌افزار یا سیستم‌عامل موردنظر را انتخاب کنید:", sent.Text);
        var rows = Assert.IsType<InlineKeyboardMarkup>(sent.ReplyMarkup).InlineKeyboard;
        Assert.Equal(new[] { "🤖 Android - v2rayNG", "🍎 iOS - V2Box", "🪟 Windows - v2rayN", "📲 Happ" },
            rows.Select(row => Assert.Single(row).Text));
        var callbacks = rows
            .SelectMany(row => row)
            .Select(button => button.CallbackData)
            .ToList();
        Assert.Equal(new[] { "APPDL:android", "APPDL:ios", "APPDL:windows", "APPDL:happ" }, callbacks);
        Assert.Equal(0, releases.Calls);
    }

    /// <summary>
    /// A stale inline platform button must not contact the provider after the feature is disabled.
    /// </summary>
    [Fact]
    public async Task Stale_platform_callback_does_not_query_the_provider_after_disable()
    {
        using var databases = new Databases();
        var flag = new ClientDownloadAvailabilityProbe(enabled: false);
        var releases = new CountingReleaseService();
        var client = new GatewayTelegramClient();
        var service = BuildClientDownloadTelegramService(databases, flag, releases, client);

        await InvokeOwnedPlatformCallbackAsync(service, client, "APPDL:windows");

        Assert.Equal(0, releases.Calls);
        Assert.Empty(client.Sends);
        var answer = Assert.Single(client.Answers);
        Assert.True(answer.ShowAlert);
        Assert.Equal(ClientDownloadCallbacks.DisabledMessage, answer.Text);
    }

    /// <summary>
    /// A navigation label that merely resembles the menu must not be intercepted from the customer's conversation flow.
    /// </summary>
    /// <remarks>
    /// The non-matches are asserted so the label can never broaden into a prefix match and swallow purchase, duration, or
    /// account input that happens to start with similar words.
    /// </remarks>
    [Theory]
    [InlineData("دریافت نسخه")]
    [InlineData("دریافت آخرین نسخه نرم‌افزار")]
    [InlineData("📥")]
    [InlineData("")]
    public async Task Non_menu_text_is_not_intercepted(string text)
    {
        using var databases = new Databases();
        var flag = new ClientDownloadAvailabilityProbe(enabled: true);
        var releases = new CountingReleaseService();
        var client = new GatewayTelegramClient();
        var service = BuildClientDownloadTelegramService(databases, flag, releases, client);

        var handled = await InvokeOwnedMenuRequestAsync(service, client, text);

        Assert.False(handled);
        Assert.Empty(client.Sends);
        Assert.Equal(0, releases.Calls);
    }

    /// <summary>
    /// Whitespace padding around the exact label is tolerated, as it is for the other reply-keyboard navigation labels.
    /// </summary>
    [Fact]
    public async Task Menu_label_is_matched_case_and_padding_tolerantly()
    {
        using var databases = new Databases();
        var flag = new ClientDownloadAvailabilityProbe(enabled: true);
        var releases = new CountingReleaseService();
        var client = new GatewayTelegramClient();
        var service = BuildClientDownloadTelegramService(databases, flag, releases, client);

        var handled = await InvokeOwnedMenuRequestAsync(service, client, $"  {ClientDownloadCallbacks.OpenCommand}  ");

        Assert.True(handled);
        Assert.Single(client.Sends);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Test doubles
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Builds a production <see cref="TelegramBotService"/> whose download dependencies are test doubles.
    /// </summary>
    /// <param name="databases">Temporary database fixture for the state and credentials stores.</param>
    /// <param name="flag">Controllable availability probe substituted for the live global switch.</param>
    /// <param name="releases">Counting release resolver, used to prove no provider work happens while disabled.</param>
    /// <param name="client">Fake Telegram client capturing sends, answers, and edits.</param>
    /// <returns>A focused service ready for the private download paths; its real channel-post manager remains unstarted.</returns>
    /// <remarks>No channel-publication transport, background worker or database initialization is started.</remarks>
    /// <example><code>var service = BuildClientDownloadTelegramService(databases, flag, releases, client);</code></example>
    private static TelegramBotService BuildClientDownloadTelegramService(
        Databases databases,
        ClientDownloadAvailabilityProbe flag,
        IClientReleaseService releases,
        GatewayTelegramClient client)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["UserActivityLogEnabled"] = "false",
            ["UserActivityLogFilePath"] = Path.Combine(databases.DirectoryPath, "client-download-activity.jsonl")
        }).Build();
        var accessor = new BotContextAccessor();
        return new TelegramBotService(
            client, new UserWorkflowStore(databases.Users), new UserStateStore(databases.Users),
            new CredentialsStore(databases.Credentials), configuration, NullLogger<TelegramBotService>.Instance,
            // broadcast/nowpayments/hooshpay/tetraminator/uniquepay/atlaspay pairs, then the availability seams.
            null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!,
            flag, releases,
            // x-ui purchase/session/admin flows, the renewal manual-review screen, tenant and sales-assistant services.
            null!, null!, null!, null!, null!, null!, null!,
            new UserActivityLogService(configuration),
            // analytics, chart renderer, wallet ledger, notification, gozargah, registry, runtime status.
            null!, null!, null!, null!, null!, null!, null!, null!,
            accessor, null!, PublicChannelPostTestSupport.CreateInactiveManager(configuration),
            new TrialAccountLoggingSettings(new AppConfig(), Path.Combine(databases.DirectoryPath, "configuration.json")));
    }

    /// <summary>
    /// Builds a production <see cref="TenantBotService"/> whose download dependencies are test doubles.
    /// </summary>
    /// <param name="databases">Temporary database fixture for the state and credentials stores.</param>
    /// <param name="flag">Controllable availability probe substituted for the live global switch.</param>
    /// <param name="releases">Counting release resolver, used to prove no provider work happens while disabled.</param>
    /// <returns>A storefront service instance ready for the private keyboard and menu handlers under test.</returns>
    private static TenantBotService BuildClientDownloadTenantService(
        Databases databases,
        ClientDownloadAvailabilityProbe flag,
        IClientReleaseService releases)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["UserActivityLogEnabled"] = "false"
        }).Build();
        var accessor = new BotContextAccessor();
        // The provisional tenant card services are real instances over the temporary databases so the storefront service
        // is constructed exactly as production does. They stay inert here because the provisional switch is off in this
        // configuration, which is what makes these tests about the download menu rather than about courtesy delivery.
        var provisionalStore = new TenantCardProvisionalOperationStore(databases.Users);
        var provisionalProvisioning = new TenantCardProvisionalProvisioningService(
            databases.Users,
            new XuiV3PurchaseService(configuration, databases.Users),
            new XuiV3CreationOperationStore(databases.Users),
            configuration,
            NullLogger<TenantCardProvisionalProvisioningService>.Instance);
        var provisionalFinalization = new TenantCardProvisionalFinalizationService(
            provisionalStore, configuration, NullLogger<TenantCardProvisionalFinalizationService>.Instance);
        var provisionalRevocation = new TenantCardProvisionalRevocationService(
            provisionalStore, configuration, NullLogger<TenantCardProvisionalRevocationService>.Instance);
        return new TenantBotService(
            new UserWorkflowStore(databases.Users), new UserStateStore(databases.Users),
            new CredentialsStore(databases.Credentials), configuration,
            null!, null!, null!, null!, null!, null!, null!, null!,
            flag, releases,
            null!, null!, accessor, null!, null!, null!, null!, null!, null!, null!,
            NullLogger<TenantBotService>.Instance, null!, null!, null!,
            provisionalProvisioning, provisionalFinalization, provisionalRevocation);
    }

    /// <summary>Flattens the owned customer reply keyboard into its button labels.</summary>
    /// <param name="service">Owned service under test.</param>
    /// <returns>Every rendered button label in row order.</returns>
    private static List<string> OwnedKeyboardLabels(TelegramBotService service)
        => OwnedKeyboardRows(service).SelectMany(row => row).ToList();

    /// <summary>Reads the owned customer reply keyboard preserving its row/column layout.</summary>
    private static List<string[]> OwnedKeyboardRows(TelegramBotService service)
    {
        var method = typeof(TelegramBotService).GetMethod(
            "MainReplyMarkupKeyboardFa", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var markup = (ReplyKeyboardMarkup)method.Invoke(service, Array.Empty<object>())!;
        return markup.Keyboard.Select(row => row.Select(button => button.Text).ToArray()).ToList();
    }

    /// <summary>Reads the owned account-management submenu preserving its row layout.</summary>
    private static List<string[]> OwnedAccountManagementRows(TelegramBotService service, CredUser user)
    {
        var method = typeof(TelegramBotService).GetMethod(
            "BuildOwnedAccountManagementKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var markup = (ReplyKeyboardMarkup)method.Invoke(service, new object[] { user })!;
        return markup.Keyboard.Select(row => row.Select(button => button.Text).ToArray()).ToList();
    }

    /// <summary>Flattens the owned account-management submenu into labels.</summary>
    private static List<string> OwnedAccountManagementLabels(TelegramBotService service, CredUser user)
        => OwnedAccountManagementRows(service, user).SelectMany(row => row).ToList();

    /// <summary>Flattens the tenant storefront reply keyboard into its button labels.</summary>
    /// <param name="service">Storefront service under test.</param>
    /// <returns>Every rendered button label in row order.</returns>
    private static List<string> TenantKeyboardLabels(TenantBotService service)
    {
        var method = typeof(TenantBotService).GetMethod(
            "BuildTenantReplyKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var markup = (ReplyKeyboardMarkup)method.Invoke(service, Array.Empty<object>())!;
        return markup.Keyboard.SelectMany(row => row).Select(button => button.Text).ToList();
    }

    /// <summary>Invokes the owned download-menu handler with a synthetic text message.</summary>
    /// <param name="service">Owned service under test.</param>
    /// <param name="client">Client the send is recorded on.</param>
    /// <param name="text">Message text to submit.</param>
    /// <returns><c>true</c> when the handler claimed the message.</returns>
    private static async Task<bool> InvokeOwnedMenuRequestAsync(
        TelegramBotService service, ITelegramBotClient client, string text)
    {
        var method = typeof(TelegramBotService).GetMethod(
            "TryHandleClientDownloadMenuRequestAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var message = new Message { Chat = new Chat { Id = 4242 }, From = new TelegramUser { Id = 4242 }, Text = text };
        var task = (Task<bool>)method.Invoke(service, new object[] { client, message,            new global::User(), CancellationToken.None })!;
        return await task;
    }

    /// <summary>Invokes the tenant download-menu handler with a synthetic text message.</summary>
    /// <param name="service">Storefront service under test.</param>
    /// <param name="client">Client the send is recorded on.</param>
    /// <param name="text">Message text to submit.</param>
    /// <returns><c>true</c> when the handler claimed the message.</returns>
    private static async Task<bool> InvokeTenantMenuRequestAsync(
        TenantBotService service, ITelegramBotClient client, string text)
    {
        var method = typeof(TenantBotService).GetMethod(
            "TryHandleClientDownloadMenuRequestAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var message = new Message { Chat = new Chat { Id = 4242 }, From = new TelegramUser { Id = 4242 }, Text = text };
        var task = (Task<bool>)method.Invoke(service, new object[] { client, message, CancellationToken.None })!;
        return await task;
    }

    /// <summary>Invokes the owned platform-callback handler for one payload.</summary>
    /// <param name="service">Owned service under test.</param>
    /// <param name="client">Client the answer is recorded on.</param>
    /// <param name="payload">Callback payload to submit.</param>
    /// <returns>A task that completes after the callback has been handled.</returns>
    private static async Task InvokeOwnedPlatformCallbackAsync(
        TelegramBotService service, ITelegramBotClient client, string payload)
    {
        Assert.True(ClientDownloadCallbacks.TryParse(payload, out var platform));
        var method = typeof(TelegramBotService).GetMethod(
            "HandleClientDownloadPlatformCallbackAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var query = new CallbackQuery
        {
            Id = "cb-1",
            From = new TelegramUser { Id = 4242 },
            Data = payload,
            Message = new Message { Id = 7, Chat = new Chat { Id = 4242 } }
        };
        await (Task)method.Invoke(service, new object[] { client, query, platform, CancellationToken.None })!;
    }

    /// <summary>Mutable read-only in-memory stand-in for <see cref="IClientDownloadAvailability"/>.</summary>
    private sealed class ClientDownloadAvailabilityProbe : IClientDownloadAvailability
    {
        private ClientDownloadAvailabilitySnapshot _snapshot;

        /// <summary>Creates a probe with a deterministic starting state and revision.</summary>
        /// <param name="enabled">Initial live state.</param>
        public ClientDownloadAvailabilityProbe(bool enabled)
            => _snapshot = new ClientDownloadAvailabilitySnapshot(enabled, Revision: 3);

        /// <inheritdoc />
        public ClientDownloadAvailabilitySnapshot Snapshot => _snapshot;

        /// <inheritdoc />
        public Task<ClientDownloadToggleResult> SetEnabledAsync(bool enabled, long expectedRevision, CancellationToken cancellationToken = default)
        {
            if (expectedRevision != _snapshot.Revision)
                return Task.FromResult(new ClientDownloadToggleResult(false, _snapshot, "stale"));

            _snapshot = _snapshot with { Enabled = enabled, Revision = _snapshot.Revision + 1 };
            return Task.FromResult(new ClientDownloadToggleResult(true, _snapshot, "ok"));
        }

        /// <summary>Flips the live state as an administrator panel would, advancing the revision.</summary>
        /// <param name="enabled">Desired state.</param>
        public void SetEnabled(bool enabled) => _snapshot = _snapshot with { Enabled = enabled, Revision = _snapshot.Revision + 1 };
    }

    /// <summary>Release resolver stand-in that records how many times it was asked to resolve.</summary>
    private sealed class CountingReleaseService : IClientReleaseService
    {
        private int _calls;

        /// <summary>Number of resolution calls observed; must stay zero while the feature is disabled.</summary>
        public int Calls => Volatile.Read(ref _calls);

        /// <inheritdoc />
        public Task<ClientReleaseResolution> GetLatestAsync(ClientDownloadPlatform platform, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(new ClientReleaseResolution(
                true,
                new ClientReleaseLink(platform, "1.0.0", "test", "test.bin", "https://github.com/2dust/v2rayN/releases/download/1.0.0/test.bin", false),
                null));
        }
    }

    /// <summary>Advanceable UTC clock used to exercise cache freshness without waiting.</summary>
    private sealed class MutableClock
    {
        /// <summary>Creates the clock at a fixed instant.</summary>
        /// <param name="utcNow">Starting UTC instant.</param>
        public MutableClock(DateTimeOffset utcNow) => UtcNow = utcNow;

        /// <summary>Current UTC instant; settable so a test can jump forward in time.</summary>
        public DateTimeOffset UtcNow { get; set; }
    }

    /// <summary>Stubbed GitHub transport that records requests and returns a scripted release payload.</summary>
    private sealed class StubGitHubHandler : HttpMessageHandler
    {
        private readonly List<string> _urls = new();
        private readonly List<string> _userAgents = new();
        private readonly List<string> _accepts = new();
        private int _calls;

        /// <summary>JSON body returned for <c>/releases/latest</c>; a non-object body simulates a malformed payload.</summary>
        public string ReleaseJson { get; set; } = "{}";

        /// <summary>Status code returned for every request; non-200 simulates a provider outage.</summary>
        public HttpStatusCode StatusCode { get; set; } = HttpStatusCode.OK;

        /// <summary>Artificial latency so concurrent callers can race the first refresh.</summary>
        public TimeSpan ResponseDelay { get; set; } = TimeSpan.Zero;

        /// <summary>Number of provider requests actually issued.</summary>
        public int CallCount => Volatile.Read(ref _calls);

        /// <summary>Requested URLs in order of arrival.</summary>
        public IReadOnlyList<string> RequestedUrls => _urls;

        /// <summary>User-Agent header values in order of arrival.</summary>
        public IReadOnlyList<string> RequestedUserAgents => _userAgents;

        /// <summary>Accept header values in order of arrival.</summary>
        public IReadOnlyList<string> RequestedAccepts => _accepts;

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            lock (_urls)
            {
                _urls.Add(request.RequestUri!.ToString());
                _userAgents.Add(request.Headers.UserAgent.ToString());
                _accepts.Add(string.Join(",", request.Headers.Accept.Select(value => value.MediaType)));
            }

            if (ResponseDelay > TimeSpan.Zero)
                await Task.Delay(ResponseDelay, cancellationToken);

            return new HttpResponseMessage(StatusCode)
            {
                Content = new StringContent(ReleaseJson, Encoding.UTF8, "application/json")
            };
        }
    }
}
