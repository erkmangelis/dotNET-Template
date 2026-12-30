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

        var lines = Duplicated(Significant(o), Significant(b), Significant(t), Significant(m));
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

    private static string[] Lines(byte[] content) =>
        Encoding.UTF8.GetString(content).Split('\n').Select(line => line.Trim()).ToArray();

    private static Dictionary<string, int> Significant(string[] lines) =>
        lines.Where(IsSignificant).CountBy(line => line).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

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
