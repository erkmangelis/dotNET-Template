namespace Ekin.Cli;

public sealed class UsageException(string message) : Exception(message);

/// <summary>
/// The parsed command line. Template options use <c>dotnet new</c>'s spelling (<c>--auth identity</c>,
/// <c>--worker</c> or <c>--worker true</c>), and the options it knows come from the catalog.
/// </summary>
public sealed class CommandLine
{
    private static readonly string[] ValueOptions = ["template", "preset", "spec", "output", "save-spec", "package", "project", "from", "to", "source"];
    private static readonly string[] FlagOptions = ["yes", "dry-run", "allow-dirty", "no-build", "github", "help", "suggest", "print"];

    private readonly Dictionary<string, List<string>> _values = [];
    private readonly HashSet<string> _flags = [];

    public string Command { get; private set; } = "help";

    public List<string> Positional { get; } = [];

    public Dictionary<string, string> TemplateOptions { get; } = [];

    public string? Value(string name) => _values.TryGetValue(name, out var values) ? values[^1] : null;

    public IReadOnlyList<string> Values(string name) => _values.TryGetValue(name, out var values) ? values : [];

    public bool Flag(string name) => _flags.Contains(name);

    public static CommandLine Parse(string[] args, Catalog catalog)
    {
        var line = new CommandLine();
        var index = 0;
        if (args.Length > 0 && !args[0].StartsWith('-'))
        {
            line.Command = args[0];
            index = 1;
        }
        else if (args.Length > 0 && args[0] is "--version")
        {
            line.Command = "version";
            return line;
        }

        for (; index < args.Length; index++)
        {
            var argument = args[index];
            if (!argument.StartsWith('-'))
            {
                line.Positional.Add(argument);
                continue;
            }

            var parts = argument.TrimStart('-').Split('=', 2);
            var name = parts[0];
            var inline = parts.Length == 2 ? parts[1] : null;
            name = name switch { "o" => "output", "n" => "name", "y" => "yes", "h" => "help", "t" => "template", _ => name };

            if (name == "name")
            {
                line.Positional.Insert(0, inline ?? Next(args, ref index, name));
            }
            else if (FlagOptions.Contains(name))
            {
                line._flags.Add(name);
            }
            else if (ValueOptions.Contains(name))
            {
                var value = inline ?? Next(args, ref index, name);
                if (!line._values.TryGetValue(name, out var list))
                {
                    line._values[name] = list = [];
                }

                list.Add(value);
            }
            else if (catalog.FindOption(name) is { } option)
            {
                // A bool option may stand alone, as in dotnet new: --worker means --worker true.
                var standsAlone = option.IsBool && inline is null && !(index + 1 < args.Length && args[index + 1] is "true" or "false");
                line.TemplateOptions[option.Name] = standsAlone ? "true" : inline ?? Next(args, ref index, name);
            }
            else
            {
                throw new UsageException($"Unknown option '{argument}'.");
            }
        }

        if (line.Flag("help"))
        {
            line.Command = "help";
        }

        return line;
    }

    /// <summary>
    /// Which template a command line is about, worked out before the full parse (template options
    /// differ per template): <c>--template</c>, else the template a spec or a project's
    /// template-origin.json names, else the default. <c>Explicit</c> is false for the default.
    /// </summary>
    public static (Catalog Catalog, bool Explicit) PickTemplate(string[] args, Catalogs catalogs)
    {
        string? Option(string name, string? alias = null)
        {
            for (var index = 0; index < args.Length; index++)
            {
                var parts = args[index].TrimStart('-').Split('=', 2);
                if (args[index].StartsWith('-') && (parts[0] == name || parts[0] == alias))
                {
                    return parts.Length == 2 ? parts[1] : index + 1 < args.Length ? args[index + 1] : throw new UsageException($"--{name} needs a value.");
                }
            }

            return null;
        }

        if (Option("template", "t") is { } named)
        {
            return (catalogs.Get(named), true);
        }

        var command = args.Length > 0 && !args[0].StartsWith('-') ? args[0] : null;
        var firstPositional = args.Length > 1 && !args[1].StartsWith('-') ? args[1] : null;
        var file = command switch
        {
            "new" => Option("spec"),
            "check" => firstPositional,
            "update" or "remove-example" => Path.Combine(Option("project") ?? firstPositional ?? ".", ProjectUpdater.OriginFile),
            _ => null,
        };
        if (file is not null && File.Exists(file) && ProjectSpec.Read(file).Template is { } template && catalogs.Find(template) is { } found)
        {
            return (found, true);
        }

        return (catalogs.Default, false);
    }

    private static string Next(string[] args, ref int index, string name) =>
        ++index < args.Length ? args[index] : throw new UsageException($"--{name} needs a value.");
}
