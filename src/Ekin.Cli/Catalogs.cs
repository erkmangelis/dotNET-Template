using System.Text.Json.Nodes;

namespace Ekin.Cli;

/// <summary>
/// Every template the tool knows, read from catalog/templates.json. Each template has its own
/// catalog (options, rules, presets); the first one listed is the default, so commands that name
/// no template keep working on <c>ek-api</c> as they did before there were several.
/// </summary>
public sealed class Catalogs
{
    public required IReadOnlyList<TemplateEntry> Templates { get; init; }

    public Catalog Default => Templates[0].Catalog;

    public static Catalogs Embedded { get; } = Load(name => ReadResource($"catalog/{name}"));

    /// <summary>
    /// The template a name means: its short name (<c>ek-session</c>), its alias (<c>session</c>), its
    /// identity (<c>Ekin.Templates.Session</c>) or an identity it had before a rename.
    /// </summary>
    public Catalog? Find(string name) =>
        Templates.FirstOrDefault(entry => entry.Alias == name || entry.Catalog.IsTemplate(name))?.Catalog;

    /// <summary>Like <see cref="Find"/>, but an unknown name is a usage error that lists the templates.</summary>
    public Catalog Get(string name) =>
        Find(name) ?? throw new UsageException(
            $"Unknown template '{name}'. Templates: {string.Join(", ", Templates.Select(entry => entry.Catalog.Template.ShortName))}.");

    public TemplateEntry EntryFor(Catalog catalog) => Templates.Single(entry => ReferenceEquals(entry.Catalog, catalog));

    /// <summary>Reads the list, then each template's catalog files, through <paramref name="read"/> (a path under catalog/).</summary>
    public static Catalogs Load(Func<string, string> read)
    {
        var list = JsonNode.Parse(read("templates.json"))!["templates"]!.AsArray();
        var templates = list.Select(node => node!.AsObject()).Select(node => new TemplateEntry(
            Text(node, "alias"),
            Text(node, "summary"),
            Text(node, "schema"),
            Catalog.Load(read(Text(node, "modules")), read(Text(node, "presets"))))).ToList();
        if (templates.Count == 0)
        {
            throw new InvalidDataException("catalog/templates.json lists no templates.");
        }

        foreach (var entry in templates.Where(entry => entry.Catalog.Template.ShortName != "ek-" + entry.Alias))
        {
            throw new InvalidDataException($"Template {entry.Catalog.Template.ShortName} should have the alias '{entry.Catalog.Template.ShortName[3..]}'.");
        }

        return new Catalogs { Templates = templates };
    }

    private static string Text(JsonObject node, string property) =>
        node[property]?.GetValue<string>() ?? throw new InvalidDataException($"catalog/templates.json is missing '{property}'.");

    private static string ReadResource(string name)
    {
        using var stream = typeof(Catalogs).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The {name} resource is missing from the tool.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

/// <summary>One template: a short alias for the command line, a one-line summary, where its spec schema is checked in, and its catalog.</summary>
public sealed record TemplateEntry(string Alias, string Summary, string SchemaPath, Catalog Catalog);
