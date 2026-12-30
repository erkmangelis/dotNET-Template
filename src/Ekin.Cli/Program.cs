using System.Text.Json;
using Ekin.Cli;

var catalogs = Catalogs.Embedded;
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

try
{
    var (catalog, templateNamed) = CommandLine.PickTemplate(args, catalogs);
    var arguments = CommandLine.Parse(args, catalog);
    return arguments.Command switch
    {
        "new" => await Commands.NewAsync(catalogs, catalog, templateNamed, arguments, cancellation.Token),
        "update" => await Commands.UpdateAsync(catalog, arguments, cancellation.Token),
        "check" => Commands.Check(catalog, arguments),
        "list" => Commands.List(catalogs, catalog, templateNamed),
        "templates" => Commands.Templates(catalogs),
        "schema" => Commands.Schema(catalog),
        "matrix" => Commands.Matrix(catalog, arguments),
        "version" => Commands.Version(),
        "help" => Commands.Help(),
        var unknown => throw new UsageException($"Unknown command '{unknown}'."),
    };
}
catch (UsageException exception)
{
    Console.Error.WriteLine($"error: {exception.Message}");
    Console.Error.WriteLine("Run 'ek help' for usage.");
    return 2;
}
catch (SpecException exception)
{
    Console.Error.WriteLine($"error: {exception.Message}");
    return 1;
}
catch (OperationCanceledException)
{
    return 130;
}

internal static class Commands
{
    public static async Task<int> NewAsync(Catalogs catalogs, Catalog catalog, bool templateNamed, CommandLine arguments, CancellationToken cancellationToken)
    {
        var spec = arguments.Value("spec") is { } specPath ? ProjectSpec.Read(specPath) : new ProjectSpec();
        var name = arguments.Positional.ElementAtOrDefault(0) ?? spec.Name;
        var preset = arguments.Value("preset") ?? spec.Preset;
        var options = new Dictionary<string, string>(spec.Options);
        foreach (var (option, value) in arguments.TemplateOptions)
        {
            options[option] = value;
        }

        var interactive = !arguments.Flag("yes") && !Console.IsInputRedirected;
        if (interactive && !templateNamed && arguments.TemplateOptions.Count == 0 && arguments.Value("preset") is null)
        {
            catalog = Prompter.AskTemplate(catalogs);
        }

        if (interactive)
        {
            (name, preset) = Prompter.Ask(catalog, name, preset, options, arguments.TemplateOptions.Count > 0 || arguments.Value("spec") is not null);
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new UsageException("Give the project a name: ek new <name>.");
        }

        if (spec.Version is { } specVersion && specVersion != TemplatePackages.ToolVersion)
        {
            Console.Error.WriteLine($"note: the spec was written for template {specVersion}; generating with {TemplatePackages.ToolVersion}.");
        }

        var result = SpecResolver.Resolve(catalog, spec with { Name = name, Preset = preset, Options = options });
        if (!result.Succeeded)
        {
            throw new SpecException($"This combination is not supported:\n  {string.Join("\n  ", result.Errors)}");
        }

        var resolved = result.Spec!;
        var output = Path.GetFullPath(arguments.Value("output") ?? name);
        var templateArguments = resolved.TemplateArguments(catalog);
        foreach (var implied in resolved.Implied)
        {
            Console.WriteLine($"{implied.Option}: {implied.Value} ({implied.Rule.Reason})");
        }

        var packages = new TemplatePackages(catalog, arguments.Values("source"), Console.Out);
        var package = arguments.Value("package") is { } packagePath ? await packages.FindAsync(packagePath, cancellationToken)
            : packages.Bundled ?? throw new SpecException("This build of ek carries no template package; pass --package.");
        var version = packages.VersionOf(package);
        var specJson = ProjectSpec.Write(catalog, resolved, version);
        if (arguments.Value("save-spec") is { } savePath)
        {
            await File.WriteAllTextAsync(savePath, specJson, cancellationToken);
            Console.WriteLine($"Wrote the spec to {savePath}");
        }

        var command = DotnetNew.Arguments(catalog.Template.ShortName, name, arguments.Value("output") ?? name, templateArguments);
        Console.WriteLine($"Same as: dotnet {string.Join(' ', command)}");
        if (arguments.Flag("dry-run"))
        {
            Console.Write(specJson);
            return 0;
        }

        if (interactive)
        {
            Console.Write("Generate it? [Y/n] ");
            if (Console.ReadLine()?.Trim().ToLowerInvariant() is "n" or "no")
            {
                return 1;
            }
        }

        if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
        {
            throw new SpecException($"{output} is not empty.");
        }

        using var dotnetNew = await DotnetNew.InstallAsync(package, catalog.Template.ShortName, cancellationToken);
        await dotnetNew.GenerateAsync(name, output, templateArguments, cancellationToken);
        Console.WriteLine($"Created {name} with {catalog.Template.ShortName} {version} in {output}");
        Console.WriteLine($"Its spec is {Path.Combine(output, ProjectUpdater.OriginFile)}; 'ek update' reads it to update the project later.");
        return 0;
    }

