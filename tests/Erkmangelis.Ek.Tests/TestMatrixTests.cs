namespace Erkmangelis.Ek.Tests;

public sealed class TestMatrixTests
{
    private static readonly Catalog Catalog = Ek.Catalog.Embedded;

    [Fact]
    public void The_matrix_covers_every_supported_pair_of_values()
    {
        var names = Catalog.Options.Select(option => option.Name).ToArray();
        var supportedPairs = TestMatrix.SupportedPairs(Catalog);
        var rows = TestMatrix.Build(Catalog);

        var coveredPairs = rows.SelectMany(row => TestMatrix.Pairs(names, row.Options)).ToHashSet();

        Assert.Empty(supportedPairs.Except(coveredPairs));
    }

    [Fact]
    public void The_matrix_has_every_preset_and_only_supported_rows()
    {
        var rows = TestMatrix.Build(Catalog);

        Assert.Equal(Catalog.Presets.Select(preset => $"preset {preset.Name}"), rows.Take(Catalog.Presets.Count).Select(row => row.Name));
        Assert.All(rows, row => Assert.True(SpecResolver.Resolve(Catalog, "Acme.Notes", null, row.Options).Succeeded, row.Name));
        Assert.Equal(rows.Count, rows.Select(row => string.Join(",", row.Options.Values)).Distinct().Count());
    }

    [Fact]
    public void The_matrix_stays_small_and_stable()
    {
        var rows = TestMatrix.Build(Catalog);

        // Tens of millions of combinations; CI runs each row, so the matrix must stay a few dozen.
        Assert.True(rows.Count < 80, $"{rows.Count} rows");
        Assert.Equal(rows.Select(row => row.Name), TestMatrix.Build(Catalog).Select(row => row.Name));
        Assert.Equal(rows.Select(row => row.Options), TestMatrix.Build(Catalog).Select(row => row.Options));
    }

    [Fact]
    public void A_pair_is_supported_exactly_when_some_combination_resolve_accepts_has_it()
    {
        var names = Catalog.Options.Select(option => option.Name).ToArray();
        var supportedPairs = TestMatrix.SupportedPairs(Catalog);
        var random = new Random(55);
        var seen = new HashSet<string>();

        // Every pair in an accepted combination must be supported.
        for (var sample = 0; sample < 20_000; sample++)
        {
            var combination = Catalog.Options.ToDictionary(option => option.Name, option => option.Choices[random.Next(option.Choices.Count)].Value);
            if (SpecResolver.Resolve(Catalog, null, null, combination).Succeeded)
            {
                seen.UnionWith(TestMatrix.Pairs(names, combination));
            }
        }

        Assert.Empty(seen.Except(supportedPairs));
    }

    [Fact]
    public void Supported_combinations_are_exactly_the_ones_resolve_accepts()
    {
        var random = new Random(55);

        // Every combination is tens of millions; a fixed sample of them is enough to catch a walk
        // that prunes too much or too little.
        for (var sample = 0; sample < 20_000; sample++)
        {
            var combination = Catalog.Options.ToDictionary(option => option.Name, option => option.Choices[random.Next(option.Choices.Count)].Value);
            Assert.True(
                SpecResolver.Resolve(Catalog, null, null, combination).Succeeded == SpecResolver.SupportedCombinations(Catalog, combination).Any(),
                string.Join(",", combination.Values));
        }
    }
}
