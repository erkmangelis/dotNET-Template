using System.Diagnostics;

namespace Ekin.Cli;

public sealed record UpdateRequest(string ProjectDirectory, string? From, string? To, bool DryRun, bool AllowDirty)
{
    /// <summary><c>--set option=value</c>: options to change at the same time, turning them on.</summary>
    public IReadOnlyDictionary<string, string> Set { get; init; } = new Dictionary<string, string>();
}

public sealed record RemoveExampleRequest(string ProjectDirectory, bool DryRun, bool AllowDirty);

/// <summary>
/// A migrations folder whose files the merge left as the project had them (a database may already
/// have them applied): a new migration named <see cref="Name"/> must take the model from there.
/// </summary>
/// <param name="Project">The project folder, relative to the root (src/MyApp.Api).</param>
/// <param name="Context">The DbContext the folder's snapshot is for.</param>
/// <param name="OutputDirectory">The folder, relative to <paramref name="Project"/> (Data/Migrations).</param>
public sealed record KeptMigrations(string Project, string Context, string OutputDirectory, string Name)
{
    public string Command => $"dotnet ef migrations add {Name} --project {Project} --context {Context} --output-dir {OutputDirectory}";
}

public sealed record UpdateResult(string FromVersion, string ToVersion, IReadOnlyList<FileChange> Changes)
{
    /// <summary>Migration folders kept as they are; each needs a new migration once the project builds.</summary>
    public IReadOnlyList<KeptMigrations> KeptMigrations { get; init; } = [];

    /// <summary>For <c>--set</c>: the options that changed (also those a rule set), old and new value.</summary>
    public IReadOnlyList<(string Option, string From, string To)> OptionChanges { get; init; } = [];

    /// <summary>Settings the new version or options add to .env.example: they need a value where the app runs.</summary>
    public IReadOnlyList<string> NewSettings { get; init; } = [];

    /// <summary><c>ek remove-example</c> only marked template-origin.json: the sample's files were gone already.</summary>
    public bool MarkedExampleRemoved { get; init; }

    public int Conflicts => Changes.Count(change => change.Kind == ChangeKind.Conflict);
}

/// <summary>
/// <c>ek update</c>: reads the project's template-origin.json, generates the project again at the
/// version it came from and at the new version (each in a private template hive), and three-way
/// merges the difference into the project.
/// </summary>
public sealed partial class ProjectUpdater(Catalog catalog, TemplatePackages packages, TextWriter log)
{
    public const string OriginFile = "template-origin.json";