    public static async Task<int> UpdateAsync(Catalog catalog, CommandLine arguments, CancellationToken cancellationToken)
    {
        var packages = new TemplatePackages(catalog, arguments.Values("source"), Console.Out);
        var request = new UpdateRequest(
            arguments.Value("project") ?? arguments.Positional.ElementAtOrDefault(0) ?? ".",
            arguments.Value("from"),
            arguments.Value("to"),
            arguments.Flag("dry-run"),
            arguments.Flag("allow-dirty"));
        var result = await new ProjectUpdater(catalog, packages, Console.Out).UpdateAsync(request, cancellationToken);
        if (result.Changes.Count == 0)
        {
            Console.WriteLine(result.FromVersion == result.ToVersion
                ? $"Already at {result.ToVersion}."
                : $"Nothing to change from {result.FromVersion} to {result.ToVersion}.");
            return 0;
        }

        Console.WriteLine($"{(request.DryRun ? "Would update" : "Updated")} from {result.FromVersion} to {result.ToVersion}:");
        foreach (var group in result.Changes.GroupBy(change => change.Kind).OrderBy(group => group.Key))
        {
            Console.WriteLine($"  {Describe(group.Key)}:");
            foreach (var change in group)
            {
                Console.WriteLine($"    {change.Path}");
                foreach (var note in change.Notes)
                {
                    Console.WriteLine($"      {note}");
                }
            }
        }

        if (result.Conflicts > 0)
        {
            Console.WriteLine($"{result.Conflicts} file(s) have conflict markers (<<<<<<< your project ... >>>>>>> template {result.ToVersion}). Resolve them, build, test and commit.");
            if (!request.DryRun && !arguments.Flag("no-build"))
            {
                Console.WriteLine("The build is skipped until the markers are resolved: a file with markers never compiles.");
            }

            return 1;
        }

        var checks = result.Changes.Count(change => change.Kind == ChangeKind.MergedCheck);
        if (checks > 0)
        {
            Console.WriteLine($"{checks} merged file(s) need a look: the notes under each say what.");
        }

        if (request.DryRun)
        {
            Console.WriteLine("Nothing was written.");
            return 0;
        }

        if (arguments.Flag("no-build"))
        {
            Console.WriteLine("Review the changes with 'git diff', then build, test and commit.");
            return 0;
        }

        Console.WriteLine("Building the updated project (dotnet build; --no-build skips this)...");
        var build = await ProjectBuild.RunAsync(Path.GetFullPath(request.ProjectDirectory), cancellationToken);
        if (build.Succeeded)
        {
            Console.WriteLine("The build passed. Review the changes with 'git diff', then test and commit.");
            return 0;
        }

        Console.WriteLine("The build failed after the merge. Fix these, then build, test and commit:");
        foreach (var error in build.Errors.Take(ProjectBuild.ShownErrors))
        {
            Console.WriteLine($"  {error}");
        }

        if (build.Errors.Count > ProjectBuild.ShownErrors)
        {
            Console.WriteLine($"  ...and {build.Errors.Count - ProjectBuild.ShownErrors} more: run 'dotnet build' to see them all.");
        }
        else if (build.Errors.Count == 0)
        {
            Console.WriteLine("  (no compiler error lines; run 'dotnet build' to see what failed)");
        }

        return 1;
    }

    public static int Check(Catalog catalog, CommandLine arguments)
    {
        var path = arguments.Positional.ElementAtOrDefault(0) ?? throw new UsageException("ek check <spec.json>");
        var result = SpecResolver.Resolve(catalog, ProjectSpec.Read(path), arguments.TemplateOptions);
        if (!result.Succeeded)
        {
            Console.Error.WriteLine($"{path} is not supported:");
            foreach (var error in result.Errors)
            {
                Console.Error.WriteLine($"  {error}");
            }

            return 1;
        }

        Console.WriteLine($"{path} is supported. Resolved options:");
        foreach (var (option, value) in result.Spec!.Options)
        {
            var implied = result.Spec.Implied.FirstOrDefault(item => item.Option == option);
            Console.WriteLine($"  {option}: {value}{(implied is null ? "" : $" (set by {implied.Rule.Id})")}");
        }

        return 0;
    }

    public static int Templates(Catalogs catalogs)
    {
        foreach (var entry in catalogs.Templates)
        {
            var template = entry.Catalog.Template;
            Console.WriteLine($"  {template.ShortName,-12} {entry.Summary}");
            Console.WriteLine($"  {"",-12} ek new <name> --template {entry.Alias}{(ReferenceEquals(entry.Catalog, catalogs.Default) ? " (the default)" : "")}");
        }

        return 0;
    }

