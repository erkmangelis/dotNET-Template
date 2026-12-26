namespace Ekin.Templates.Tests;

internal static class RepositoryPaths
{
    public static string Root { get; } = FindRoot();

    public static string Template => Path.Combine(Root, "templates", "ek-api");

    public static string SessionTemplate => Path.Combine(Root, "templates", "ek-session");

    public static string Snapshots => Path.Combine(Root, "tests", "Ekin.Templates.Tests", "Snapshots");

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
