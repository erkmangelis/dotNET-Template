namespace Ekin.Cli;

/// <summary>
/// The CI acceptance matrix: every preset, plus supported combinations chosen so that every pair
/// of option values that can occur together occurs in at least one of them (pairwise coverage).
/// The choice is greedy and deterministic, so the matrix only changes when the catalog does.
/// </summary>
public static class TestMatrix
{
    public sealed record Row(string Name, IReadOnlyDictionary<string, string> Options);

    public static IReadOnlyList<Row> Build(Catalog catalog)
    {
        var rows = catalog.Presets
            .Select(preset => new Row($"preset {preset.Name}", SpecResolver.Resolve(catalog, null, preset.Name, new Dictionary<string, string>()).Spec!.Options))
            .ToList();
        var pairwise = Pairwise(catalog, rows.Select(row => row.Options));
        rows.AddRange(pairwise.Select((options, index) => new Row($"pairwise {index + 1:00}", options)));

        // A template with one option has no pairs: cover each of its values on its own instead.
        var single = Singles(catalog, rows.Select(row => row.Options));
        rows.AddRange(single.Select((options, index) => new Row($"single {index + 1:00}", options)));
        return rows;
    }

    /// <summary>A supported combination for each option value no row has yet, the other options as near their defaults as the rules allow.</summary>
    public static IReadOnlyList<IReadOnlyDictionary<string, string>> Singles(Catalog catalog, IEnumerable<IReadOnlyDictionary<string, string>> covered)
    {
        var rows = covered.ToList();
        var chosen = new List<IReadOnlyDictionary<string, string>>();
        foreach (var option in catalog.Options)
        {
            foreach (var value in option.Choices.Select(choice => choice.Value))
            {
                if (rows.Concat(chosen).Any(row => row[option.Name] == value))
                {
                    continue;
                }

                if (SpecResolver.Resolve(catalog, null, null, new Dictionary<string, string> { [option.Name] = value }) is { Succeeded: true } result)
                {
                    chosen.Add(result.Spec!.Options);
                }
            }
        }

        return chosen;
    }

    /// <summary>Combinations that cover every pair the <paramref name="covered"/> rows (the presets) do not.</summary>
    /// <remarks>
    /// There are tens of millions of supported combinations, too many to hold and score, so rows
    /// are built one at a time instead (the AETG method): start from the first pair no row covers
    /// yet, then give each other option, in catalog order, the value that covers the most new pairs
    /// with the values already chosen, among the values that still leave a supported combination.
    /// Ties keep catalog order, so the matrix only changes when the catalog does.
    /// </remarks>
    public static IReadOnlyList<IReadOnlyDictionary<string, string>> Pairwise(Catalog catalog, IEnumerable<IReadOnlyDictionary<string, string>> covered)
    {
        var options = catalog.Options;
        var names = options.Select(option => option.Name).ToArray();
        var uncovered = SupportedPairs(catalog);
        foreach (var combination in covered)
        {
            uncovered.ExceptWith(Pairs(names, combination));
        }

        bool Possible(Dictionary<string, string> values) => SpecResolver.SupportedCombinations(catalog, values).Any();

        var chosen = new List<IReadOnlyDictionary<string, string>>();
        while (uncovered.Count > 0)
        {
            // The first uncovered pair in catalog order starts the row.
            var start = AllPairs(catalog).First(pair => uncovered.Contains(pair.Key));
            var row = new Dictionary<string, string> { [start.First] = start.FirstValue, [start.Second] = start.SecondValue };
            foreach (var option in options.Where(option => !row.ContainsKey(option.Name)))
            {
                var best = option.Choices
                    .Select(choice => choice.Value)
                    .Select(value => (Value: value, Gain: row.Count(pair => uncovered.Contains(Key(option.Name, value, pair.Key, pair.Value, names)))))
                    .OrderByDescending(candidate => candidate.Gain)
                    .Select(candidate => candidate.Value)
                    .First(value => Possible(new Dictionary<string, string>(row) { [option.Name] = value }));
                row[option.Name] = best;
            }

            var ordered = options.ToDictionary(option => option.Name, option => row[option.Name]);
            uncovered.ExceptWith(Pairs(names, ordered));
            chosen.Add(ordered);
        }

        return chosen;
    }

    /// <summary>Every pair of option values that occurs together in at least one supported combination.</summary>
    public static HashSet<string> SupportedPairs(Catalog catalog) =>
        AllPairs(catalog)
            .Where(pair => SpecResolver.SupportedCombinations(catalog, new Dictionary<string, string> { [pair.First] = pair.FirstValue, [pair.Second] = pair.SecondValue }).Any())
            .Select(pair => pair.Key)
            .ToHashSet();

    private sealed record ValuePair(string First, string FirstValue, string Second, string SecondValue, string Key);

    /// <summary>Every pair of values of two different options, in catalog order.</summary>
    private static IEnumerable<ValuePair> AllPairs(Catalog catalog)
    {
        var options = catalog.Options;
        for (var first = 0; first < options.Count; first++)
        {
            for (var second = first + 1; second < options.Count; second++)
            {
                foreach (var firstChoice in options[first].Choices)
                {
                    foreach (var secondChoice in options[second].Choices)
                    {
                        yield return new ValuePair(
                            options[first].Name,
                            firstChoice.Value,
                            options[second].Name,
                            secondChoice.Value,
                            $"{options[first].Name}={firstChoice.Value};{options[second].Name}={secondChoice.Value}");
                    }
                }
            }
        }
    }

    /// <summary>The key <see cref="Pairs"/> gives the pair of these two values, whichever comes first in the catalog.</summary>
    private static string Key(string option, string value, string other, string otherValue, string[] names) =>
        Array.IndexOf(names, option) < Array.IndexOf(names, other)
            ? $"{option}={value};{other}={otherValue}"
            : $"{other}={otherValue};{option}={value}";

    public static IEnumerable<string> Pairs(string[] names, IReadOnlyDictionary<string, string> combination)
    {
        for (var first = 0; first < names.Length; first++)
        {
            for (var second = first + 1; second < names.Length; second++)
            {
                yield return $"{names[first]}={combination[names[first]]};{names[second]}={combination[names[second]]}";
            }
        }
    }
}