    public static int List(Catalogs catalogs, Catalog catalog, bool templateNamed)
    {
        if (!templateNamed)
        {
            Console.WriteLine("Templates (pick one with --template; see 'ek templates'):");
            Templates(catalogs);
            Console.WriteLine();
        }

        Console.WriteLine($"Template {catalog.Template.ShortName} ({catalog.Template.Identity}) {TemplatePackages.ToolVersion}");
        Console.WriteLine();
        Console.WriteLine("Options:");
        foreach (var option in catalog.Options)
        {
            Console.WriteLine($"  --{option.Name} (default {option.Default})  {option.Description}");
            foreach (var choice in option.Choices.Where(_ => !option.IsBool))
            {
                Console.WriteLine($"      {choice.Value,-10} {choice.Description}");
            }
        }

        Console.WriteLine();
        Console.WriteLine(catalog.Rules.Count > 0 ? "Rules:" : "Rules: none; every combination is supported.");
        foreach (var rule in catalog.Rules)
        {
            Console.WriteLine($"  {rule.Id}: {rule.Reason}");
        }

        Console.WriteLine();
        Console.WriteLine("Presets (ek new <name> --preset <preset>):");
        foreach (var preset in catalog.Presets)
        {
            var aliases = preset.Aliases.Count > 0 ? $" (also {string.Join(", ", preset.Aliases)})" : "";
            Console.WriteLine($"  {preset.Name}{aliases}: {preset.Description}");
            Console.WriteLine($"      {string.Join(' ', preset.Options.Select(pair => $"--{pair.Key} {pair.Value}"))}");
        }

        return 0;
    }

    public static int Schema(Catalog catalog)
    {
        Console.Write(SpecSchema.Generate(catalog));
        return 0;
    }

    /// <summary>The CI acceptance matrix as JSON; with --github, as a step output line.</summary>
    public static int Matrix(Catalog catalog, CommandLine arguments)
    {
        var rows = TestMatrix.Build(catalog).Select(row =>
        {
            var entry = new Dictionary<string, object> { ["name"] = row.Name };
            foreach (var (option, value) in row.Options)
            {
                entry[option] = value;
            }

            return entry;
        });
        var json = JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = !arguments.Flag("github") });
        Console.WriteLine(arguments.Flag("github") ? $"include={json}" : json);
        return 0;
    }

    public static int Version()
    {
        Console.WriteLine(TemplatePackages.ToolVersion);
        return 0;
    }

    public static int Help()
    {
        Console.WriteLine($"""
            ek {TemplatePackages.ToolVersion}: generate and update projects from the Ekin .NET templates.

            ek new [<name>] [-t <template>] [--preset <preset>] [--spec <file>] [--<option> <value>]...
                   [-o <dir>] [--save-spec <file>] [--package <nupkg>] [--dry-run] [-y]
                Asks for anything not given (unless -y or input is redirected), checks the
                combination against the rules, and runs dotnet new. --dry-run prints the spec
                and the equivalent dotnet new command instead. The template is ek-api unless
                --template (or a spec) names another; asked when nothing else is given.
            ek update [<project dir>] [--to <version|nupkg>] [--from <version|nupkg>] [--source <dir>]
                      [--dry-run] [--allow-dirty] [--no-build]
                Three-way merges the template's changes since the project's version (from its
                template-origin.json) into the project. Conflicts get markers; nothing you changed
                is overwritten. Needs a clean git working tree. The project's template comes
                from its template-origin.json. Without conflicts it then runs dotnet build and
                lists the compiler errors, if any (--no-build skips that).
            ek check <spec> [--<option> <value>]...   Validates a spec and prints the resolved options.
            ek templates                              The templates: ek-api, ek-session.
            ek list [-t <template>]                   Options, rules and presets of a template.
            ek schema [-t <template>]                 The JSON Schema of a template's spec.
            ek matrix [-t <template>] [--github]      The CI acceptance matrix (presets plus pairwise).

            <template> is a short name (ek-session) or its alias (session).
            ek version
            """);
        return 0;
    }

    private static string Describe(ChangeKind kind) => kind switch
    {
        ChangeKind.Added => "added",
        ChangeKind.Updated => "updated",
        ChangeKind.Removed => "removed",
        ChangeKind.Merged => "merged with your changes",
        ChangeKind.MergedCheck => "merged with your changes, but check by hand (no markers, so the build or a reader must catch it)",
        ChangeKind.Conflict => "CONFLICT, resolve the markers",
        ChangeKind.Kept => "kept your version; the template removed or replaced it, check by hand",
        ChangeKind.StaysDeleted => "you deleted it; the template changed it, check by hand",
        _ => kind.ToString(),
    };
}
