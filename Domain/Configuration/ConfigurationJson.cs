using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Adminbot.Domain;

/// <summary>Strict, case-insensitive JSON boundary shared by file conversion, runtime reload and preflight.</summary>
/// <remarks>Never include input text, field values or parser exceptions in operator diagnostics.</remarks>
internal static class ConfigurationJson
{
    /// <summary>Match the configuration binder's comparison, including nested bot and gateway properties.</summary>
    internal static readonly JsonNodeOptions Names = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Pretty UTF-8 for private files only, never interpolated into HTML or Telegram messages.</summary>
    private static readonly JsonSerializerOptions Output = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Reads one object, accepting legacy comments and trailing commas but rejecting duplicate names at any depth.</summary>
    /// <param name="path">Absolute host-owned path to a required document; never a name supplied by a customer.</param>
    /// <returns>A detached mutable tree reserved for validation or conversion, not safe for logs.</returns>
    /// <remarks>Materialize every object: lazy DOM parsing alone does not catch mixed-case duplicates.</remarks>
    /// <exception cref="IOException">The source cannot be read.</exception>
    /// <exception cref="InvalidDataException">Malformed UTF-8, JSON, ambiguous names or a non-object document.</exception>
    internal static JsonObject Read(string path)
    {
        try
        {
            // Keep the old handle readable while an editor atomically replaces its name, including on Windows.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
            var node = JsonNode.Parse(reader.ReadToEnd(), Names,
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, AllowDuplicateProperties = false });
            if (node is not JsonObject root) throw new InvalidDataException("Expected a configuration object.");
            ValidateNames(root);
            return root;
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException or InvalidOperationException)
        {
            throw new InvalidDataException("Invalid or duplicate configuration fields.");
        }
    }

    /// <summary>Forces key comparison recursively, even inside unbound extensions.</summary>
    /// <param name="node">One possibly null JSON value from the current in-memory document.</param>
    /// <remarks>Names stay intact; flattened binder collisions are checked by the framework JSON provider.</remarks>
    private static void ValidateNames(JsonNode node)
    {
        if (node is JsonObject obj)
            foreach (var item in obj)
                ValidateNames(item.Value);
        if (node is JsonArray array)
            foreach (var element in array) ValidateNames(element);
    }

    /// <summary>Creates one staging file without truncating any existing file.</summary>
    /// <param name="path">Absolute new filename inside the restricted staging tree.</param>
    /// <param name="document">Required private object, potentially containing secrets; never log.</param>
    /// <remarks>On Unix only the operator can access these bytes. Windows inherits the protected Data ACL.</remarks>
    /// <exception cref="IOException">Creation or durable flush failed; no directory is promoted.</exception>
    internal static void Create(string path, JsonObject document)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var stream = new FileStream(path, options);
        JsonSerializer.Serialize(stream, document, Output);
        stream.Flush(true);
    }
}
