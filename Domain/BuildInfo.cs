using System.Reflection;

/// <summary>Exposes non-secret immutable source identity embedded in the running application assembly.</summary>
/// <remarks>
/// The .NET SDK appends <c>SourceRevisionId</c> to the informational version. Release tooling must build from a clean,
/// exact commit and may pass <c>/p:SourceRevisionId=&lt;sha&gt;</c> explicitly. No filesystem or Git command is used at runtime.
/// </remarks>
public static class BuildInfo
{
    /// <summary>Stable three-part product version, independent of CI retries and the machine running the bot.</summary>
    public static string ProductVersion { get; } = typeof(BuildInfo).Assembly.GetName().Version.ToString(3);

    /// <summary>Diagnostic workflow run number and attempt, or a UTC timestamp for a local build. Never a notice key.</summary>
    public static string Number { get; } = typeof(BuildInfo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(x => x.Key == "ProductBuild").Value;

    /// <summary>Gets the source commit SHA embedded by the SDK, or <c>unknown</c> when provenance was not supplied.</summary>
    public static string Commit { get; } = ReadCommit();

    /// <summary>Gets the MSBuild configuration embedded as assembly metadata, normally <c>Release</c>.</summary>
    public static string Configuration { get; } = typeof(BuildInfo).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(x => string.Equals(x.Key, "BuildConfiguration", StringComparison.Ordinal))?.Value ?? "unknown";

    /// <summary>Extracts a full hexadecimal commit SHA from the SDK informational version.</summary>
    /// <returns>A forty-character lowercase or uppercase hexadecimal SHA, or <c>unknown</c>.</returns>
    /// <remarks>The full informational version is not returned because it also contains the product version.</remarks>
    private static string ReadCommit()
    {
        var informational = typeof(BuildInfo).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var candidate = informational?.Split('+').LastOrDefault();
        return candidate?.Length == 40 && candidate.All(Uri.IsHexDigit) ? candidate : "unknown";
    }
}
