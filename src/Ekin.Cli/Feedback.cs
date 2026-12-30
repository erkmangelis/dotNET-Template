using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Ekin.Cli;

/// <summary>What <c>ek feedback</c> puts into the form. Every value is shown before the browser opens.</summary>
public sealed record FeedbackReport(string Form, IReadOnlyList<KeyValuePair<string, string>> Fields);

/// <summary>
/// <c>ek feedback</c>: opens one of the repository's GitHub issue forms with the facts a report needs
/// already filled in (Ekin, .NET, the operating system, the template and its options). Nothing is
/// sent from here: the person reads the form, adds what happened and submits it on GitHub. Error
/// text is never included, because it can hold private code and paths; the form asks for it.
/// </summary>
public static class Feedback
{
    public const string Repository = "https://github.com/erkmangelis/dotNET-Template";
    public const string BugForm = "bug-report.yml";
    public const string SuggestionForm = "suggestion.yml";

    /// <summary>GitHub refuses longer links; options are what can make it long, so they are cut first.</summary>
    private const int MaxUrlLength = 8000;

    /// <summary>The one line printed when ek fails or an update leaves a project that does not build.</summary>
    public const string Hint = "Think this is Ekin's fault? Run 'ek feedback' to open a bug report with your versions filled in (nothing is sent until you submit it).";

    public static FeedbackReport Build(bool suggestion, string? projectDirectory, string? dotnetVersion)
    {
        var fields = new List<KeyValuePair<string, string>> { new("ek-version", TemplatePackages.ToolVersion) };
        if (suggestion)
        {
            return new FeedbackReport(SuggestionForm, fields);
        }

        if (dotnetVersion is not null)
        {
            fields.Add(new("dotnet-version", dotnetVersion));
        }

        fields.Add(new("os", $"{RuntimeInformation.OSDescription.Trim()} ({RuntimeInformation.OSArchitecture})"));
        if (projectDirectory is not null && Origin(projectDirectory) is { } origin)
        {
            if (Catalogs.Embedded.Templates.FirstOrDefault(entry => origin.Template is not null && entry.Catalog.IsTemplate(origin.Template)) is { } template)
            {
                fields.Add(new("ek-template", template.Catalog.Template.ShortName));
            }

            // The project's own name is left out: it is the one thing in the file that may be private.
            var options = string.Join(' ', origin.Options.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"--{pair.Key} {pair.Value}"));
            fields.Add(new("options", $"# from template-origin.json, made with {origin.Version ?? "an unknown version"}\nek new <name> {options}"));
        }

        return new FeedbackReport(BugForm, fields);
    }

    public static string Url(FeedbackReport report)
    {
        var url = UrlOf(report.Form, report.Fields);
        return url.Length <= MaxUrlLength ? url : UrlOf(report.Form, [.. report.Fields.Where(field => field.Key != "options")]);
    }

    private static string UrlOf(string form, IEnumerable<KeyValuePair<string, string>> fields)
    {
        var url = new StringBuilder($"{Repository}/issues/new?template={form}");
        foreach (var (key, value) in fields)
        {
            url.Append('&').Append(key).Append('=').Append(Uri.EscapeDataString(value));
        }

        return url.ToString();
    }

    /// <summary>The project's template-origin.json, read from the folder or any folder above it; null outside a project.</summary>
    public static ProjectSpec? Origin(string directory)
    {
        for (var folder = new DirectoryInfo(Path.GetFullPath(directory)); folder is not null; folder = folder.Parent)
        {
            var path = Path.Combine(folder.FullName, ProjectUpdater.OriginFile);
            if (File.Exists(path))
            {
                try
                {
                    return ProjectSpec.Read(path);
                }
                catch (SpecException)
                {
                    return null;
                }
            }
        }

        return null;
    }

    /// <summary><c>dotnet --version</c>, or null when dotnet is missing or does not answer within a few seconds.</summary>
    public static async Task<string?> DotnetVersionAsync(CancellationToken cancellationToken)
    {
        try
        {
            var start = new ProcessStartInfo("dotnet", ["--version"]) { RedirectStandardOutput = true, RedirectStandardError = true };
            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0 && output.Trim() is { Length: > 0 } version ? version : null;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Opens the link in the default browser. False when there is none to open (a server, a container).</summary>
    public static bool TryOpen(string url)
    {
        try
        {
            var start = OperatingSystem.IsWindows() ? new ProcessStartInfo(url) { UseShellExecute = true }
                : OperatingSystem.IsMacOS() ? new ProcessStartInfo("open", [url])
                : new ProcessStartInfo("xdg-open", [url]) { RedirectStandardOutput = true, RedirectStandardError = true };
            using var process = Process.Start(start);
            return process is not null;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
