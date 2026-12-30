using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Ekin.Cli;

public sealed record BuildOutcome(bool Succeeded, IReadOnlyList<string> Errors);

/// <summary>
/// Builds the project after <c>ek update</c> merged it, so a merge that compiles no more (a type
/// declared twice, a call to something the template renamed) shows at once, whatever caused it.
/// The merge check names the cases it knows; the compiler catches the rest.
/// </summary>
public static partial class ProjectBuild
{
    /// <summary>How many compiler errors the summary lists; the rest are counted.</summary>
    public const int ShownErrors = 20;

    public static async Task<BuildOutcome> RunAsync(string root, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { "build", "-nologo", "-v", "quiet", "-clp:NoSummary" })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new SpecException("Could not start dotnet build.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        var text = await output + "\n" + await error;
        return new BuildOutcome(process.ExitCode == 0, ErrorsIn(text, root));
    }

    /// <summary>
    /// Restores the project's local tools and adds an EF Core migration for the app's own context,
    /// as docs/database.md tells people to. Used by <c>ek remove-example</c>.
    /// </summary>
    public static async Task<BuildOutcome> AddMigrationAsync(string root, string project, string name, CancellationToken cancellationToken)
    {
        var restore = await RunDotnetAsync(root, ["tool", "restore"], cancellationToken);
        if (!restore.Succeeded)
        {
            return restore;
        }

        return await RunDotnetAsync(root,
            ["ef", "migrations", "add", name, "--project", project, "--context", "AppDbContext", "--output-dir", "Data/Migrations"],
            cancellationToken);
    }

    private static async Task<BuildOutcome> RunDotnetAsync(string root, string[] arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("dotnet", arguments) { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
        using var process = Process.Start(start) ?? throw new SpecException($"Could not start dotnet {arguments[0]}.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        var text = await output + "\n" + await error;
        var errors = ErrorsIn(text, root);
        if (process.ExitCode != 0 && errors.Count == 0)
        {
            errors = [.. text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).TakeLast(ShownErrors)];
        }

        return new BuildOutcome(process.ExitCode == 0, errors);
    }

    /// <summary>The distinct error lines of a build's output, with paths relative to the project and no project suffix.</summary>
    public static IReadOnlyList<string> ErrorsIn(string output, string root)
    {
        var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return [.. output.Split('\n')
            .Select(line => line.Trim())
            .Where(line => ErrorLine().IsMatch(line))
            .Select(line => ProjectSuffix().Replace(line, ""))
            .Select(line => line.StartsWith(prefix, StringComparison.Ordinal) ? line[prefix.Length..] : line)
            .Distinct(StringComparer.Ordinal)];
    }

    [GeneratedRegex(@"(^|\s|:)error\s+[A-Z]+\d+\s*:")]
    private static partial Regex ErrorLine();

    [GeneratedRegex(@"\s*\[[^\]]+\.(cs|fs|vb)proj(::[^\]]*)?\]$")]
    private static partial Regex ProjectSuffix();
}
