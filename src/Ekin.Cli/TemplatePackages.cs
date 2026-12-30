using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ekin.Cli;

/// <summary>
/// Finds template packages by path or version. The tool carries the package of its own version;
/// other versions come from <c>--source</c> folders, the cache in ~/.ek/packages, nuget.org, or the
/// project's GitHub releases. Versions published before the rename to Ekin carry their old
/// package name (Erkmangelis.Templates up to 0.16.0).
/// </summary>
public sealed partial class TemplatePackages(Catalog catalog, IReadOnlyList<string> sources, TextWriter log)
{
    public const string ReleaseUrl = "https://github.com/erkmangelis/dotNET-Template/releases/download/v{0}/{1}.{0}.nupkg";

    /// <summary>nuget.org's flat container; package IDs and versions are lower case there.</summary>
    public const string NuGetUrl = "https://api.nuget.org/v3-flatcontainer/{1}/{0}/{1}.{0}.nupkg";

    public static string ToolVersion { get; } = typeof(TemplatePackages).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion.Split('+')[0];

    public static string CacheDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ek", "packages");

    public string FileName(string version) => $"{catalog.Template.PackageFor(version)}.{version}.nupkg";

    /// <summary>The package's version, from a file name such as Ekin.Templates.0.17.0.nupkg or Erkmangelis.Templates.0.5.0.nupkg.</summary>
    public string VersionOf(string path)
    {
        foreach (var package in catalog.Template.AllPackages)
        {
            var match = Regex.Match(Path.GetFileName(path), $"^{Regex.Escape(package)}\\.(\\d+\\.\\d+\\.\\d+.*)\\.nupkg$", RegexOptions.IgnoreCase);
            if (match.Success)
            {
                return match.Groups[1].Value;
            }
        }

        throw new SpecException($"{path} is not a {string.Join(" or ", catalog.Template.AllPackages)} package.");
    }

    /// <summary>
    /// Where a version can be downloaded: nuget.org first for packages published under the current
    /// name, then the GitHub release, which has every version.
    /// </summary>
    public IEnumerable<string> DownloadUrls(string version)
    {
        var package = catalog.Template.PackageFor(version);
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        if (package == catalog.Template.Package)
        {
            yield return string.Format(culture, NuGetUrl, version.ToLowerInvariant(), package.ToLowerInvariant());
        }

        yield return string.Format(culture, ReleaseUrl, version, package);
    }

    public string? Bundled
    {
        get
        {
            var path = Path.Combine(AppContext.BaseDirectory, "template-package", FileName(ToolVersion));
            return File.Exists(path) ? path : null;
        }
    }

    /// <summary>A path to a .nupkg, or a version to look up.</summary>
    public async Task<string> FindAsync(string versionOrPath, CancellationToken cancellationToken)
    {
        if (versionOrPath.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase))
        {
            return File.Exists(versionOrPath) ? Path.GetFullPath(versionOrPath) : throw new SpecException($"Package {versionOrPath} does not exist.");
        }

        var version = versionOrPath;
        if (version == ToolVersion && Bundled is { } bundled)
        {
            return bundled;
        }

        foreach (var directory in sources.Append(CacheDirectory))
        {
            var candidate = Path.Combine(directory, FileName(version));
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        using var http = new HttpClient();
        HttpResponseMessage? response = null;
        foreach (var url in DownloadUrls(version))
        {
            log.WriteLine($"Downloading {url}");
            response?.Dispose();
            response = await http.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                break;
            }
        }

        using var _ = response;
        if (response is null || !response.IsSuccessStatusCode)
        {
            throw new SpecException(
                $"Template package {version} is not in {string.Join(", ", sources.Append(CacheDirectory))} and the download answered {(int?)response?.StatusCode}. " +
                $"Pass the .nupkg with --from/--to, or a folder holding {FileName(version)} with --source.");
        }

        Directory.CreateDirectory(CacheDirectory);
        var path = Path.Combine(CacheDirectory, FileName(version));
        await using (var file = File.Create(path + ".partial"))
        {
            await response.Content.CopyToAsync(file, cancellationToken);
        }

        File.Move(path + ".partial", path, overwrite: true);
        return path;
    }
}

/// <summary>
/// Runs <c>dotnet new</c> with one template package installed in a private template hive, so the
/// user's installed templates are neither used nor changed.
/// </summary>
public sealed class DotnetNew : IDisposable
{
    private readonly string _hive;
    private readonly string _shortName;

    private DotnetNew(string hive, string shortName)
    {
        _hive = hive;
        _shortName = shortName;
    }

    public static async Task<DotnetNew> InstallAsync(string package, string shortName, CancellationToken cancellationToken)
    {
        var hive = Directory.CreateTempSubdirectory("ek-hive-").FullName;
        var runner = new DotnetNew(hive, shortName);
        await Run(["new", "install", package, "--debug:custom-hive", hive], cancellationToken);
        return runner;
    }

    /// <summary>
    /// The options (parameter symbols) the template with <paramref name="shortName"/> in
    /// <paramref name="package"/> takes, or null when the package does not hold that template.
    /// An older package lacks the options added since, and <c>dotnet new</c> refuses unknown ones.
    /// </summary>
    public static IReadOnlySet<string>? ParametersOf(string package, string shortName)
    {
        using var zip = ZipFile.OpenRead(package);
        foreach (var entry in zip.Entries.Where(entry => entry.FullName.EndsWith(".template.config/template.json", StringComparison.Ordinal)))
        {
            using var stream = entry.Open();
            using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var names = json.RootElement.TryGetProperty("shortName", out var value)
                ? value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().Select(item => item.GetString()) : [value.GetString()]
                : [];
            if (!names.Contains(shortName, StringComparer.Ordinal) || !json.RootElement.TryGetProperty("symbols", out var symbols))
            {
                continue;
            }

            return symbols.EnumerateObject()
                .Where(symbol => symbol.Value.TryGetProperty("type", out var type) && type.GetString() == "parameter")
                .Select(symbol => symbol.Name)
                .ToHashSet(StringComparer.Ordinal);
        }

        return null;
    }

    public static IReadOnlyList<string> Arguments(string shortName, string name, string output, IEnumerable<string> templateArguments) =>
        ["new", shortName, "-n", name, "-o", output, .. templateArguments];

    public Task GenerateAsync(string name, string output, IEnumerable<string> templateArguments, CancellationToken cancellationToken) =>
        Run([.. Arguments(_shortName, name, output, templateArguments), "--debug:custom-hive", _hive], cancellationToken);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_hive, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temporary hive is harmless.
        }
    }

    private static async Task Run(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["DOTNET_NOLOGO"] = "true";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "true";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start dotnet.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0)
        {
            throw new SpecException($"dotnet {string.Join(' ', arguments)} failed:\n{await output}{await error}");
        }
    }
}
