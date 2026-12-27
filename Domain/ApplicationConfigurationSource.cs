using Microsoft.Extensions.Configuration;
using System.Text.Json.Nodes;

namespace Adminbot.Domain;

/// <summary>Pins one private layout beneath the explicit host content root for the lifetime of a process.</summary>
/// <remarks>Assembly-directory and shell-directory fallback are forbidden: configuration, databases and configuration editors must agree on the same host-owned Data directory. This service never rewrites configuration or starts a receiver.</remarks>
public sealed class ApplicationConfigurationSource
{
    /// <summary>The absolute private JSON source used at startup; safe only for authorized local/operator diagnostics, never a public endpoint.</summary>
    public string FilePath { get; }

    /// <summary>The explicit absolute host content root, never an assembly shadow directory.</summary>
    private readonly string _contentRoot;

    /// <summary>Absolute split directory, or null for the original private file.</summary>
    private readonly string _directory;

    /// <summary>True only for explicit split activation or isolated candidate validation.</summary>
    public bool IsSplit => _directory != null;

    /// <summary>Resolves the host-owned layout once. Merely exporting files cannot activate them.</summary>
    /// <param name="contentRootPath">Required fully qualified application content root from IWebHostEnvironment.ContentRootPath, not an operator-supplied callback or guessed assembly directory.</param>
    /// <remarks>The existing deployment's WorkingDirectory/content-root and preserved Data layout remain authoritative. Missing files are not repaired from the example or another release.</remarks>
    /// <exception cref="ArgumentException">The content root is absent or not fully qualified.</exception>
    /// <example><code>var source = new ApplicationConfigurationSource(builder.Environment.ContentRootPath);</code></example>
    public ApplicationConfigurationSource(string contentRootPath) : this(contentRootPath, SelectedDirectory(contentRootPath)) { }

    /// <summary>Pins a source explicitly for the offline parity gate, independent of the live marker.</summary>
    /// <param name="contentRootPath">Absolute host content root containing the preserved Data directory.</param>
    /// <param name="directory">Absolute operator staging or split directory; null means legacy only.</param>
    /// <remarks>Never merge, fall back or follow a customer-supplied path.</remarks>
    internal ApplicationConfigurationSource(string contentRootPath, string directory)
    {
        if (string.IsNullOrWhiteSpace(contentRootPath) || !Path.IsPathFullyQualified(contentRootPath))
            throw new ArgumentException("Application configuration requires an explicit absolute content root.", nameof(contentRootPath));
        _contentRoot = Path.GetFullPath(contentRootPath);
        _directory = directory;
        FilePath = EditorPath(nameof(AppConfig.DatabaseCleanup));
    }

    /// <summary>Reads a mode marker without treating permission failures or malformed content as permission to downgrade.</summary>
    /// <param name="root">Absolute startup content root, required even when no marker exists.</param>
    /// <returns>Split directory if explicitly enabled; null only for a missing marker.</returns>
    /// <exception cref="InvalidDataException">The marker exists but is not recognized.</exception>
    private static string SelectedDirectory(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
            throw new ArgumentException("Application configuration requires an explicit absolute content root.", nameof(root));
        try
        {
            if (File.ReadAllText(Path.Combine(root, "Data", "configuration.mode")).Trim() != "split-v1")
                throw new InvalidDataException("Unknown configuration mode.");
            return Path.GetFullPath(Path.Combine(root, "Data", "Configuration"));
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    /// <summary>Resolves the only writable document for one panel toggle.</summary>
    /// <param name="key">Fixed global AppConfig property from the application, not a callback value.</param>
    /// <returns>Absolute private file path to pass to the atomic boolean editor.</returns>
    /// <remarks>All gateways share payments; sales and renewals share xui. No bot-specific storage is modified.</remarks>
    /// <example><code>var path = source.EditorPath(nameof(AppConfig.LatestClientDownloadEnabled));</code></example>
    internal string EditorPath(string key) => IsSplit
        ? Path.Combine(_directory, ConfigurationSections.Owner(key) + ".json")
        : Path.Combine(_contentRoot, "Data", "configuration.json");

    /// <summary>Documents required together for the selected host settings, excluding the independently addressed catalog.</summary>
    internal string[] SettingsPaths => IsSplit
        ? ConfigurationSections.Modules.Select(name => Path.Combine(_directory, name + ".json"))
            .Append(Path.Combine(_directory, SplitSettings.PrivateFile)).ToArray()
        : [FilePath];

    /// <summary>Reads the selected settings and extracts the catalog location relative to the host, never the shell.</summary>
    /// <param name="catalogPath">Receives the absolute catalog source, including a legacy custom location if specified.</param>
    /// <returns>All private settings except the layout-specific catalog locator. Never serialize to logs.</returns>
    /// <remarks>Split mode uses its sibling catalog exclusively. The locator is restored for existing binders.</remarks>
    internal JsonObject ReadSettings(out string catalogPath)
    {
        var settings = IsSplit ? SplitSettings.Read(_directory) : ConfigurationJson.Read(FilePath);
        if (settings.Remove(nameof(AppConfig.XuiV3ServicePlansPath), out var locator) && IsSplit)
            throw new InvalidDataException("Split layout cannot redirect its catalog.");
        var path = locator?.GetValue<string>();
        catalogPath = IsSplit ? Path.Combine(_directory, "service-plans.json")
            : Path.GetFullPath(string.IsNullOrWhiteSpace(path) ? new AppConfig().XuiV3ServicePlansPath : path, _contentRoot);
        return settings;
    }

    /// <summary>Loads the diagnostic configuration root; legacy diagnostic readers need no catalog.</summary>
    /// <returns>The live configuration root, including unknown production keys. The caller owns its lifetime and must dispose it through IDisposable after the host stops; bound startup option snapshots remain startup-bound.</returns>
    /// <remarks>Split mode always validates the complete set. Use LoadValidated for host initialization, also in legacy mode.</remarks>
    /// <exception cref="FileNotFoundException">The required authoritative configuration file does not exist.</exception>
    /// <exception cref="InvalidDataException">The selected file contains malformed JSON.</exception>
    /// <example><code>var configuration = source.Load(); // Register this same root as IConfiguration.</code></example>
    public IConfigurationRoot Load() => new ConfigurationRoot([new RuntimeConfigurationProvider(this, validate: IsSplit, watch: true)]);

    /// <summary>Binds a complete validated settings and pricing snapshot before DI, jobs or database startup.</summary>
    /// <param name="watch">True for the single running host, false for read-only preflight or parity checks.</param>
    /// <returns>A disposable configuration root. Reuse this exact root for all stores and pricing services.</returns>
    /// <remarks>Failed live changes cannot displace the current snapshot; initial failures stop startup.</remarks>
    /// <exception cref="InvalidDataException">The selected sources fail structural or feature validation.</exception>
    /// <example><code>using var root = source.LoadValidated(watch: false);</code></example>
    internal ConfigurationRoot LoadValidated(bool watch) =>
        new([new RuntimeConfigurationProvider(this, validate: true, watch)]);
}
