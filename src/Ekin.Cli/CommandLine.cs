namespace Ekin.Cli;

public sealed class UsageException(string message) : Exception(message);

/// <summary>
/// The parsed command line. Template options use <c>dotnet new</c>'s spelling (<c>--auth identity</c>,
/// <c>--worker</c> or <c>--worker true</c>), and the options it knows come from the catalog.
/// </summary>
public sealed class CommandLine
{
    private static readonly string[] ValueOptions = ["template", "preset", "spec", "output", "save-spec", "package", "project", "from", "to", "source", "set"];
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
            return line;
        }

        line.CheckFits();
        return line;
    }

    /// <summary>
    /// What each command reads. Anything else on its command line is refused: an option a command
    /// ignored would look as if it had worked (<c>ek update --web true</c> once ran as a plain update).
    /// </summary>
    private static readonly Dictionary<string, (string[] Names, bool TemplateOptions)> Accepted = new(StringComparer.Ordinal)
    {
        ["new"] = (["template", "preset", "spec", "output", "save-spec", "package", "source", "yes", "dry-run"], true),
        ["update"] = (["project", "from", "to", "source", "set", "dry-run", "allow-dirty", "no-build"], false),
        ["remove-example"] = (["project", "source", "dry-run", "allow-dirty", "no-build"], false),
        ["check"] = (["template"], true),
        ["list"] = (["template"], false),
        ["schema"] = (["template"], false),
        ["matrix"] = (["template", "github"], false),
        ["templates"] = ([], false),
        ["feedback"] = (["project", "suggest", "print"], false),
        ["version"] = ([], false),
        ["help"] = ([], false),
    };

    private void CheckFits()
    {
        if (!Accepted.TryGetValue(Command, out var accepted))
        {
            return;
        }

        var used = _values.Keys.Concat(_flags).Where(name => !accepted.Names.Contains(name)).ToList();
        if (used.Count > 0)
        {
            throw new UsageException($"'ek {Command}' does not take {string.Join(", ", used.Select(name => $"--{name}"))}.");
        }

        if (!accepted.TemplateOptions && TemplateOptions.Count > 0)
        {
            var given = string.Join(" ", TemplateOptions.Select(pair => $"--{pair.Key} {pair.Value}"));
            throw new UsageException(Command == "update"
                ? $"'ek update' takes no template options ({given}): it keeps the project's. To change one, use --set: ek update {string.Join(" ", TemplateOptions.Select(pair => $"--set {pair.Key}={pair.Value}"))}"
                : $"'ek {Command}' takes no template options ({given}).");
        }
    }

    /// <summary>
    /// <c>--set name=value</c> (repeatable, or comma-separated); a bool option alone means true:
    /// <c>--set web</c>.
    /// </summary>
    public Dictionary<string, string> SetOptions(Catalog catalog)
    {
        var set = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in Values("set").SelectMany(value => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            var parts = item.Split('=', 2, StringSplitOptions.TrimEntries);
            var name = parts[0].TrimStart('-');
            var option = catalog.FindOption(name)
                ?? throw new UsageException($"--set {item}: {catalog.Template.ShortName} has no option '{name}'. Run 'ek list' to see them.");
            var value = parts.Length == 2 ? parts[1] : option.IsBool ? "true"
                : throw new UsageException($"--set {item}: give a value, as in --set {name}={option.Choices.First(choice => choice.Value != option.Default).Value}.");
            if (!option.Allows(value))
            {
                throw new UsageException($"--set {item}: '{value}' is not a value of {name}. Values: {string.Join(", ", option.Choices.Select(choice => choice.Value))}.");
            }

            set[name] = value;
        }

        return set;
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
