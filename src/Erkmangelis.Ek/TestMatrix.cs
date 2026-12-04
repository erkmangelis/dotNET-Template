namespace Erkmangelis.Ek;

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
        return rows;
    }

    /// <summary>Combinations that cover every pair the <paramref name="covered"/> rows (the presets) do not.</summary>
    public static IReadOnlyList<IReadOnlyDictionary<string, string>> Pairwise(Catalog catalog, IEnumerable<IReadOnlyDictionary<string, string>> covered)
    {
        var candidates = SpecResolver.SupportedCombinations(catalog).ToList();
        var options = catalog.Options;

        // Each pair of option values gets a number (the first option's pairs first), so the greedy
        // loop below counts with arrays: there are millions of candidates.
        var choiceIndex = options.Select(option => option.Choices.Select((choice, index) => (choice.Value, index)).ToDictionary(pair => pair.Value, pair => pair.index)).ToArray();
        var offset = new int[options.Count, options.Count];
        var total = 0;
        for (var first = 0; first < options.Count; first++)
        {
            for (var second = first + 1; second < options.Count; second++)
            {
                offset[first, second] = total;
                total += options[first].Choices.Count * options[second].Choices.Count;
            }
        }

        int[] PairIds(IReadOnlyDictionary<string, string> combination)
        {
            var chosen = options.Select((option, index) => choiceIndex[index][combination[option.Name]]).ToArray();
            var ids = new int[options.Count * (options.Count - 1) / 2];
            var next = 0;
            for (var first = 0; first < options.Count; first++)
            {
                for (var second = first + 1; second < options.Count; second++)
                {
                    ids[next++] = offset[first, second] + (chosen[first] * options[second].Choices.Count) + chosen[second];
                }
            }

            return ids;
        }

        var pairs = candidates.Select(PairIds).ToArray();
        var uncovered = new bool[total];
        foreach (var ids in pairs)
        {
            foreach (var id in ids)
            {
                uncovered[id] = true;
            }
        }

        foreach (var combination in covered)
        {
            foreach (var id in PairIds(combination))
            {
                uncovered[id] = false;
            }
        }

        int Count(int candidate) => pairs[candidate].Count(id => uncovered[id]);

        // The first candidate covering the most uncovered pairs; ties keep catalog order. A
        // candidate's count only falls as pairs get covered, so a count taken earlier is an upper
        // bound: take the top of the queue, count again, and choose it if its count still holds.
        // That picks exactly what scanning every candidate each round would, without the scan.
        var queue = new PriorityQueue<int, (int Count, int Index)>();
        for (var candidate = 0; candidate < candidates.Count; candidate++)
        {
            queue.Enqueue(candidate, (-Count(candidate), candidate));
        }

        var chosen = new List<IReadOnlyDictionary<string, string>>();
        while (queue.TryDequeue(out var candidate, out var priority) && priority.Count < 0)
        {
            var count = Count(candidate);
            if (count == -priority.Count)
            {
                foreach (var id in pairs[candidate])
                {
                    uncovered[id] = false;
                }

                chosen.Add(candidates[candidate]);
            }
            else if (count > 0)
            {
                queue.Enqueue(candidate, (-count, candidate));
            }
        }

        return chosen;
    }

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