    public async Task<UpdateResult> UpdateAsync(UpdateRequest request, CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(request.ProjectDirectory);
        var originPath = Path.Combine(root, OriginFile);
        if (!File.Exists(originPath))
        {
            throw new SpecException($"{root} has no {OriginFile}, so it was not generated from this template (or the file was deleted).");
        }

        var origin = ProjectSpec.Read(originPath);
        if (origin.Template is not null && !catalog.IsTemplate(origin.Template))
        {
            throw new SpecException($"{OriginFile} names template '{origin.Template}'; this tool updates {catalog.Template.Identity}.");
        }

        var name = origin.Name ?? InferName(root);
        var fromPackage = await packages.FindAsync(request.From ?? origin.Version
            ?? throw new SpecException($"{OriginFile} does not record a version; pass --from."), cancellationToken);
        var toPackage = request.To is not null ? await packages.FindAsync(request.To, cancellationToken)
            : packages.Bundled ?? throw new SpecException("This build of ek carries no template package; pass --to.");
        var fromVersion = packages.VersionOf(fromPackage);
        var toVersion = packages.VersionOf(toPackage);
        if (Versions.Compare(toVersion, fromVersion) < 0)
        {
            throw new SpecException($"The project is at {fromVersion}, newer than {toVersion}. ek update only moves forward.");
        }

        if (!request.AllowDirty)
        {
            RequireCleanGitTree(root);
        }

        // The old version takes exactly the options it recorded. The new one resolves them through
        // the current rules, so options added since then take their defaults.
        var known = origin.Options.Where(pair => catalog.FindOption(pair.Key) is not null).ToDictionary();
        foreach (var dropped in origin.Options.Keys.Except(known.Keys))
        {
            log.WriteLine($"warning: option '{dropped}' no longer exists in {toVersion}; it is dropped.");
        }

        ResolvedSpec spec;
        var optionChanges = new List<(string Option, string From, string To)>();
        if (request.Set.Count == 0)
        {
            var resolved = SpecResolver.Resolve(catalog, name, null, known);
            if (!resolved.Succeeded)
            {
                throw new SpecException($"The project's options are not supported by {toVersion}:\n  {string.Join("\n  ", resolved.Errors)}");
            }

            spec = resolved.Spec!;
        }
        else
        {
            if (fromVersion != toVersion)
            {
                throw new SpecException($"The project is at {fromVersion}. Update it to {toVersion} first and commit ('ek update{(request.To is null ? "" : $" --to {request.To}")}'), then run 'ek update --set' again, so each step is a diff of its own.");
            }

            spec = ResolveWithChanges(name, known, request.Set, toPackage, optionChanges);
        }

        var work = Directory.CreateTempSubdirectory("ek-update-").FullName;
        try
        {
            log.WriteLine(request.Set.Count == 0
                ? $"Generating {name} at {fromVersion} and {toVersion}"
                : $"Generating {name} at {toVersion} as it is and with {string.Join(", ", optionChanges.Select(change => $"{change.Option} {change.To}"))}");
            var before = await GenerateAsync(fromPackage, name, Path.Combine(work, "before"),
                origin.Options.SelectMany(pair => new[] { $"--{pair.Key}", pair.Value }), cancellationToken);
            var after = await GenerateAsync(toPackage, name, Path.Combine(work, "after"),
                ArgumentsFor(toPackage, toVersion, spec), cancellationToken);

            byte[]? Project(string path)
            {
                var file = Path.Combine(root, path);
                if (!File.Exists(file))
                {
                    return null;
                }

                // The template writes template-origin.json without the mark remove-example adds.
                var content = File.ReadAllBytes(file);
                return path == OriginFile && origin.ExampleRemoved ? ProjectSpec.WithExampleRemoved(content, removed: false) : content;
            }

            ThreeWayMerge.AlignGuids(before, after, Project);
            var changes = ThreeWayMerge.Plan(before, after, Project,
                ThreeWayMerge.GitMergeFile(fromVersion, request.Set.Count == 0 ? toVersion : $"{toVersion} with {string.Join(", ", optionChanges.Select(change => $"{change.Option} {change.To}"))}"),
                ProjectTypes(root));
            changes = Review(root, before, after, changes, origin.ExampleRemoved);
            IReadOnlyList<KeptMigrations> kept = [];
            if (request.Set.Count > 0)
            {
                // Turning an option on can change the model of a context the project already has
                // (file records on the app's context, say). The template would swap in another set of
                // migrations; the project's stay, and a new migration takes the difference.
                (changes, kept) = KeepExistingMigrations(root, before, changes, OptionChanges.MigrationName(optionChanges.Select(change => change.Option)));
            }

            if (!request.DryRun)
            {
                Apply(root, changes);
            }

            return new UpdateResult(fromVersion, toVersion, changes)
            {
                KeptMigrations = kept,
                OptionChanges = optionChanges,
                NewSettings = NewSettings(before, after),
            };
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    /// <summary>
    /// The options with <paramref name="set"/> applied, through the rules: an option at its default
    /// may take the value a rule needs (a database for file records), and every change, asked for or
    /// set by a rule, must be one <see cref="OptionChanges"/> allows.
    /// </summary>
    private ResolvedSpec ResolveWithChanges(string name, Dictionary<string, string> known, IReadOnlyDictionary<string, string> set,
        string package, List<(string Option, string From, string To)> changes)
    {
        var takes = DotnetNew.ParametersOf(package, catalog.Template.ShortName);
        var current = catalog.Options.ToDictionary(option => option.Name, option => known.GetValueOrDefault(option.Name, option.Default));
        var explicitOptions = current.Where(pair => pair.Value != catalog.FindOption(pair.Key)!.Default).ToDictionary();
        foreach (var (option, value) in set)
        {
            var found = catalog.FindOption(option) ?? throw new SpecException($"Unknown option '{option}'. Options: {string.Join(", ", catalog.Options.Select(o => o.Name))}.");
            if (!found.Allows(value))
            {
                throw new SpecException($"'{value}' is not a value of {option}. Values: {string.Join(", ", found.Choices.Select(choice => choice.Value))}.");
            }

            if (takes is not null && !takes.Contains(option))
            {
                throw new SpecException($"The template the project uses has no option '{option}'.");
            }

            explicitOptions[option] = value;
        }

        var resolved = SpecResolver.Resolve(catalog, name, null, explicitOptions);
        if (!resolved.Succeeded)
        {
            throw new SpecException($"These options do not fit together:\n  {string.Join("\n  ", resolved.Errors)}");
        }

        var refusals = new List<string>();
        foreach (var option in catalog.Options)
        {
            var from = current[option.Name];
            var to = resolved.Spec!.Options[option.Name];
            if (from == to)
            {
                continue;
            }

            changes.Add((option.Name, from, to));
            if (OptionChanges.Refusal(option, from, to) is { } refusal)
            {
                refusals.Add(set.ContainsKey(option.Name) ? refusal : $"{refusal} (A rule needs this for {string.Join(", ", set.Keys)}: {resolved.Spec.Implied.FirstOrDefault(item => item.Option == option.Name)?.Rule.Reason})");
            }
        }

        if (refusals.Count > 0)
        {
            throw new SpecException(string.Join("\n", refusals));
        }

        if (changes.Count == 0)
        {
            throw new SpecException($"The project already has {string.Join(", ", set.Select(pair => $"{pair.Key} {pair.Value}"))}.");
        }

        foreach (var implied in resolved.Spec!.Implied.Where(item => !set.ContainsKey(item.Option) && current[item.Option] != item.Value))
        {
            log.WriteLine($"{implied.Option}: {implied.Value} ({implied.Rule.Reason})");
        }

        return resolved.Spec;
    }

    /// <summary>
    /// What the line merge cannot see by itself, across files: setup the template adds to one file
    /// that the project has in another, starter files where the project has its own, and (once
    /// <c>ek remove-example</c> marked it) the sample the project took out by hand.
    /// </summary>
    private static IReadOnlyList<FileChange> Review(string root, IReadOnlyDictionary<string, GeneratedFile> before, IReadOnlyDictionary<string, GeneratedFile> after,
        IReadOnlyList<FileChange> changes, bool exampleRemoved)
    {
        changes = ThreeWayMerge.NoteSetupElsewhere(changes, before, after, ProjectSetupCalls(root));
        changes = ThreeWayMerge.LeaveOut(changes, change => StarterLeftOut(root, before, change.Path));
        if (exampleRemoved)
        {
            var sample = SampleNames(before);
            changes = ThreeWayMerge.LeaveOut(changes, change =>
                IsSampleFile(change.Path, change.Content ?? after.GetValueOrDefault(change.Path)?.Content, sample)
                    ? "part of the sample, which your project removed (exampleRemoved in template-origin.json)"
                    : null);
            changes = [.. changes.Select(change => change.Path == OriginFile && change.Content is not null
                ? change with { Content = ProjectSpec.WithExampleRemoved(change.Content, removed: true) }
                : change)];
        }

        return changes;
    }

    /// <summary>
    /// Folders the template fills with a starting point, not with code of its own (the web app's
    /// sources). Where the project already has files of its own there, the template's starter files
    /// stay out: a second entry point next to the app's is never what anyone wants.
    /// </summary>
    public static readonly string[] StarterFolders = ["web/src/"];

    private static string? StarterLeftOut(string root, IReadOnlyDictionary<string, GeneratedFile> before, string path)
    {
        var folder = StarterFolders.FirstOrDefault(prefix => path.StartsWith(prefix, StringComparison.Ordinal));
        var directory = folder is null ? null : Path.Combine(root, folder);
        if (directory is null || !Directory.Exists(directory))
        {
            return null;
        }

        var own = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
            .Where(file => !before.ContainsKey(file))
            .Order(StringComparer.Ordinal)
            .FirstOrDefault();
        return own is null ? null : $"a starter file; your project has its own web app ({own})";
    }

    /// <summary>The sample's own paths: the notes feature, its module, configuration, tests and load test.</summary>
    public static bool IsSamplePath(string path) => SamplePath().IsMatch(path);

    /// <summary>
    /// A file of the sample: on one of its paths, or a file that talks about it (a doc or test that
    /// names the notes folder, or at least two of the sample's types).
    /// </summary>
    public static bool IsSampleFile(string path, byte[]? content, IReadOnlySet<string> sampleNames)
    {
        if (IsSamplePath(path))
        {
            return true;
        }

        if (content is null || ThreeWayMerge.IsBinary(content))
        {
            return false;
        }

        var text = System.Text.Encoding.UTF8.GetString(content);
        if (text.Contains("Features/Notes", StringComparison.Ordinal) || text.Contains("Modules/Notes", StringComparison.Ordinal))
        {
            return true;
        }

        return WordPattern().Matches(text).Select(match => match.Value).Where(sampleNames.Contains).Distinct(StringComparer.Ordinal).Take(2).Count() == 2;
    }

    /// <summary>The types the sample's own files declare, without the bare entity name (Note is an English word too).</summary>
    public static IReadOnlySet<string> SampleNames(IReadOnlyDictionary<string, GeneratedFile> tree) =>
        tree.Where(pair => pair.Key.EndsWith(".cs", StringComparison.Ordinal) && IsSamplePath(pair.Key))
            .SelectMany(pair => MergeCheck.DeclaredTypes(pair.Value.Content))
            .Where(name => name is not ("Note" or "Notes"))
            .ToHashSet(StringComparer.Ordinal);

    [System.Text.RegularExpressions.GeneratedRegex(@"(^|/)Notes?(/|\.|[A-Z])|(^|/)notes\.js$")]
    private static partial System.Text.RegularExpressions.Regex SamplePath();

    [System.Text.RegularExpressions.GeneratedRegex(@"\b[A-Z]\w+\b")]
    private static partial System.Text.RegularExpressions.Regex WordPattern();

    /// <summary>The project's setup calls (<see cref="MergeCheck.IsSetupCall"/>) in its C# files: for each, the files and how often.</summary>
    public static IReadOnlyDictionary<string, Dictionary<string, int>> ProjectSetupCalls(string root)
    {
        var calls = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        foreach (var (relative, file) in ProjectCodeFiles(root).Where(pair => MergeCheck.IsSetupFile(pair.Relative)))
        {
            foreach (var line in MergeCheck.Lines(File.ReadAllBytes(file)).Where(MergeCheck.IsSetupCall))
            {
                var files = calls.TryGetValue(line, out var found) ? found : calls[line] = new Dictionary<string, int>(StringComparer.Ordinal);
                files[relative] = files.GetValueOrDefault(relative) + 1;
            }
        }

        return calls;
    }

    private static IEnumerable<(string Relative, string File)> ProjectCodeFiles(string root)
    {
        if (!Directory.Exists(root))
        {
            yield break;
        }

        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", options))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (!relative.Split('/').Any(part => part is "bin" or "obj" or ".git" or "node_modules"))
            {
                yield return (relative, file);
            }
        }
    }

    /// <summary>
    /// Drops the merge's changes to migration folders the project already has, and names the new
    /// migration each of them needs. A migrations folder is one with a model snapshot in it; a folder
    /// the project does not have yet (a feature with a context of its own) comes in whole.
    /// </summary>
    public static (IReadOnlyList<FileChange> Changes, IReadOnlyList<KeptMigrations> Kept) KeepExistingMigrations(
        string root, IReadOnlyDictionary<string, GeneratedFile> before, IReadOnlyList<FileChange> changes, string migrationName)
    {
        var folders = before.Keys
            .Where(path => path.EndsWith("ModelSnapshot.cs", StringComparison.Ordinal) && path.Contains("/Migrations", StringComparison.Ordinal))
            .ToDictionary(path => path[..path.LastIndexOf('/')], path => Path.GetFileName(path)[..^"ModelSnapshot.cs".Length], StringComparer.Ordinal);
        var kept = new List<KeptMigrations>();
        var remaining = new List<FileChange>();
        foreach (var change in changes)
        {
            var folder = change.Path.Contains('/') ? change.Path[..change.Path.LastIndexOf('/')] : "";
            if (folders.TryGetValue(folder, out var context) && Directory.Exists(Path.Combine(root, folder)))
            {
                var parts = folder.Split('/');
                var project = parts.Length > 2 && parts[0] == "src" ? $"src/{parts[1]}" : parts[0];
                var output = folder[(project.Length + 1)..];
                if (!kept.Any(item => item.Context == context && item.OutputDirectory == output))
                {
                    kept.Add(new KeptMigrations(project, context, output, migrationName));
                }

                continue;
            }

            remaining.Add(change);
        }

        return (remaining, kept);
    }

    /// <summary>Keys .env.example gains between two generations: settings that need a value where the app runs.</summary>
    private static List<string> NewSettings(IReadOnlyDictionary<string, GeneratedFile> before, IReadOnlyDictionary<string, GeneratedFile> after)
    {
        static HashSet<string> Keys(IReadOnlyDictionary<string, GeneratedFile> tree) =>
            tree.TryGetValue(".env.example", out var file)
                ? System.Text.Encoding.UTF8.GetString(file.Content).Split('\n')
                    .Select(line => line.Trim())
                    .Where(line => line.Length > 0 && !line.StartsWith('#') && line.Contains('='))
                    .Select(line => line[..line.IndexOf('=')].Trim())
                    .ToHashSet(StringComparer.Ordinal)
                : [];
        var old = Keys(before);
        return [.. Keys(after).Where(key => !old.Contains(key)).Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The C# types the project declares, by file, outside bin and obj: a file the template adds
    /// that declares one of them again means the project already solved what the file is for.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ProjectTypes(string root)
    {
        var types = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (relative, file) in ProjectCodeFiles(root))
        {
            foreach (var type in MergeCheck.DeclaredTypes(File.ReadAllBytes(file)))
            {
                types.TryAdd(type, relative);
            }
        }

        return types;
    }

    /// <summary>
    /// <c>ek remove-example</c>: generates the project at its own version twice, with its example
    /// and with <c>--example none</c>, and three-way merges the difference in, as <c>ek update</c>
    /// merges a new version. Files the team changed are kept and reported. The app's own migrations
    /// stay as they are (a database may already have them): the caller adds a migration that drops
    /// the example's tables instead of swapping in the blank set.
    /// </summary>
    public async Task<UpdateResult> RemoveExampleAsync(RemoveExampleRequest request, CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(request.ProjectDirectory);
        var originPath = Path.Combine(root, OriginFile);
        if (!File.Exists(originPath))
        {
            throw new SpecException($"{root} has no {OriginFile}, so it was not generated from this template (or the file was deleted).");
        }

        var origin = ProjectSpec.Read(originPath);
        if (origin.Template is not null && !catalog.IsTemplate(origin.Template))
        {
            throw new SpecException($"{OriginFile} names template '{origin.Template}'; this tool works on {catalog.Template.Identity}.");
        }

        var option = catalog.FindOption(ExampleOption)
            ?? throw new SpecException($"{catalog.Template.ShortName} has no sample to remove.");
        var current = origin.Options.GetValueOrDefault(ExampleOption, option.Default);
        if (current == NoExample)
        {
            throw new SpecException("The project already starts without the example (example is none in its template-origin.json).");
        }

        if (origin.ExampleRemoved)
        {
            throw new SpecException($"The project already took the example out ({ProjectSpec.ExampleRemovedProperty} in its {OriginFile}): updates leave its files out.");
        }

        var name = origin.Name ?? InferName(root);
        var package = await packages.FindAsync(origin.Version
            ?? throw new SpecException($"{OriginFile} does not record a version."), cancellationToken);
        var version = packages.VersionOf(package);
        if (DotnetNew.ParametersOf(package, catalog.Template.ShortName) is { } takes && !takes.Contains(ExampleOption))
        {
            throw new SpecException($"The project is at {version}, before projects could start without the example (1.7.0). Run 'ek update' first, commit, then 'ek remove-example'.");
        }

        var options = origin.Options.ToDictionary();
        options[ExampleOption] = NoExample;
        var resolved = SpecResolver.Resolve(catalog, name, null, options);
        if (!request.AllowDirty)
        {
            RequireCleanGitTree(root);
        }

        if (!resolved.Succeeded)
        {
            return await MarkExampleRemovedAsync(root, package, name, version, origin, resolved.Errors, request.DryRun, cancellationToken);
        }

        var work = Directory.CreateTempSubdirectory("ek-remove-example-").FullName;
        try
        {
            log.WriteLine($"Generating {name} at {version} with --{ExampleOption} {current} and with --{ExampleOption} {NoExample}");
            var before = await GenerateAsync(package, name, Path.Combine(work, "before"),
                origin.Options.SelectMany(pair => new[] { $"--{pair.Key}", pair.Value }), cancellationToken);
            var after = await GenerateAsync(package, name, Path.Combine(work, "after"),
                resolved.Spec!.Options.SelectMany(pair => new[] { $"--{pair.Key}", pair.Value }), cancellationToken);

            byte[]? Project(string path)
            {
                var file = Path.Combine(root, path);
                return File.Exists(file) ? File.ReadAllBytes(file) : null;
            }

            ThreeWayMerge.AlignGuids(before, after, Project);
            var planned = ThreeWayMerge.Plan(before, after, Project, ThreeWayMerge.GitMergeFile($"{version} with {current}", $"{version} without"), ProjectTypes(root));

            // The template swaps the app context's migrations for a blank set. Keep the project's:
            // they may be applied somewhere already, and a new migration drops the example's tables.
            var (changes, kept) = KeepExistingMigrations(root, before, planned, "RemoveExample");
            if (!request.DryRun)
            {
                Apply(root, changes);
            }

            return new UpdateResult(version, version, changes) { KeptMigrations = kept };
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    /// <summary>
    /// For options the template cannot generate without the sample (modules, messaging, search and
    /// the others in the catalog's rule): the sample cannot be taken out by a merge. Once the project
    /// has taken out the sample's own files by hand, template-origin.json is marked, and from then on
    /// updates leave the sample's files out instead of bringing them back.
    /// </summary>
    private async Task<UpdateResult> MarkExampleRemovedAsync(string root, string package, string name, string version, ProjectSpec origin,
        IReadOnlyList<string> errors, bool dryRun, CancellationToken cancellationToken)
    {
        var work = Directory.CreateTempSubdirectory("ek-remove-example-").FullName;
        try
        {
            var generated = await GenerateAsync(package, name, Path.Combine(work, "project"),
                origin.Options.SelectMany(pair => new[] { $"--{pair.Key}", pair.Value }), cancellationToken);
            var left = generated.Keys.Where(IsSamplePath).Where(path => File.Exists(Path.Combine(root, path))).Order(StringComparer.Ordinal).ToList();
            if (left.Count > 0)
            {
                throw new SpecException(
                    $"These options cannot be generated without the example, so ek cannot take it out for you:\n  {string.Join("\n  ", errors)}\n" +
                    $"Take out the sample's files by hand (and what of yours uses them), then run 'ek remove-example' again: it marks the project so updates leave the sample out. Still here:\n  " +
                    string.Join("\n  ", left.Take(10)) + (left.Count > 10 ? $"\n  and {left.Count - 10} more" : ""));
            }

            var path = Path.Combine(root, OriginFile);
            var change = new FileChange(OriginFile, ChangeKind.Merged, ProjectSpec.WithExampleRemoved(File.ReadAllBytes(path), removed: true))
            {
                Notes = [$"marked {ProjectSpec.ExampleRemovedProperty}: your options need the sample to generate, so it stays in the template, and 'ek update' leaves its files out."],
            };
            if (!dryRun)
            {
                Apply(root, [change]);
            }

            return new UpdateResult(version, version, [change]) { MarkedExampleRemoved = true };
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    public const string ExampleOption = "example";
    public const string NoExample = "none";

    /// <summary>
    /// The new version's arguments. This tool's catalog can be newer than the package it updates to
    /// (<c>--to</c> an older release), so options that package does not take are left out: at their
    /// default they change nothing, and any other value is reported.
    /// </summary>
    private List<string> ArgumentsFor(string package, string version, ResolvedSpec spec)
    {
        var takes = DotnetNew.ParametersOf(package, catalog.Template.ShortName);
        var arguments = new List<string>();
        foreach (var option in catalog.Options)
        {
            var value = spec.Options[option.Name];
            if (takes is null || takes.Contains(option.Name))
            {
                arguments.AddRange([$"--{option.Name}", value]);
            }
            else if (value != option.Default)
            {
                log.WriteLine($"warning: {version} has no option '{option.Name}', so '{value}' is left out.");
            }
        }

        return arguments;
    }

    private async Task<Dictionary<string, GeneratedFile>> GenerateAsync(
        string package, string name, string output, IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        using var dotnetNew = await DotnetNew.InstallAsync(package, catalog.Template.ShortName, cancellationToken);
        await dotnetNew.GenerateAsync(name, output, arguments, cancellationToken);
        return Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).ToDictionary(
            file => Path.GetRelativePath(output, file).Replace('\\', '/'),
            file => new GeneratedFile(File.ReadAllBytes(file), OperatingSystem.IsWindows() ? null : File.GetUnixFileMode(file)),
            StringComparer.Ordinal);
    }

    private static void Apply(string root, IReadOnlyList<FileChange> changes)
    {
        foreach (var change in changes)
        {
            var path = Path.Combine(root, change.Path);
            if (change.Kind == ChangeKind.Removed)
            {
                File.Delete(path);
                RemoveEmptyParents(root, Path.GetDirectoryName(path)!);
            }
            else if (change.Content is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, change.Content);
                if (change.Mode is { } mode && !OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(path, mode);
                }
            }
        }
    }

    private static void RemoveEmptyParents(string root, string directory)
    {
        while (directory.Length > root.Length && Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
        {
            Directory.Delete(directory);
            directory = Path.GetDirectoryName(directory)!;
        }
    }

    /// <summary>Projects from template versions before 0.5 do not record their name; the solution file has it.</summary>
    private static string InferName(string root)
    {
        var solutions = Directory.GetFiles(root, "*.slnx").Concat(Directory.GetFiles(root, "*.sln")).ToArray();
        return solutions.Length == 1
            ? Path.GetFileNameWithoutExtension(solutions[0])
            : throw new SpecException($"Cannot tell the project name from {solutions.Length} solution files in {root}. Add \"name\" to {OriginFile}.");
    }

    private static void RequireCleanGitTree(string root)
    {
        var start = new ProcessStartInfo("git", ["status", "--porcelain"]) { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
        string output;
        int exitCode;
        try
        {
            using var process = Process.Start(start)!;
            output = process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            process.WaitForExit();
            exitCode = process.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new SpecException("ek update needs git, to show what it changed. Install git, or pass --allow-dirty.");
        }

        if (exitCode != 0)
        {
            throw new SpecException($"{root} is not a git repository. Commit the project first so the update can be reviewed and undone, or pass --allow-dirty.");
        }

        if (output.Length > 0)
        {
            throw new SpecException("The project has uncommitted changes. Commit or stash them first, so the update can be reviewed and undone, or pass --allow-dirty.");
        }
    }
}
