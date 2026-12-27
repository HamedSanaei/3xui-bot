using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Adminbot.Application.ClientDownloads;
using Adminbot.Domain;
using Adminbot.Telegram.Downloads;
using Xunit;

/// <summary>Guards the extracted libraries in the built binaries, including types reached via transitive packages.</summary>
/// <remarks>Complements the evaluated MSBuild project graph. The transitional host still owns legacy adapters.</remarks>
public sealed class ArchitectureTests
{
    /// <summary>Guards the panel adapter against references back to the host, bot SDK or database.</summary>
    /// <remarks>Checks actual compiled references even when packages are available transitively.</remarks>
    [Fact]
    public void Panel_transport_and_wire_types_belong_to_infrastructure()
    {
        var adapter = typeof(Adminbot.Infrastructure.Xui.XuiTransport).Assembly;
        Assert.Equal("Adminbot.Infrastructure", adapter.GetName().Name);
        Assert.Same(adapter, typeof(XuiV3Client).Assembly);
        Assert.Same(adapter, typeof(XuiV3ApiException).Assembly);
        Assert.DoesNotContain(adapter.GetReferencedAssemblies(), reference =>
            MatchesPrefix(reference.Name!, ["Adminbot", "Telegram", "Microsoft.EntityFrameworkCore", "Microsoft.Data.Sqlite"]));
    }

    /// <summary>Proves distinct core libraries are loaded and neither consumes transport, persistence or host types.</summary>
    /// <remarks>Reads ECMA-335 metadata only. Does not start the host or construct any adapter.</remarks>
    [Fact]
    public void Download_core_has_no_outward_type_dependencies()
    {
        var domain = typeof(ClientDownloadPlatform).Assembly;
        var application = typeof(GetClientDownloadMenu).Assembly;
        Assert.Equal("Adminbot.Domain", domain.GetName().Name);
        Assert.Equal("Adminbot.Application", application.GetName().Name);
        Assert.Contains(application.GetReferencedAssemblies(), reference => reference.Name == domain.GetName().Name);
        foreach (var assembly in new[] { domain, application })
        {
            using var image = new PEReader(File.OpenRead(assembly.Location));
            var metadata = image.GetMetadataReader();
            var namespaces = metadata.TypeReferences
                .Select(handle => metadata.GetString(metadata.GetTypeReference(handle).Namespace));
            Assert.DoesNotContain(namespaces.Distinct(), IsAdapterNamespace);
        }
    }

    /// <summary>Proves the Telegram presentation layer stays isolated from host, EF Core, HTTP, and payment adapters.</summary>
    /// <remarks>Reads compiled metadata from <c>Adminbot.Telegram.dll</c> to guard against transitive leakage.</remarks>
    [Fact]
    public void Telegram_layer_has_no_host_persistence_or_http_dependencies()
    {
        var telegram = typeof(ClientDownloadPresenter).Assembly;
        var application = typeof(GetClientDownloadMenu).Assembly;
        Assert.Equal("Adminbot.Telegram", telegram.GetName().Name);
        var referencedNames = telegram.GetReferencedAssemblies().Select(reference => reference.Name).ToArray();
        Assert.Contains(application.GetName().Name, referencedNames);
        Assert.DoesNotContain("Adminbot", referencedNames);
        using var image = new PEReader(File.OpenRead(telegram.Location));
        var metadata = image.GetMetadataReader();
        var namespaces = metadata.TypeReferences
            .Select(handle => metadata.GetString(metadata.GetTypeReference(handle).Namespace));
        Assert.DoesNotContain(namespaces.Distinct(), IsForbiddenForTelegramNamespace);
    }

