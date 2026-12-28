using System.Text.Json.Nodes;

namespace Adminbot.Domain;

/// <summary>Offline, operator-only export, comparison and explicit cutover of the host's private configuration.</summary>
/// <remarks>Run with exclusive access to settings. No host, database, receiver, wallet or panel service is constructed.</remarks>
internal static class ConfigurationTransfer
{
    /// <summary>Creates a new restricted candidate directory beside the untouched legacy sources.</summary>
    /// <param name="root">Absolute host content root selected by the operator, never a Telegram parameter.</param>
    /// <remarks>Verify prior to a same-volume directory rename. An existing candidate is never overwritten or merged.</remarks>
    /// <exception cref="IOException">An output already exists or staging or promotion failed.</exception>
    /// <exception cref="InvalidDataException">A source or the resulting candidate is invalid or unequal.</exception>
    /// <example><code>ConfigurationTransfer.Export(environment.ContentRootPath);</code></example>
    internal static void Export(string root)
    {
        var source = new ApplicationConfigurationSource(root);
        var destination = Path.Combine(root, "Data", "Configuration");
        if (source.IsSplit || Path.Exists(destination)) throw new IOException("Configuration candidate already exists.");
        var settings = source.ReadSettings(out var path);
        var catalog = ConfigurationJson.Read(path);
        CatalogDocument.Compact(catalog);

        var stage = Path.Combine(root, "Data", ".configuration-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(stage);
        else Directory.CreateDirectory(stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            SplitSettings.Write(stage, settings);
            ConfigurationJson.Create(Path.Combine(stage, "service-plans.json"), catalog);
            Compare(root, stage);
            Directory.Move(stage, destination);
        }
        finally
        {
            // Only the random, process-owned staging directory can be discarded; never touch a promoted candidate.
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }

    /// <summary>Compares the staged layout against the two original inputs and optionally publishes a cutover marker.</summary>
    /// <param name="root">Absolute host content root shared by the operator and service.</param>
    /// <param name="activate">False is read-only. True requires an explicit offline administrator command with the service stopped.</param>
    /// <remarks>Only creates a previously absent marker. Restart is required. No setting, catalog or prior receipt is rewritten.</remarks>
    /// <exception cref="InvalidDataException">Any document failed validation or parity.</exception>
    /// <exception cref="IOException">A required file is unavailable or a layout was already activated.</exception>
    /// <example><code>ConfigurationTransfer.Verify(root, activate: false);</code></example>
    internal static void Verify(string root, bool activate)
    {
        Compare(root, Path.Combine(root, "Data", "Configuration"));
        if (!activate) return;

        var marker = Path.Combine(root, "Data", "configuration.mode");
        var temporary = marker + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write("split-v1"u8);
                stream.Flush(true);
            }
            File.Move(temporary, marker);
        }
        finally { File.Delete(temporary); }
    }

    /// <summary>Validates both isolated sources, then compares all raw keys and the expanded catalog, not just typed known keys.</summary>
    /// <param name="root">Absolute legacy host root, also used to resolve its custom relative catalog.</param>
    /// <param name="directory">Absolute staged or final module directory under this root.</param>
    /// <remarks>Only the catalog locator may differ. No values, differences or secrets are logged.</remarks>
    /// <exception cref="InvalidDataException">A value, array order, unknown extension or shared definition differs.</exception>
    private static void Compare(string root, string directory)
    {
        var legacy = new ApplicationConfigurationSource(root, null);
        var split = new ApplicationConfigurationSource(root, directory);
        using var original = legacy.LoadValidated(watch: false);
        using var candidate = split.LoadValidated(watch: false);
        var left = legacy.ReadSettings(out var legacyPath);
        var right = split.ReadSettings(out var splitPath);
        var catalog = ConfigurationJson.Read(splitPath);
        CatalogDocument.Expand(catalog);
        if (!JsonNode.DeepEquals(left, right) || !JsonNode.DeepEquals(ConfigurationJson.Read(legacyPath), catalog))
            throw new InvalidDataException("Configuration parity failed.");
    }
}
