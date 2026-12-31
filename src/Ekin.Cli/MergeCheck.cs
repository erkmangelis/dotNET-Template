using System.Text;
using System.Text.RegularExpressions;

namespace Ekin.Cli;

/// <summary>
/// Looks at a line merge that finished without conflict markers for the mistakes a line merge cannot
/// see. When the project solved something the way the template later did, both sides add the same
/// lines in different places: git keeps both, and the file has a rule twice or two types of the same
/// name. And a doc the project rewrote for itself can take in the template's new text, which
/// describes the template's sample, not the app.
/// </summary>
public static partial class MergeCheck
{
    /// <summary>Shorter lines (<c>return true;</c>, <c>});</c>) repeat by chance too often to mean anything.</summary>
    private const int MinimumLineLength = 16;

    private const int MaximumNotes = 5;

    public static IReadOnlyList<string> Notes(string path, byte[] ours, byte[] baseline, byte[] theirs, byte[] merged)
    {
        var notes = new List<string>();
        var (o, b, t, m) = (Lines(ours), Lines(baseline), Lines(theirs), Lines(merged));

        foreach (var name in Duplicated(Declarations(o), Declarations(b), Declarations(t), Declarations(m)))
        {
            notes.Add($"'{name}' is declared by your project and by the template: the file now declares it twice.");
        }

        var setting = IsSettingsFile(path);
        var lines = Duplicated(Significant(o, setting), Significant(b, setting), Significant(t, setting), Significant(m, setting));
        foreach (var line in lines.Take(MaximumNotes))
        {
            notes.Add($"both sides added \"{Shorten(line)}\": the file now has it twice.");
        }

        if (lines.Count > MaximumNotes)
        {
            notes.Add($"and {lines.Count - MaximumNotes} more line(s) both sides added.");
        }

        if (notes.Count == 0 && IsDoc(path))
        {
            notes.Add("a doc you changed took the template's new text: check it still describes your app.");
        }

        return notes;
    }

    /// <summary>
    /// Notes for a merge that left conflict markers. The lines outside the markers merged like any
    /// clean merge, so a line both sides added can be there twice however the conflicts are resolved:
    /// a line counts only when it is repeated with either side of every conflict kept. And each "your
    /// project" side must be lines of the project's file as they are, or the side is not safe to keep.
    /// </summary>
    public static IReadOnlyList<string> ConflictNotes(string path, byte[] ours, byte[] baseline, byte[] theirs, byte[] merged)
    {
        var mergedLines = Encoding.UTF8.GetString(merged).Split('\n');
        var oursSide = Resolve(mergedLines, keepOurs: true);
        var theirsSide = Resolve(mergedLines, keepOurs: false);
        var notes = new List<string>();
        var (o, b, t) = (Lines(ours), Lines(baseline), Lines(theirs));
        var (mo, mt) = (oursSide.Select(line => line.Trim()).ToArray(), theirsSide.Select(line => line.Trim()).ToArray());

        var types = Duplicated(Declarations(o), Declarations(b), Declarations(t), Declarations(mo))
            .Intersect(Duplicated(Declarations(o), Declarations(b), Declarations(t), Declarations(mt)), StringComparer.Ordinal);
        foreach (var name in types)
        {
            notes.Add($"'{name}' is declared by your project and by the template outside the conflicts: the file declares it twice, whichever side you keep.");
        }

        var setting = IsSettingsFile(path);
        var lines = Duplicated(Significant(o, setting), Significant(b, setting), Significant(t, setting), Significant(mo, setting))
            .Intersect(Duplicated(Significant(o, setting), Significant(b, setting), Significant(t, setting), Significant(mt, setting)), StringComparer.Ordinal)
            .ToList();
        foreach (var line in lines.Take(MaximumNotes))
        {
            notes.Add($"both sides added \"{Shorten(line)}\" outside the conflicts: the file has it twice, whichever side you keep.");
        }

        if (lines.Count > MaximumNotes)
        {
            notes.Add($"and {lines.Count - MaximumNotes} more line(s) both sides added.");
        }

        var project = string.Join('\n', Encoding.UTF8.GetString(ours).Split('\n').Select(line => line.TrimEnd('\r')));
        foreach (var side in OursSides(mergedLines))
        {
            if (side.Length > 0 && !project.Contains(string.Join('\n', side.Select(line => line.TrimEnd('\r'))), StringComparison.Ordinal))
            {
                notes.Add($"a \"your project\" side (\"{Shorten(side[0].Trim())}\") is not your file's text as it is: compare it with 'git diff' before you keep it.");
                break;
            }
        }

        return notes;
    }

