namespace Ekin.Cli.Tests;

/// <summary>Which template a command is about: named, from a spec, from a project, or the default.</summary>
public sealed class TemplateChoiceTests
{
    [Theory]
    [InlineData("new", "Acme.Live", "--template", "session")]
    [InlineData("new", "Acme.Live", "-t", "ek-session")]
    [InlineData("list", "--template=session")]
    [InlineData("matrix", "-t", "session", "--github")]
    public void The_template_option_picks_the_template(params string[] args)
    {
        var (catalog, named) = CommandLine.PickTemplate(args, Catalogs.Embedded);

        Assert.Equal("ek-session", catalog.Template.ShortName);
        Assert.True(named);
    }

    [Fact]
    public void Without_a_template_the_default_is_ek_api()
    {
        var (catalog, named) = CommandLine.PickTemplate(["new", "Acme.Notes", "--auth", "identity"], Catalogs.Embedded);

        Assert.Equal("ek-api", catalog.Template.ShortName);
        Assert.False(named);
    }

    [Fact]
    public void A_spec_names_its_template()
    {
        using var work = new TemporaryDirectory();
        var spec = Path.Combine(work.Path, "spec.json");
        File.WriteAllText(spec, """{ "specVersion": 1, "template": "Ekin.Templates.Session", "name": "Acme.Live", "options": { "agents": "none" } }""");

        Assert.Equal("ek-session", CommandLine.PickTemplate(["new", "--spec", spec], Catalogs.Embedded).Catalog.Template.ShortName);
        Assert.Equal("ek-session", CommandLine.PickTemplate(["check", spec], Catalogs.Embedded).Catalog.Template.ShortName);
    }

    [Fact]
    public void A_project_is_updated_with_the_template_it_was_made_from()
    {
        using var work = new TemporaryDirectory();
        File.Copy(Path.Combine(Repository.TemplateFolder("ek-session"), "template-origin.json"), Path.Combine(work.Path, "template-origin.json"));

        Assert.Equal("ek-session", CommandLine.PickTemplate(["update", work.Path, "--dry-run"], Catalogs.Embedded).Catalog.Template.ShortName);
        Assert.Equal("ek-session", CommandLine.PickTemplate(["update", "--project", work.Path], Catalogs.Embedded).Catalog.Template.ShortName);
    }

    [Fact]
    public void Options_of_another_template_are_unknown()
    {
        var session = Catalogs.Embedded.Get("session");

        var error = Assert.Throws<UsageException>(() => CommandLine.Parse(["new", "Acme.Live", "-t", "session", "--jobs", "hangfire"], session));

        Assert.Contains("--jobs", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_value_of_every_session_option_gets_a_matrix_row()
    {
        var session = Catalogs.Embedded.Get("session");

        var rows = TestMatrix.Build(session);

        foreach (var option in session.Options.Where(option => option.Choices.Count > 0))
        {
            Assert.Subset(rows.Select(row => row.Options[option.Name]).ToHashSet(), option.Choices.Select(choice => choice.Value).ToHashSet());
        }
    }
}
