namespace Ekin.Cli.Tests;

/// <summary>
/// Runs <c>ek update --set</c> on projects the built tool generates, so the merge of two generations
/// is proven on real files: what turning an option on adds, that migrations are kept, and that a
/// refused change writes nothing.
/// </summary>
public sealed class SetOptionGenerationTests
{
    [Fact]
    public async Task Turning_on_the_web_app_adds_it_and_records_it()
    {
        using var work = new TemporaryDirectory();
        var project = Path.Combine(work.Path, "shop");
        await GenerationTests.RunTool(work.Path, "new", "Acme.Shop", "--db", "sqlite", "--auth", "none", "-o", project, "-y");
        Assert.False(Directory.Exists(Path.Combine(project, "web")));

        var output = await GenerationTests.RunTool(project, "update", "--set", "web=true", "--allow-dirty", "--no-build");

        Assert.Contains("Changed web from false to true", output, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(project, "web", "package.json")));
        Assert.True(File.Exists(Path.Combine(project, "src", "Acme.Shop.Api", "Infrastructure", "WebApp.cs")));
        Assert.Equal("true", ProjectSpec.Read(Path.Combine(project, "template-origin.json")).Options["web"]);
        Assert.DoesNotContain("<<<<<<<", await File.ReadAllTextAsync(Path.Combine(project, "src", "Acme.Shop.Api", "Program.cs")));
    }

    [Fact]
    public async Task Turning_on_storage_keeps_the_migrations_and_names_the_new_one()
    {
        using var work = new TemporaryDirectory();
        var project = Path.Combine(work.Path, "shop");
        await GenerationTests.RunTool(work.Path, "new", "Acme.Shop", "--db", "sqlite", "--auth", "identity", "-o", project, "-y");
        var migrations = Path.Combine(project, "src", "Acme.Shop.Api", "Data", "Migrations");
        var before = Snapshot(migrations);

        var output = await GenerationTests.RunTool(project, "update", "--set", "storage=s3", "--allow-dirty", "--no-build");

        Assert.Equal(before, Snapshot(migrations));
        Assert.Contains("dotnet ef migrations add EnableStorage", output, StringComparison.Ordinal);
        Assert.True(Directory.Exists(Path.Combine(project, "src", "Acme.Shop.Api", "Features", "Files")));
    }

    [Fact]
    public async Task Changing_the_database_is_refused_and_writes_nothing()
    {
        using var work = new TemporaryDirectory();
        var project = Path.Combine(work.Path, "shop");
        await GenerationTests.RunTool(work.Path, "new", "Acme.Shop", "--db", "sqlite", "--auth", "none", "-o", project, "-y");
        var origin = await File.ReadAllTextAsync(Path.Combine(project, "template-origin.json"));

        var (exitCode, output) = await GenerationTests.RunToolRaw(project, "update", "--set", "db=postgres", "--allow-dirty", "--no-build");

        Assert.NotEqual(0, exitCode);
        Assert.Contains("Your data stays in the old database", output, StringComparison.Ordinal);
        Assert.Equal(origin, await File.ReadAllTextAsync(Path.Combine(project, "template-origin.json")));
    }

    private static Dictionary<string, string> Snapshot(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(folder, path), File.ReadAllText, StringComparer.Ordinal);
}
