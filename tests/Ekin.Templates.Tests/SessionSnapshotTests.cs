using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.TemplateEngine.Authoring.TemplateVerifier;

namespace Ekin.Templates.Tests;

/// <summary>
/// Pins every file ek-session generates, for each <c>--agents</c> choice and for the game and collab
/// presets (which between them turn every other option on), so any change to the output shows up as
/// a snapshot diff in review.
/// </summary>
public sealed partial class SessionSnapshotTests
{
    [Theory]
    [InlineData("agents-none", "--agents", "none")]
    [InlineData("agents-shared", "--agents", "shared")]
    [InlineData("agents-claude", "--agents", "claude")]
    [InlineData("agents-copilot", "--agents", "copilot")]
    [InlineData("agents-all", "--agents", "all")]
    [InlineData("example-none", "--example", "none")]
    [InlineData("web", "--web", "true")]
    [InlineData("preset-game", "--transport", "udp", "--codec", "messagepack", "--auth", "token")]
    [InlineData("preset-collab", "--auth", "token", "--db", "postgres", "--presence", "redis", "--aspire", "true")]
    public async Task Generated_files_match_the_snapshot(string scenario, params string[] arguments)
    {
        var options = new TemplateVerifierOptions(templateName: "ek-session")
        {
            TemplatePath = RepositoryPaths.SessionTemplate,
            TemplateSpecificArgs = ["-n", "Acme.Live", .. arguments],
            SnapshotsDirectory = RepositoryPaths.Snapshots,
            ScenarioName = $"session.{scenario}",
            DoNotAppendTemplateArgsToScenarioName = true,
            DoNotPrependCallerMethodNameToScenarioName = true,
            DoNotPrependTemplateNameToScenarioName = true,
            DisableDiffTool = true,
            VerifyCommandOutput = false,
            // Package versions change with every update; the acceptance test covers them.
            VerificationExcludePatterns = ["**/Directory.Packages.props", "**/package-lock.json"],
        }.WithCustomScrubbers(ScrubbersDefinition.Empty.AddScrubber(ScrubGuids));

        await new VerificationEngine(NullLogger.Instance).Execute(Options.Create(options));
    }

    private static void ScrubGuids(System.Text.StringBuilder content)
    {
        var scrubbed = GuidPattern().Replace(content.ToString(), "00000000-0000-0000-0000-000000000000");
        content.Clear().Append(scrubbed);
    }

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex GuidPattern();
}
