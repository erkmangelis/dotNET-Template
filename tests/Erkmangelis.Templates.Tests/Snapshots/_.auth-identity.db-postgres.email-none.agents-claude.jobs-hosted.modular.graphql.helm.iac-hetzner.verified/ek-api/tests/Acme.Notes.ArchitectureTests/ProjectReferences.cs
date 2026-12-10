using System.Reflection;

namespace Acme.Notes.ArchitectureTests;

/// <summary>
/// The compiled projects of this solution and what each one references. An assembly lists only the
/// assemblies its code actually uses, so a reference that nothing uses is not a dependency and passes.
/// </summary>
internal static class ProjectReferences
{
    /// <summary>The solution's name, the prefix of every project: "Acme.Notes" for "Acme.Notes.Domain".</summary>
    public static readonly string Prefix = typeof(ProjectReferences).Assembly.GetName().Name![..^".ArchitectureTests".Length];

    public static Assembly Load(string project) => Assembly.Load($"{Prefix}.{project}");

    /// <summary>Every project assembly whose name starts with <paramref name="project"/>, such as each module.</summary>
    public static IEnumerable<Assembly> LoadAll(string project) =>
        Directory.EnumerateFiles(AppContext.BaseDirectory, $"{Prefix}.{project}*.dll")
            .Select(path => Assembly.Load(Path.GetFileNameWithoutExtension(path)))
            .OrderBy(assembly => assembly.GetName().Name, StringComparer.Ordinal);

    /// <summary>The names of the assemblies <paramref name="assembly"/> uses, with the solution's prefix shortened to "~".</summary>
    public static IReadOnlyList<string> Of(Assembly assembly) =>
        [.. assembly.GetReferencedAssemblies().Select(reference => Shorten(reference.Name!)).Order(StringComparer.Ordinal)];

    public static string Name(Assembly assembly) => Shorten(assembly.GetName().Name!);

    public static string Shorten(string name) => name.StartsWith(Prefix + ".", StringComparison.Ordinal) ? "~" + name[Prefix.Length..] : name;
}
