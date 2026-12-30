using System.IO.Compression;

namespace Ekin.Cli.Tests;

public sealed class ProjectBuildTests
{
    [Fact]
    public void Build_errors_are_listed_once_relative_to_the_project_without_the_project_suffix()
    {
        var root = Path.Combine(Path.GetTempPath(), "app");
        var output = $"""
            {root}/src/App/Rooms/IRoomGame.cs(40,20): error CS0101: The namespace 'App.Rooms' already contains a definition for 'IRoomGate' [{root}/src/App/App.csproj]
            {root}/src/App/Rooms/IRoomGame.cs(40,20): error CS0101: The namespace 'App.Rooms' already contains a definition for 'IRoomGate' [{root}/src/App/App.csproj]
            {root}/src/App/Program.cs(3,1): warning CS8019: Unnecessary using directive. [{root}/src/App/App.csproj]
            MSBUILD : error MSB1011: Specify which project or solution file to use.
            Build FAILED.
            """;

        var errors = ProjectBuild.ErrorsIn(output, root);

        Assert.Equal(
            [
                "src/App/Rooms/IRoomGame.cs(40,20): error CS0101: The namespace 'App.Rooms' already contains a definition for 'IRoomGate'",
                "MSBUILD : error MSB1011: Specify which project or solution file to use.",
            ],
            errors);
    }

    [Fact]
    public void A_package_lists_the_options_its_template_takes()
    {
        var package = Path.Combine(Directory.CreateTempSubdirectory("ek-package-").FullName, "Ekin.Templates.1.0.0.nupkg");
        using (var zip = ZipFile.Open(package, ZipArchiveMode.Create))
        {
            Write(zip, "content/templates/ek-api/.template.config/template.json", """
                {
                  // Comments are allowed in template.json.
                  "shortName": "ek-api",
                  "symbols": {
                    "auth": { "type": "parameter", "datatype": "choice" },
                    "db": { "type": "parameter", "datatype": "choice" },
                    "UseAuth": { "type": "computed", "value": "(auth != \"none\")" },
                  }
                }
                """);
            Write(zip, "content/templates/ek-session/.template.config/template.json", """
                { "shortName": ["ek-session"], "symbols": { "transport": { "type": "parameter" } } }
                """);
        }

        Assert.Equal(["auth", "db"], DotnetNew.ParametersOf(package, "ek-api")!.Order(StringComparer.Ordinal));
        Assert.Equal(["transport"], DotnetNew.ParametersOf(package, "ek-session")!);
        Assert.Null(DotnetNew.ParametersOf(package, "ek-other"));
    }

    private static void Write(ZipArchive zip, string path, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(path).Open());
        writer.Write(text);
    }
}
