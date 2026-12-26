using System.Reflection;

namespace Ekin.Cli.Tests;

internal static class Repository
{
    public static string Root { get; } = FindRoot();

    public static string Template => TemplateFolder("ek-api");

    /// <summary>A template's source folder, by short name: templates/ek-api, templates/ek-session.</summary>
    public static string TemplateFolder(string shortName) => Path.Combine(Root, "templates", shortName);

    public static string Catalog => Path.Combine(Root, "catalog");

    /// <summary>The built tool, next to the template package it carries.</summary>
    public static string Tool
    {
        get
        {
            var configuration = typeof(Repository).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
            return Path.Combine(Root, "src", "Ekin.Cli", "bin", configuration, "net10.0", "Ekin.Cli.dll");
        }
    }

    public static string BundledPackage => Directory.GetFiles(Path.Combine(Path.GetDirectoryName(Tool)!, "template-package"), "*.nupkg").Single();

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Ekin.Templates.csproj")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Run the tests from inside the template repository.");
    }
}