    private static bool IsMarker(string line, string marker) =>
        line.StartsWith(marker, StringComparison.Ordinal) && (line.Length == marker.Length || line[marker.Length] is ' ' or '\r');

    /// <summary>The file with one side of every conflict kept.</summary>
    internal static List<string> Resolve(string[] lines, bool keepOurs)
    {
        var result = new List<string>();
        var section = 0; // 0 outside, 1 ours, 2 base (diff3), 3 theirs
        foreach (var line in lines)
        {
            if (section == 0 && IsMarker(line, "<<<<<<<"))
            {
                section = 1;
            }
            else if (section == 1 && IsMarker(line, "|||||||"))
            {
                section = 2;
            }
            else if (section is 1 or 2 && IsMarker(line, "======="))
            {
                section = 3;
            }
            else if (section == 3 && IsMarker(line, ">>>>>>>"))
            {
                section = 0;
            }
            else if (section == 0 || (section == 1 && keepOurs) || (section == 3 && !keepOurs))
            {
                result.Add(line);
            }
        }

        return result;
    }

    private static IEnumerable<string[]> OursSides(string[] lines)
    {
        List<string>? side = null;
        foreach (var line in lines)
        {
            if (side is null && IsMarker(line, "<<<<<<<"))
            {
                side = [];
            }
            else if (side is not null && (IsMarker(line, "|||||||") || IsMarker(line, "=======")))
            {
                yield return [.. side];
                side = null;
            }
            else
            {
                side?.Add(line);
            }
        }
    }

    /// <summary>
    /// A line of setup code (<c>app.UseWebApp();</c>, <c>options.AssertNoCombinedHandlers();</c>):
    /// a call on something, as a statement of its own. When the template adds one to a file and the
    /// project already added the same call to another file, the app runs it twice.
    /// </summary>
    public static bool IsSetupCall(string line) =>
        line.Length >= MinimumLineLength && !line.StartsWith("Assert.", StringComparison.Ordinal) && SetupCallPattern().IsMatch(line);

    /// <summary>App code, where setup runs; tests repeat the same calls and asserts on purpose.</summary>
    public static bool IsSetupFile(string path) =>
        path.EndsWith(".cs", StringComparison.Ordinal) && !path.StartsWith("tests/", StringComparison.Ordinal);

    [GeneratedRegex(@"^(?:await\s+)?[A-Za-z_]\w*(?:\.[A-Za-z_]\w*(?:<[\w<>, .?]*>)?)+\(.*\);$")]
    private static partial Regex SetupCallPattern();

    /// <summary>Items both sides added to the baseline that the merge kept more often than either side has them.</summary>
    private static List<string> Duplicated(
        Dictionary<string, int> ours, Dictionary<string, int> baseline, Dictionary<string, int> theirs, Dictionary<string, int> merged) =>
        [.. merged
            .Where(pair =>
            {
                var before = baseline.GetValueOrDefault(pair.Key);
                var mine = ours.GetValueOrDefault(pair.Key);
                var template = theirs.GetValueOrDefault(pair.Key);
                return mine > before && template > before && pair.Value > Math.Max(mine, template);
            })
            .Select(pair => pair.Key)
            .Order(StringComparer.Ordinal)];

    internal static string[] Lines(byte[] content) =>
        Encoding.UTF8.GetString(content).Split('\n').Select(line => line.Trim()).ToArray();

