using System.Text.RegularExpressions;

namespace Ekin.Cli.Tests;

/// <summary>
/// Every released version must have an update test in CI, so that `ek update` from it is known to
/// work. Releases come from CHANGELOG.md; the rows from the update jobs in .github/workflows/ci.yml.
/// </summary>
public sealed partial class UpdateCoverageTests
{
    private static readonly string Workflow = File.ReadAllText(Path.Combine(Repository.Root, ".github", "workflows", "ci.yml"));

    [Fact]
    public void Every_release_from_1_0_0_has_an_ek_api_update_row()
    {
        var missing = Released(from: new Version(1, 0, 0)).Except(Rows("update")).ToList();

        Assert.True(missing.Count == 0, $"Add an update row to ci.yml for: {string.Join(", ", missing)}");
    }

    [Fact]
    public void Every_release_with_ek_session_has_a_session_update_row()
    {
        var missing = Released(from: new Version(1, 2, 0)).Except(Rows("session-update")).ToList();

        Assert.True(missing.Count == 0, $"Add a session-update row to ci.yml for: {string.Join(", ", missing)}");
    }

    /// <summary>
    /// Released versions in CHANGELOG.md, from the given one on. The version being built has no tag
    /// yet, so nothing can update from it.
    /// </summary>
    private static List<string> Released(Version from)
    {
        var changelog = File.ReadAllText(Path.Combine(Repository.Root, "CHANGELOG.md"));
        var building = PackageVersion().Match(File.ReadAllText(Path.Combine(Repository.Root, "Ekin.Templates.csproj"))).Groups[1].Value;
        return ReleaseHeading().Matches(changelog)
            .Select(match => match.Groups[1].Value)
            .Where(version => new Version(version) >= from && version != building)
            .ToList();
    }

    /// <summary>The `from:` versions of one job's matrix rows.</summary>
    private static HashSet<string> Rows(string job)
    {
        var start = Workflow.IndexOf($"\n  {job}:\n", StringComparison.Ordinal);
        Assert.True(start >= 0, $"ci.yml has no {job} job");
        var end = NextJob().Match(Workflow, start + job.Length + 4);
        var body = Workflow[start..(end.Success ? end.Index : Workflow.Length)];
        return FromRow().Matches(body).Select(match => match.Groups[1].Value).ToHashSet();
    }

    [GeneratedRegex(@"^## \[(\d+\.\d+\.\d+)\] - \d{4}-\d{2}-\d{2}", RegexOptions.Multiline)]
    private static partial Regex ReleaseHeading();

    [GeneratedRegex(@"<Version>([^<]+)</Version>")]
    private static partial Regex PackageVersion();

    [GeneratedRegex(@"\n  [a-z-]+:\n")]
    private static partial Regex NextJob();

    [GeneratedRegex(@"- \{ from: (\d+\.\d+\.\d+),")]
    private static partial Regex FromRow();
}
