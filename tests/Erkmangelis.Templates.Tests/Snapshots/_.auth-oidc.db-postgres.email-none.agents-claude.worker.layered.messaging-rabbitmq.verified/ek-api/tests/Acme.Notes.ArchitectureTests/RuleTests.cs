namespace Acme.Notes.ArchitectureTests;

/// <summary>Each kind of rule catches a deliberate violation, so a passing architecture test means something.</summary>
public sealed class RuleTests
{
    [Fact]
    public void An_allow_list_reports_what_it_does_not_name()
    {
        var rule = new Rule("test") { OnlyAllowed = ["~.Domain"] };

        Assert.Empty(rule.Violations(["System.Runtime", "~.Domain"]));
        Assert.Equal(["~.Infrastructure", "Microsoft.EntityFrameworkCore"], rule.Violations(["System.Runtime", "~.Infrastructure", "Microsoft.EntityFrameworkCore"]));
    }

    [Fact]
    public void A_deny_list_reports_what_it_names()
    {
        var rule = new Rule("test") { Forbidden = ["~.Api", "Microsoft.AspNetCore"] };

        Assert.Empty(rule.Violations(["System.Runtime", "Microsoft.EntityFrameworkCore", "~.Application"]));
        Assert.Equal(["~.Api", "Microsoft.AspNetCore.Http.Abstractions"], rule.Violations(["~.Api", "Microsoft.AspNetCore.Http.Abstractions", "~.ApiClient.Contracts"]));
    }

    [Fact]
    public void A_prefix_matches_whole_name_parts_only()
    {
        var rule = new Rule("test") { Forbidden = ["~.Api"] };

        Assert.Empty(rule.Violations(["~.ApiClient"]));
    }
}
