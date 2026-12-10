namespace Acme.Notes.ArchitectureTests;

/// <summary>
/// The layers' dependencies point inward: Api uses Infrastructure, Infrastructure uses Application,
/// Application uses Domain, and Domain uses nothing. A reference the other way fails these tests.
/// </summary>
public sealed class LayerTests
{
    public static TheoryData<string> Layers => ["Domain", "Application", "Infrastructure"];

    private static readonly Dictionary<string, Rule> _rules = new()
    {
        ["Domain"] = new Rule("The domain holds the business rules and depends on nothing but .NET itself.")
        {
            OnlyAllowed = [],
        },
        ["Application"] = new Rule("Use cases depend on the domain only; storage and HTTP stay behind ports such as INoteStore.")
        {
            OnlyAllowed = ["~.Domain"],
        },
        ["Infrastructure"] = new Rule("Adapters implement the application's ports and never call back into the host or HTTP.")
        {
            Forbidden = ["~.Api", "~.Worker", "Microsoft.AspNetCore"],
        },
    };

    [Theory]
    [MemberData(nameof(Layers))]
    public void A_layer_uses_only_the_layers_inside_it(string layer)
    {
        var assembly = ProjectReferences.Load(layer);
        var violations = _rules[layer].Violations(ProjectReferences.Of(assembly));

        Assert.True(violations.Count == 0, $"{ProjectReferences.Name(assembly)} uses {string.Join(", ", violations)}. {_rules[layer].Because}");
    }
}