    /// <summary>Injects prohibited type references into the same predicate used by the core binary check.</summary>
    /// <param name="candidate">Synthetic namespace of an outer or inner dependency, never a loaded provider.</param>
    /// <param name="forbidden">True when using a type from that namespace must break the core boundary.</param>
    /// <remarks>Checks exact roots, nested namespaces and a similarly named but unrelated namespace.</remarks>
    [Theory]
    [InlineData("Telegram.Bot.Types", true)]
    [InlineData("Adminbot.Telegram.Downloads", true)]
    [InlineData("Adminbot.Infrastructure.Xui", true)]
    [InlineData("Microsoft.EntityFrameworkCore", true)]
    [InlineData("System.Net.Http", true)]
    [InlineData("Adminbot.Services.Telemetry", true)]
    [InlineData("Adminbot.Domain", false)]
    [InlineData("System.Net.HttpOther", false)]
    public void Boundary_detects_an_injected_dependency(string candidate, bool forbidden) =>
        Assert.Equal(forbidden, IsAdapterNamespace(candidate));

    /// <summary>Injects prohibited and allowed namespaces into the Telegram presentation boundary predicate.</summary>
    /// <param name="candidate">Synthetic namespace checked against the Telegram layer's allowed references.</param>
    /// <param name="forbidden">True when referencing that namespace from <c>Adminbot.Telegram</c> must fail.</param>
    [Theory]
    [InlineData("Microsoft.EntityFrameworkCore", true)]
    [InlineData("Microsoft.Data.Sqlite", true)]
    [InlineData("Microsoft.Extensions.Configuration", true)]
    [InlineData("Microsoft.Extensions.Hosting", true)]
    [InlineData("Adminbot.Infrastructure.Xui", true)]
    [InlineData("Microsoft.AspNetCore.Http", true)]
    [InlineData("Adminbot.Services", true)]
    [InlineData("Adminbot.Data", true)]
    [InlineData("System.Net.Http", true)]
    [InlineData("Newtonsoft.Json", true)]
    [InlineData("Telegram.Bot.Types", false)]
    [InlineData("Adminbot.Application.Releases", false)]
    [InlineData("Adminbot.Domain", false)]
    public void Telegram_boundary_detects_an_injected_dependency(string candidate, bool forbidden) =>
        Assert.Equal(forbidden, IsForbiddenForTelegramNamespace(candidate));

    /// <summary>Matches complete adapter namespace segments forbidden in core Domain and Application assemblies.</summary>
    /// <param name="candidate">Namespace from assembly metadata; empty for some nested type references.</param>
    /// <returns>True when a core reference must be rejected even if the dependency is available transitively.</returns>
    /// <remarks>Extending this list requires a corresponding injected example. Project edges are verified separately.</remarks>
    /// <example><code>Assert.True(IsAdapterNamespace("Telegram.Bot"));</code></example>
    private static bool IsAdapterNamespace(string candidate)
    {
        string[] forbidden = ["Telegram", "Adminbot.Telegram", "Adminbot.Infrastructure", "Adminbot.Services", "Adminbot.Data", "System.Net.Http",
            "Microsoft.EntityFrameworkCore", "Microsoft.Data.Sqlite", "Microsoft.Extensions.Configuration"];
        return MatchesPrefix(candidate, forbidden);
    }

    /// <summary>Matches complete namespace segments forbidden in the Telegram presentation layer.</summary>
    /// <param name="candidate">Namespace from compiled assembly metadata.</param>
    /// <returns>True when the namespace belongs to host, storage, web, worker, HTTP, or configuration adapters.</returns>
    private static bool IsForbiddenForTelegramNamespace(string candidate)
    {
        string[] forbidden = ["Adminbot.Infrastructure", "Adminbot.Services", "Adminbot.Data", "System.Net.Http", "Newtonsoft.Json",
            "Microsoft.EntityFrameworkCore", "Microsoft.Data.Sqlite", "Microsoft.Extensions.Configuration",
            "Microsoft.Extensions.Hosting", "Microsoft.AspNetCore"];
        return MatchesPrefix(candidate, forbidden);
    }

    /// <summary>Checks whether a namespace matches any forbidden root or nested child segment.</summary>
    /// <param name="candidate">Namespace string read from assembly metadata.</param>
    /// <param name="prefixes">Forbidden root namespaces.</param>
    /// <returns>True on exact root match or dot-delimited child match.</returns>
    private static bool MatchesPrefix(string candidate, string[] prefixes) =>
        prefixes.Any(prefix => candidate == prefix || candidate.StartsWith(prefix + ".", StringComparison.Ordinal));
}
