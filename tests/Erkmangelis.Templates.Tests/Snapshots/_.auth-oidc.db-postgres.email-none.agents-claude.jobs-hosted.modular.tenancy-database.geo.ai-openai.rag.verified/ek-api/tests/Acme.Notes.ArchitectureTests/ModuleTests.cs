using System.Reflection;
using System.Runtime.CompilerServices;

namespace Acme.Notes.ArchitectureTests;

/// <summary>
/// The modular monolith's boundaries: a module uses the shared kernel and other modules' contracts,
/// never another module's insides or the host, and only the host and the tests see its internal types.
/// </summary>
public sealed class ModuleTests
{
    public static TheoryData<string> Modules => [.. ProjectReferences.LoadAll("Modules.").Select(ProjectReferences.Name).Where(name => !name.EndsWith(".Contracts", StringComparison.Ordinal))];

    /// <summary>The assemblies allowed to see inside a module.</summary>
    private static readonly string[] _friends = ["~.Api", "~.Worker", "~.Api.UnitTests", "~.Api.IntegrationTests"];

    [Fact]
    public void The_shared_kernel_uses_nothing_but_dotnet()
    {
        var rule = new Rule("The shared kernel is used by every module, so it must not know any of them, the host or a framework.")
        {
            OnlyAllowed = [],
        };

        var violations = rule.Violations(ProjectReferences.Of(ProjectReferences.Load("SharedKernel")));

        Assert.True(violations.Count == 0, $"~.SharedKernel uses {string.Join(", ", violations)}. {rule.Because}");
    }

    [Fact]
    public void There_is_at_least_one_module() => Assert.NotEmpty(Modules);

    [Fact]
    public void A_module_contract_uses_nothing_but_dotnet()
    {
        var rule = new Rule("Whoever references a contract must not get the module's insides, or anything else, with it.")
        {
            OnlyAllowed = [],
        };

        var violations = ProjectReferences.LoadAll("Modules.")
            .Where(assembly => ProjectReferences.Name(assembly).EndsWith(".Contracts", StringComparison.Ordinal))
            .SelectMany(contract => rule.Violations(ProjectReferences.Of(contract)).Select(violation => $"{ProjectReferences.Name(contract)} uses {violation}"))
            .ToList();

        Assert.True(violations.Count == 0, $"{string.Join("; ", violations)}. {rule.Because}");
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public void A_module_uses_no_other_module_and_not_the_host(string module)
    {
        var references = ProjectReferences.Of(ProjectReferences.Load(module[2..]));
        var otherModules = references.Where(reference => reference.StartsWith("~.Modules.", StringComparison.Ordinal)
            && !reference.EndsWith(".Contracts", StringComparison.Ordinal)
            && reference != module);
        var rule = new Rule("Modules talk through each other's contracts, and the host serves them over HTTP, so a module never needs either.")
        {
            Forbidden = ["~.Api", "~.Worker", "Microsoft.AspNetCore"],
        };

        var violations = rule.Violations(references).Concat(otherModules).Distinct().ToList();

        Assert.True(violations.Count == 0, $"{module} uses {string.Join(", ", violations)}. {rule.Because}");
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public void Only_the_host_and_the_tests_see_inside_a_module(string module)
    {
        var friends = ProjectReferences.Load(module[2..]).GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(attribute => ProjectReferences.Shorten(attribute.AssemblyName))
            .Where(friend => !_friends.Contains(friend))
            .ToList();

        Assert.True(friends.Count == 0, $"{module} shows its internal types to {string.Join(", ", friends)}. Give another module a contract instead.");
    }
}
