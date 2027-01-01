using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ekin.Cli;

/// <summary>
/// A generation request: which template, which version, the project name and its options. The same
/// format is the generated project's template-origin.json, so a project's provenance is a spec that
/// reproduces it. Schema: schemas/ek-spec.schema.json (from <c>ek schema</c>).
/// </summary>
public sealed record ProjectSpec
{
    public const int CurrentVersion = 1;

    /// <summary>Null for the template-origin.json of template versions before 0.5, which had no spec version.</summary>
    public int? SpecVersion { get; init; }

    public string? Template { get; init; }

    public string? Package { get; init; }

    public string? Version { get; init; }

    public string? Name { get; init; }

    public string? Preset { get; init; }

    public IReadOnlyDictionary<string, string> Options { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// Set by <c>ek remove-example</c> when the project took the sample out by hand and its options
    /// cannot be generated without it: <c>ek update</c> then leaves out the sample's files.
    /// </summary>
    public bool ExampleRemoved { get; init; }

    public const string ExampleRemovedProperty = "exampleRemoved";

    private static readonly string[] KnownProperties = ["$schema", "specVersion", "template", "package", "version", "name", "preset", "options", ExampleRemovedProperty];

    public static ProjectSpec Read(string path)
    {
        try
        {
            return Parse(File.ReadAllText(path));
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException or InvalidOperationException or IOException)
        {
            throw new SpecException($"{path}: {exception.Message}");
        }
    }

    public static ProjectSpec Parse(string json)
    {
        var node = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
            as JsonObject ?? throw new InvalidDataException("A spec must be a JSON object.");
        foreach (var unknown in node.Select(pair => pair.Key).Where(key => !KnownProperties.Contains(key)))
        {
            throw new InvalidDataException($"Unknown property '{unknown}'.");
        }

        var specVersion = node["specVersion"]?.GetValue<int>();
        if (specVersion > CurrentVersion)
        {
            throw new InvalidDataException($"specVersion {specVersion} is newer than this tool understands ({CurrentVersion}). Update ek.");
        }

        return new ProjectSpec
        {
            SpecVersion = specVersion,
            Template = node["template"]?.GetValue<string>(),
            Package = node["package"]?.GetValue<string>(),
            Version = node["version"]?.GetValue<string>(),
            Name = node["name"]?.GetValue<string>(),
            Preset = node["preset"]?.GetValue<string>(),
            ExampleRemoved = node[ExampleRemovedProperty]?.GetValue<bool>() ?? false,
            Options = node["options"] is JsonObject options
                ? options.ToDictionary(pair => pair.Key, pair => Catalog.Value(pair.Value ?? throw new InvalidDataException($"Option '{pair.Key}' is null.")))
                : new Dictionary<string, string>(),
        };
    }

    /// <summary>
    /// template-origin.json with <see cref="ExampleRemoved"/> set (true) or taken out (false), the
    /// rest as it was. The template writes the file without it, so an update compares and merges the
    /// file without it, then sets it again.
    /// </summary>
    public static byte[] WithExampleRemoved(byte[] json, bool removed)
    {
        var text = System.Text.Encoding.UTF8.GetString(json);
        var node = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
            ?? throw new InvalidDataException("A spec must be a JSON object.");
        var has = node.ContainsKey(ExampleRemovedProperty);
        if (has == removed && (!removed || node[ExampleRemovedProperty]?.GetValue<bool>() == true))
        {
            return json;
        }

        node.Remove(ExampleRemovedProperty);
        if (removed)
        {
            // Next to the options it is about, in the order the file has its properties.
            var copy = new JsonObject();
            foreach (var (key, value) in node.ToList())
            {
                node.Remove(key);
                if (key == "options")
                {
                    copy[ExampleRemovedProperty] = true;
                }

                copy[key] = value;
            }

            if (!copy.ContainsKey(ExampleRemovedProperty))
            {
                copy[ExampleRemovedProperty] = true;
            }

            node = copy;
        }

        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var written = node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).Replace("\n", newline, StringComparison.Ordinal) + newline;
        return System.Text.Encoding.UTF8.GetBytes(written);
    }

    /// <summary>Writes a resolved spec in the same shape as template-origin.json.</summary>
    public static string Write(Catalog catalog, ResolvedSpec spec, string version)
    {
        var options = new JsonObject();
        foreach (var option in catalog.Options)
        {
            var value = spec.Options[option.Name];
            options[option.Name] = option.IsBool ? JsonValue.Create(value == "true") : JsonValue.Create(value);
        }

        var node = new JsonObject
        {
            ["specVersion"] = CurrentVersion,
            ["template"] = catalog.Template.Identity,
            ["package"] = catalog.Template.Package,
            ["version"] = version,
            ["name"] = spec.Name,
            ["options"] = options,
        };
        return node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }
}

public sealed class SpecException(string message) : Exception(message);
