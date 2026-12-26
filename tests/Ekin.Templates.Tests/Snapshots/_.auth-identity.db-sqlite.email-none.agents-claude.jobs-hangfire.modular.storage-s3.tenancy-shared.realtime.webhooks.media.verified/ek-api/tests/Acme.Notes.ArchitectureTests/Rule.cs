namespace Acme.Notes.ArchitectureTests;

/// <summary>
/// One dependency rule: which assemblies a project may or must not use. Names are matched by prefix,
/// and the solution's own projects are written "~.Domain", "~.Api" and so on.
/// </summary>
/// <param name="Because">Why the rule exists, shown when it fails.</param>
internal sealed record Rule(string Because)
{
    /// <summary>The .NET base library, which every project may use.</summary>
    public static readonly string[] BaseLibrary = ["System", "netstandard", "mscorlib", "Microsoft.Win32"];

    /// <summary>When set, only these (and <see cref="BaseLibrary"/>) are allowed.</summary>
    public IReadOnlyList<string>? OnlyAllowed { get; init; }

    public IReadOnlyList<string> Forbidden { get; init; } = [];

    /// <summary>The references that break this rule; empty when it holds.</summary>
    public IReadOnlyList<string> Violations(IEnumerable<string> references) =>
        [.. references.Where(reference => Matches(reference, Forbidden)
            || (OnlyAllowed is not null && !Matches(reference, [.. BaseLibrary, .. OnlyAllowed])))];

    private static bool Matches(string reference, IEnumerable<string> prefixes) =>
        prefixes.Any(prefix => reference == prefix || reference.StartsWith(prefix + ".", StringComparison.Ordinal));
}
