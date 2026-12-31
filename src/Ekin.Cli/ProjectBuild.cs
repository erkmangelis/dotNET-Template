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
    /// Restores the project's local tools and adds an EF Core migration to a kept migrations folder,
    /// as docs/database.md tells people to. Used by <c>ek remove-example</c> and <c>ek update --set</c>.
    /// </summary>
    public static async Task<BuildOutcome> AddMigrationAsync(string root, KeptMigrations kept, CancellationToken cancellationToken)
    {
        var restore = await RunDotnetAsync(root, ["tool", "restore"], cancellationToken);
        if (!restore.Succeeded)
        {
            return restore;
        }

        return await RunDotnetAsync(root,
            ["ef", "migrations", "add", kept.Name, "--project", kept.Project, "--context", kept.Context, "--output-dir", kept.OutputDirectory, "--no-build"],
            cancellationToken);
    }

    /// <summary>
    /// Whether the context's model differs from its last migration (true), not (false), or whether
    /// that could not be told (null: then a migration is added and EF Core says what it found).
    /// </summary>
    public static async Task<bool?> HasPendingModelChangesAsync(string root, KeptMigrations kept, CancellationToken cancellationToken)
    {
        var restore = await RunDotnetAsync(root, ["tool", "restore"], cancellationToken);
        if (!restore.Succeeded)
        {
            return null;
        }

        var start = new ProcessStartInfo("dotnet", ["ef", "migrations", "has-pending-model-changes", "--project", kept.Project, "--context", kept.Context, "--no-build"])
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(start) ?? throw new SpecException("Could not start dotnet ef.");
        var output = await process.StandardOutput.ReadToEndAsync(cancellationToken) + await process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode == 0)
        {
            return false;
        }

        return output.Contains("Changes have been made to the model", StringComparison.Ordinal) ? true : null;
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

    /// <summary>
    /// Builds a copy of the project in which every file with conflict markers has the "your project"
    /// side of each conflict. Errors name the project's paths. bin, obj, .git and node_modules are
    /// not copied: the build restores and compiles from scratch, but never touches the project.
    /// </summary>
    public static async Task<BuildOutcome> RunWithOurSideAsync(string root, IEnumerable<FileChange> changes, CancellationToken cancellationToken)
    {
        var copy = Directory.CreateTempSubdirectory("ek-build-").FullName;
        try
        {
            CopyProject(root, copy);
            foreach (var change in changes.Where(change => change.Kind == ChangeKind.Conflict && change.Content is not null))
            {
                var text = System.Text.Encoding.UTF8.GetString(change.Content!);
                File.WriteAllText(Path.Combine(copy, change.Path), OurSide(text), new System.Text.UTF8Encoding(text.Length > 0 && text[0] == '\uFEFF'));
            }

            return await RunAsync(copy, cancellationToken);
        }
        finally
        {
            Directory.Delete(copy, recursive: true);
        }
    }

    /// <summary>The text with the "your project" side of every conflict kept and the markers gone.</summary>
    public static string OurSide(string text) =>
        string.Join('\n', MergeCheck.Resolve(text.TrimStart('\uFEFF').Split('\n'), keepOurs: true));

    private static void CopyProject(string from, string to)
    {
        foreach (var directory in Directory.EnumerateDirectories(from))
        {
            if (Path.GetFileName(directory) is not ("bin" or "obj" or ".git" or "node_modules"))
            {
                CopyProject(directory, Directory.CreateDirectory(Path.Combine(to, Path.GetFileName(directory))).FullName);
            }
        }

        foreach (var file in Directory.EnumerateFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }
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
