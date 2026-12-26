using System.Text.Json;

namespace Ekin.Cli.Tests;

/// <summary>The catalog must describe the template's real symbols, and nothing else.</summary>
public sealed class CatalogTests
{
    private static readonly Catalog Catalog = Cli.Catalog.Embedded;

    public static TheoryData<string> Templates => [.. Catalogs.Embedded.Templates.Select(entry => entry.Catalog.Template.ShortName)];

    [Fact]
    public void Every_template_folder_has_a_catalog()
    {
        var folders = Directory.GetDirectories(Path.Combine(Repository.Root, "templates")).Select(Path.GetFileName).Order();

        Assert.Equal(folders, Catalogs.Embedded.Templates.Select(entry => entry.Catalog.Template.ShortName).Order());
        Assert.Same(Catalog, Catalogs.Embedded.Default);
    }

    [Theory]
    [MemberData(nameof(Templates))]
    public void Every_template_parameter_is_a_catalog_option_with_the_same_values_and_default(string shortName)
    {
        var catalog = Catalogs.Embedded.Get(shortName);
        using var template = JsonDocument.Parse(File.ReadAllText(Path.Combine(Repository.TemplateFolder(shortName), ".template.config", "template.json")));
        var parameters = template.RootElement.GetProperty("symbols").EnumerateObject()
            .Where(symbol => symbol.Value.GetProperty("type").GetString() == "parameter")
            .ToList();

        Assert.Equal(parameters.Select(symbol => symbol.Name), catalog.Options.Select(option => option.Name));
        foreach (var symbol in parameters)
        {
            var option = catalog.FindOption(symbol.Name)!;
            Assert.Equal(symbol.Value.GetProperty("datatype").GetString(), option.Type);
            Assert.Equal(symbol.Value.GetProperty("defaultValue").GetString(), option.Default);
            Assert.Equal(symbol.Value.GetProperty("description").GetString(), option.Description);
            if (!option.IsBool)
            {
                var choices = symbol.Value.GetProperty("choices").EnumerateArray()
                    .Select(choice => new Choice(choice.GetProperty("choice").GetString()!, choice.GetProperty("description").GetString()!));
                Assert.Equal(choices, option.Choices);
            }
        }

        Assert.Equal(template.RootElement.GetProperty("identity").GetString(), catalog.Template.Identity);
        Assert.Equal(template.RootElement.GetProperty("shortName").GetString(), catalog.Template.ShortName);
    }

    [Theory]
    [MemberData(nameof(Templates))]
    public void Template_origin_records_every_option(string shortName)
    {
        var catalog = Catalogs.Embedded.Get(shortName);
        var origin = ProjectSpec.Read(Path.Combine(Repository.TemplateFolder(shortName), "template-origin.json"));

        Assert.Equal(ProjectSpec.CurrentVersion, origin.SpecVersion);
        Assert.Equal(catalog.Options.Select(option => option.Name), origin.Options.Keys);
        Assert.Equal(catalog.Template.Identity, origin.Template);
        Assert.Equal(catalog.Template.Package, origin.Package);
    }

    [Theory]
    [MemberData(nameof(Templates))]
    public void The_checked_in_schema_is_the_one_the_catalog_generates(string shortName)
    {
        var entry = Catalogs.Embedded.EntryFor(Catalogs.Embedded.Get(shortName));
        var checkedIn = File.ReadAllText(Path.Combine(Repository.Root, entry.SchemaPath)).ReplaceLineEndings("\n");

        // After a catalog change: dotnet run --project src/Ekin.Cli -- schema -t <template> > <schema path in catalog/templates.json>
        Assert.Equal(SpecSchema.Generate(entry.Catalog), checkedIn);
    }

    [Theory]
    [MemberData(nameof(Templates))]
    public void Every_template_generates_the_tool_version(string shortName)
    {
        using var template = JsonDocument.Parse(File.ReadAllText(Path.Combine(Repository.TemplateFolder(shortName), ".template.config", "template.json")));

        Assert.Equal(
            TemplatePackages.ToolVersion,
            template.RootElement.GetProperty("symbols").GetProperty("TemplateVersion").GetProperty("parameters").GetProperty("value").GetString());
    }

    [Theory]
    [InlineData("session", "ek-session")]
    [InlineData("ek-session", "ek-session")]
    [InlineData("Ekin.Templates.Session", "ek-session")]
    [InlineData("api", "ek-api")]
    [InlineData("Erkmangelis.Templates.Api", "ek-api")]
    public void A_template_is_found_by_alias_short_name_or_identity(string name, string shortName)
    {
        Assert.Equal(shortName, Catalogs.Embedded.Find(name)!.Template.ShortName);
    }

    [Fact]
    public void An_unknown_template_is_a_usage_error_that_lists_the_templates()
    {
        var error = Assert.Throws<UsageException>(() => Catalogs.Embedded.Get("ek-mobile"));

        Assert.Contains("ek-api, ek-session", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_tool_and_the_template_package_have_the_same_version()
    {
        var package = System.Xml.Linq.XDocument.Load(Path.Combine(Repository.Root, "Ekin.Templates.csproj"))
            .Descendants("Version").Single().Value;

        Assert.Equal(package, TemplatePackages.ToolVersion);
    }

    [Theory]
    [MemberData(nameof(Templates))]
    public void Every_preset_is_supported_as_it_is(string shortName)
    {
        var catalog = Catalogs.Embedded.Get(shortName);
        foreach (var preset in catalog.Presets)
        {
            var result = SpecResolver.Resolve(catalog, "Acme.Notes", null, preset.Options);

            Assert.True(result.Succeeded, $"{preset.Name}: {string.Join("; ", result.Errors)}");
            Assert.Empty(result.Spec!.Implied);
            Assert.Equal(catalog.Options.Select(option => option.Name).Order(), preset.Options.Keys.Order());
        }
    }

    [Fact]
    public void Preset_names_and_aliases_are_unique()
    {
        var names = Catalog.Presets.SelectMany(preset => preset.Aliases.Prepend(preset.Name)).ToList();

        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.Equal("api-worker", Catalog.FindPreset("ek-worker")!.Name);
    }

    [Fact]
    public void A_rule_naming_an_unknown_option_value_is_rejected_on_load()
    {
        var modules = File.ReadAllText(Path.Combine(Repository.Catalog, "modules.json")).Replace("\"fallback\": {\n        \"db\": \"postgres\"", "\"fallback\": {\n        \"db\": \"mysql\"");
        var presets = File.ReadAllText(Path.Combine(Repository.Catalog, "presets.json"));

        var error = Assert.Throws<InvalidDataException>(() => Cli.Catalog.Load(modules, presets));
        Assert.Contains("mysql", error.Message);
    }
}