    /// <summary>
    /// Notes for a file the template adds: a type it declares that the project already declares in
    /// a file of its own (not one the template made) means the project solved this before the
    /// template did, and keeping both builds two of the same thing, or fails to build.
    /// </summary>
    public static IReadOnlyList<string> AddedNotes(string path, byte[] content, IReadOnlyDictionary<string, string> projectTypes, IReadOnlySet<string> templateTypes)
    {
        if (!path.EndsWith(".cs", StringComparison.Ordinal))
        {
            return [];
        }

        return [.. DeclaredTypes(content)
            .Where(type => !templateTypes.Contains(type) && projectTypes.TryGetValue(type, out var other) && other != path)
            .Distinct(StringComparer.Ordinal)
            .Take(MaximumNotes)
            .Select(type => $"'{type}' is also declared in {projectTypes[type]}, a file of your project: keep one of the two.")];
    }

    /// <summary>The names of the non-partial C# types a file declares; partial types are declared in several files on purpose.</summary>
    public static IEnumerable<string> DeclaredTypes(byte[] content) =>
        Lines(content).Where(line => !IsComment(line) && !line.Contains("partial ", StringComparison.Ordinal))
            .SelectMany(line => DeclarationPattern().Matches(line).Select(match => match.Groups["name"].Value));

    /// <summary>
    /// In a settings file (an ignore list, YAML, an env file) every entry means something, however
    /// short: <c>node_modules/</c> twice in .gitignore, or a CI step twice, is what a repeated setup
    /// looks like there.
    /// </summary>
    private static Dictionary<string, int> Significant(string[] lines, bool setting) =>
        lines.Where(line => setting ? IsSettingLine(line) : IsSignificant(line)).CountBy(line => line).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

    private static bool IsSettingLine(string line) =>
        line.Length >= 4 && !line.StartsWith('#') && line.Any(char.IsLetterOrDigit)
        // YAML structure that repeats by design: list items of one word, block openers, versions.
        && line is not ("- uses: actions/checkout" or "with:" or "steps:" or "run: |" or "run: >")
        && !line.StartsWith("uses: ", StringComparison.Ordinal) && !line.StartsWith("- uses: ", StringComparison.Ordinal)
        && !line.EndsWith(':') && !line.StartsWith("with:", StringComparison.Ordinal)
        && !CommonYaml.Any(prefix => line.StartsWith(prefix, StringComparison.Ordinal));

    private static readonly string[] CommonYaml = ["global-json-file:", "dotnet-version:", "runs-on:", "timeout-minutes:", "needs:", "if:", "shell:", "path:", "name: package"];

    private static bool IsSettingsFile(string path)
    {
        var name = Path.GetFileName(path);
        return name is ".gitignore" or ".dockerignore" or ".gitattributes" or ".env.example" or ".trivyignore"
            || path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>C# type names; two declarations of one name rarely share a line (the members differ).</summary>
    private static Dictionary<string, int> Declarations(string[] lines) =>
        lines.Where(line => !IsComment(line))
            .SelectMany(line => DeclarationPattern().Matches(line).Select(match => match.Groups["name"].Value))
            .CountBy(name => name)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

    private static bool IsSignificant(string line) =>
        line.Length >= MinimumLineLength && !IsComment(line) && line.Any(char.IsLetterOrDigit);

    private static bool IsComment(string line) =>
        line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith('*') || line.StartsWith("/*", StringComparison.Ordinal)
        || line.StartsWith('#') || line.StartsWith("<!--", StringComparison.Ordinal);

    private static bool IsDoc(string path) =>
        path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
        && !path.EndsWith("CHANGELOG.md", StringComparison.OrdinalIgnoreCase);

    private static string Shorten(string line) => line.Length <= 60 ? line : line[..57] + "...";

    [GeneratedRegex(@"\b(?:class|interface|record|struct|enum)\s+(?<name>[A-Z]\w*)")]
    private static partial Regex DeclarationPattern();
}
