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
        "remove-example" => await Commands.RemoveExampleAsync(catalog, arguments, cancellation.Token),
        "check" => Commands.Check(catalog, arguments),
        "list" => Commands.List(catalogs, catalog, templateNamed),
        "templates" => Commands.Templates(catalogs),
        "schema" => Commands.Schema(catalog),
        "matrix" => Commands.Matrix(catalog, arguments),
        "feedback" => await Commands.FeedbackAsync(arguments, cancellation.Token),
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
catch (Exception exception)
{
    // A crash is ek's fault by definition: say what broke and how to tell us, without the stack
    // unless asked for (EK_DEBUG=1), since it means nothing to most people.
    Console.Error.WriteLine($"error: ek stopped unexpectedly: {exception.GetType().Name}: {exception.Message}");
    if (Environment.GetEnvironmentVariable("EK_DEBUG") is "1" or "true")
    {
        Console.Error.WriteLine(exception);
    }
    else
    {
        Console.Error.WriteLine("Set EK_DEBUG=1 to see the full stack trace.");
    }

    Console.Error.WriteLine(Feedback.Hint);
    return 70;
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
            arguments.Flag("allow-dirty"))
        {
            Set = arguments.SetOptions(catalog),
        };
        var result = await new ProjectUpdater(catalog, packages, Console.Out).UpdateAsync(request, cancellationToken);
        if (result.OptionChanges.Count > 0)
        {
            Console.WriteLine($"{(request.DryRun ? "Would change" : "Changed")} {string.Join(", ", result.OptionChanges.Select(change => $"{change.Option} from {change.From} to {change.To}"))}:");
            return await FinishAsync(result, request.ProjectDirectory, request.DryRun, arguments,
                $"template with {string.Join(", ", result.OptionChanges.Select(change => $"{change.Option} {change.To}"))}", cancellationToken);
        }

        if (result.Changes.Count == 0)
        {
            Console.WriteLine(result.FromVersion == result.ToVersion
                ? $"Already at {result.ToVersion}."
                : $"Nothing to change from {result.FromVersion} to {result.ToVersion}.");
            return 0;
        }

        Console.WriteLine($"{(request.DryRun ? "Would update" : "Updated")} from {result.FromVersion} to {result.ToVersion}:");
        return await FinishAsync(result, request.ProjectDirectory, request.DryRun, arguments, $"template {result.ToVersion}", cancellationToken);
    }

    public static async Task<int> RemoveExampleAsync(Catalog catalog, CommandLine arguments, CancellationToken cancellationToken)
    {
        var packages = new TemplatePackages(catalog, arguments.Values("source"), Console.Out);
        var request = new RemoveExampleRequest(
            arguments.Value("project") ?? arguments.Positional.ElementAtOrDefault(0) ?? ".",
            arguments.Flag("dry-run"),
            arguments.Flag("allow-dirty"));
        var result = await new ProjectUpdater(catalog, packages, Console.Out).RemoveExampleAsync(request, cancellationToken);
        if (result.MarkedExampleRemoved)
        {
            Console.WriteLine($"The sample's own files are gone already. {(request.DryRun ? "Would mark" : "Marked")} {ProjectUpdater.OriginFile} with \"{ProjectSpec.ExampleRemovedProperty}\": true.");
            Console.WriteLine("Your options need the sample to generate, so the template keeps it; from now on 'ek update' leaves its files out.");
            Console.WriteLine(request.DryRun ? "Nothing was written." : "Commit the change.");
            return 0;
        }

        Console.WriteLine($"{(request.DryRun ? "Would remove" : "Removed")} the example:");
        return await FinishAsync(result, request.ProjectDirectory, request.DryRun, arguments, "template without", cancellationToken);
    }

    /// <summary>Lists what a merge changed, then builds the project unless told not to. Shared by update and remove-example.</summary>
    private static async Task<int> FinishAsync(UpdateResult result, string projectDirectory, bool dryRun, CommandLine arguments, string theirs, CancellationToken cancellationToken)
    {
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
            Console.WriteLine($"{result.Conflicts} file(s) have conflict markers (<<<<<<< your project ... >>>>>>> {theirs}). Resolve them, build, test and commit.");
            if (!dryRun && !arguments.Flag("no-build"))
            {
                await BuildAroundConflictsAsync(result, Path.GetFullPath(projectDirectory), cancellationToken);
            }

            MigrationsByHand(result);
            Guides(result, Path.GetFullPath(projectDirectory));
            return 1;
        }

        var checks = result.Changes.Count(change => change.Kind != ChangeKind.LeftOut && change.Notes.Count > 0);
        if (checks > 0)
        {
            Console.WriteLine($"{checks} file(s) need a look: the notes under each say what.");
        }

        if (result.NewSettings.Count > 0)
        {
            Console.WriteLine($"New settings in .env.example, to give a value wherever the app runs: {string.Join(", ", result.NewSettings)}.");
        }

        if (dryRun)
        {
            Console.WriteLine("Nothing was written.");
            MigrationsByHand(result);
            return 0;
        }

        if (arguments.Flag("no-build"))
        {
            Console.WriteLine("Review the changes with 'git diff', then build, test and commit.");
            MigrationsByHand(result);
            Guides(result, Path.GetFullPath(projectDirectory));
            return 0;
        }

        Console.WriteLine("Building the project (dotnet build; --no-build skips this)...");
        var root = Path.GetFullPath(projectDirectory);
        var build = await ProjectBuild.RunAsync(root, cancellationToken);
        if (build.Succeeded)
        {
            var migrated = await AddMigrationsAsync(result, root, cancellationToken);
            Console.WriteLine(migrated
                ? "The build passed. Review the changes with 'git diff', then test and commit."
                : "The build passed, but a migration could not be added: see above. Then review, test and commit.");
            Guides(result, root);
            return migrated ? 0 : 1;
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

        // Most failures are the project's own code meeting a template change, but not all of them.
        Console.WriteLine(Feedback.Hint);
        return 1;
    }

    /// <summary>
    /// Builds a project that still has conflict markers, for the errors in what merged cleanly: a clean
    /// merge can still fail to compile, and waiting for every conflict to be resolved first hides it.
    /// The compiler stops at a marker, so the build runs on a copy with the "your project" side of
    /// every conflict kept, the code that built before the update.
    /// </summary>
    private static async Task BuildAroundConflictsAsync(UpdateResult result, string root, CancellationToken cancellationToken)
    {
        Console.WriteLine("Building a copy with your side of every conflict kept, for errors in what merged cleanly (--no-build skips this)...");
        var build = await ProjectBuild.RunWithOurSideAsync(root, result.Changes, cancellationToken);
        if (build.Succeeded)
        {
            Console.WriteLine("The copy builds. Build again once the markers are resolved.");
            return;
        }

        Console.WriteLine("The copy does not build. Some of these may be the template's side of a conflict that the rest needs; the others are a clean merge that does not fit your code:");
        foreach (var error in build.Errors.Take(ProjectBuild.ShownErrors))
        {
            Console.WriteLine($"  {error}");
        }

        if (build.Errors.Count > ProjectBuild.ShownErrors)
        {
            Console.WriteLine($"  ...and {build.Errors.Count - ProjectBuild.ShownErrors} more.");
        }
        else if (build.Errors.Count == 0)
        {
            Console.WriteLine("  (no compiler error lines; build once the markers are resolved to see what failed)");
        }
    }

    /// <summary>
    /// Adds the migrations the merge left to the project: one per kept migrations folder whose
    /// context's model changed. A context whose model is the same gets none.
    /// </summary>
    private static async Task<bool> AddMigrationsAsync(UpdateResult result, string root, CancellationToken cancellationToken)
    {
        var succeeded = true;
        foreach (var kept in result.KeptMigrations)
        {
            var pending = await ProjectBuild.HasPendingModelChangesAsync(root, kept, cancellationToken);
            if (pending == false)
            {
                continue;
            }

            Console.WriteLine($"Adding migration {kept.Name} for {kept.Context} (your existing migrations stay as they are)...");
            var migration = await ProjectBuild.AddMigrationAsync(root, kept, cancellationToken);
            if (!migration.Succeeded)
            {
                succeeded = false;
                Console.WriteLine("Adding the migration failed. Run it yourself to see why:");
                Console.WriteLine($"  dotnet tool restore && {kept.Command}");
                foreach (var error in migration.Errors.Take(ProjectBuild.ShownErrors))
                {
                    Console.WriteLine($"  {error}");
                }

                continue;
            }

            Console.WriteLine($"Added {kept.Project}/{kept.OutputDirectory}/*_{kept.Name}.cs. Read it before you apply it: it changes tables that may hold data.");
        }

        return succeeded;
    }

    private static void MigrationsByHand(UpdateResult result)
    {
        if (result.KeptMigrations.Count == 0)
        {
            return;
        }

        Console.WriteLine("Your migrations were kept as they are. Once the project builds, add the migrations that take the new model:");
        foreach (var kept in result.KeptMigrations)
        {
            Console.WriteLine($"  dotnet tool restore && {kept.Command}");
        }
    }

    /// <summary>After --set: the guide of each option turned on, where the project has it.</summary>
    private static void Guides(UpdateResult result, string root)
    {
        var guides = result.OptionChanges
            .Select(change => (change.Option, Guide: OptionChanges.Guide(change.Option)))
            .Where(item => item.Guide is not null && File.Exists(Path.Combine(root, item.Guide)))
            .ToList();
        if (guides.Count == 0)
        {
            return;
        }

        Console.WriteLine("What to read and set up next:");
        foreach (var (option, guide) in guides)
        {
            Console.WriteLine($"  {option}: {guide}");
        }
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

    public static async Task<int> FeedbackAsync(CommandLine arguments, CancellationToken cancellationToken)
    {
        var suggestion = arguments.Flag("suggest");
        var project = arguments.Value("project") ?? arguments.Positional.ElementAtOrDefault(0) ?? ".";
        var report = Feedback.Build(suggestion, project, suggestion ? null : await Feedback.DotnetVersionAsync(cancellationToken));
        var url = Feedback.Url(report);
        Console.WriteLine(suggestion
            ? "This opens the 'Suggest something' form on GitHub with this filled in:"
            : "This opens the 'Report a bug' form on GitHub with this filled in:");
        foreach (var (field, value) in report.Fields)
        {
            Console.WriteLine($"  {field}: {value.Replace("\n", "\n    ", StringComparison.Ordinal)}");
        }

        if (!suggestion && !report.Fields.Any(field => field.Key == "options"))
        {
            Console.WriteLine("  (no template-origin.json here, so no options: run it in your project's folder to add them)");
        }

        Console.WriteLine("Nothing is sent until you submit the form, and you can change or remove any of it there.");
        Console.WriteLine("Paste error output yourself, after checking it for private code, paths and secrets.");
        if (arguments.Flag("print") || !Feedback.TryOpen(url))
        {
            Console.WriteLine("Open this link to fill it in:");
        }
        else
        {
            Console.WriteLine("Opened in your browser. If nothing appeared, open this link:");
        }

        Console.WriteLine(url);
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
                The name becomes the root namespace (Shop.Api, Shop.Api.Features...): name the
                product, not a thing inside it, or a folder or type of that name clashes with it.
            ek update [<project dir>] [--to <version|nupkg>] [--from <version|nupkg>] [--source <dir>]
                      [--set <option>=<value>]... [--dry-run] [--allow-dirty] [--no-build]
                Three-way merges the template's changes since the project's version (from its
                template-origin.json) into the project. Conflicts get markers; nothing you changed
                is overwritten. Needs a clean git working tree. The project's template comes
                from its template-origin.json. Without conflicts it then runs dotnet build and
                lists the compiler errors, if any (--no-build skips that).
                --set turns an option on in the project as it is (ek update --set web=true):
                the same merge, between the project made without and with it. Your migrations
                stay; a new Enable<Option> migration takes the new tables. Turning an option off
                or switching the database, sign-in or tenancy is explained, not merged.
            ek remove-example [<project dir>] [--source <dir>] [--dry-run] [--allow-dirty] [--no-build]
                Takes the sample out of a project that started with it (notes in ek-api, dots in
                ek-session), as if it had been made with --example none at the same version. Files
                you changed are kept and listed. Your migrations stay; a new RemoveExample migration
                drops the sample's tables. Needs a clean git working tree, like ek update.
            ek feedback [<project dir>] [--suggest] [--print]
                Opens a bug report (or with --suggest, a suggestion) on GitHub in your browser, with
                the Ekin and .NET versions, the operating system and the project's options filled in.
                Nothing is sent until you submit it there. --print shows the link without opening it.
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
        ChangeKind.LeftOut => "left out (nothing to do)",
        _ => kind.ToString(),
    };
}
