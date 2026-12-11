namespace Ekin.Cli.Tests;

/// <summary>
/// Up to 0.16.0 the template was published as Erkmangelis.Templates (identity Erkmangelis.Templates.Api).
/// Projects made then must still update, so the tool knows both names.
/// </summary>
public sealed class RenameTests
{
    private static readonly Catalog Catalog = Cli.Catalog.Embedded;

    [Theory]
    [InlineData("0.1.0", "Erkmangelis.Templates")]
    [InlineData("0.16.0", "Erkmangelis.Templates")]
    [InlineData("0.17.0", "Ekin.Templates")]
    [InlineData("1.0.0", "Ekin.Templates")]
    [InlineData("1.0.0-rc.1", "Ekin.Templates")]
    public void Each_version_has_the_package_name_it_was_published_under(string version, string package)
    {
        Assert.Equal(package, Catalog.Template.PackageFor(version));
    }

    [Theory]
    [InlineData("Erkmangelis.Templates.0.9.0.nupkg", "0.9.0")]
    [InlineData("Ekin.Templates.0.17.0.nupkg", "0.17.0")]
    [InlineData("ekin.templates.1.0.0.nupkg", "1.0.0")]
    public void Package_files_under_either_name_give_their_version(string file, string version)
    {
        var packages = new TemplatePackages(Catalog, [], TextWriter.Null);
        Assert.Equal(version, packages.VersionOf(Path.Combine("somewhere", file)));
    }

    [Fact]
    public void Other_packages_are_refused()
    {
        var packages = new TemplatePackages(Catalog, [], TextWriter.Null);
        Assert.Throws<SpecException>(() => packages.VersionOf("Something.Else.1.0.0.nupkg"));
    }

    [Fact]
    public void Projects_made_under_the_old_identity_are_this_template()
    {
        Assert.True(Catalog.IsTemplate("Erkmangelis.Templates.Api"));
        Assert.True(Catalog.IsTemplate("Ekin.Templates.Api"));
        Assert.False(Catalog.IsTemplate("Someone.Templates.Api"));
    }

    [Fact]
    public void Old_versions_download_from_GitHub_and_new_ones_try_nuget_org_first()
    {
        var packages = new TemplatePackages(Catalog, [], TextWriter.Null);

        Assert.Equal(
            ["https://github.com/erkmangelis/dotNET-Template/releases/download/v0.16.0/Erkmangelis.Templates.0.16.0.nupkg"],
            packages.DownloadUrls("0.16.0"));
        Assert.Equal(
            [
                "https://api.nuget.org/v3-flatcontainer/ekin.templates/1.0.0/ekin.templates.1.0.0.nupkg",
                "https://github.com/erkmangelis/dotNET-Template/releases/download/v1.0.0/Ekin.Templates.1.0.0.nupkg",
            ],
            packages.DownloadUrls("1.0.0"));
        Assert.Equal("Erkmangelis.Templates.0.16.0.nupkg", packages.FileName("0.16.0"));
    }
}
