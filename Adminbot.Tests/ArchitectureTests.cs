using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Adminbot.Application.ClientDownloads;
using Adminbot.Domain;
using Xunit;

/// <summary>Guards the extracted core in the built binaries, including types reached via transitive packages.</summary>
/// <remarks>Complements the evaluated MSBuild project graph. The transitional host still owns legacy adapters.</remarks>
public sealed class ArchitectureTests
{
    /// <summary>Proves distinct libraries are loaded and neither consumes transport, persistence or host types.</summary>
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

    /// <summary>Injects prohibited type references into the same predicate used by the binary check.</summary>
    /// <param name="candidate">Synthetic namespace of an outer or inner dependency, never a loaded provider.</param>
    /// <param name="forbidden">True when using a type from that namespace must break the core boundary.</param>
    /// <remarks>Checks exact roots, nested namespaces and a similarly named but unrelated namespace.</remarks>
    [Theory]
    [InlineData("Telegram.Bot.Types", true)]
    [InlineData("Microsoft.EntityFrameworkCore", true)]
    [InlineData("System.Net.Http", true)]
    [InlineData("Adminbot.Services.Telemetry", true)]
    [InlineData("Adminbot.Domain", false)]
    [InlineData("System.Net.HttpOther", false)]
    public void Boundary_detects_an_injected_dependency(string candidate, bool forbidden) =>
        Assert.Equal(forbidden, IsAdapterNamespace(candidate));

    /// <summary>Matches complete adapter namespace segments, not arbitrary substrings of a type name.</summary>
    /// <param name="candidate">Namespace from assembly metadata; empty for some nested type references.</param>
    /// <returns>True when a core reference must be rejected even if the dependency is available transitively.</returns>
    /// <remarks>Extending this list requires a corresponding injected example. Project edges are verified separately.</remarks>
    /// <example><code>Assert.True(IsAdapterNamespace("Telegram.Bot")); </code></example>
    private static bool IsAdapterNamespace(string candidate)
    {
        string[] forbidden = ["Telegram", "Adminbot.Services", "Adminbot.Data", "System.Net.Http",
            "Microsoft.EntityFrameworkCore", "Microsoft.Data.Sqlite", "Microsoft.Extensions.Configuration"];
        return forbidden.Any(prefix => candidate == prefix || candidate.StartsWith(prefix + ".", StringComparison.Ordinal));
    }
}
