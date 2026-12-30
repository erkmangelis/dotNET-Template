namespace Acme.Notes.Api.UnitTests.Features.Auth;

public sealed class PwnedPasswordsTests
{
    private const string Range = "0018A45C4D1DEF81644B54AB7F969B88D65:0\r\n1E4C9B93F3F0682250B6CF8331B7EE68FD8:3861493\r\n";

    [Fact]
    public void The_count_comes_from_the_line_with_the_suffix()
    {
        Assert.Equal(3861493, PwnedPasswords.Count(Range, "1e4c9b93f3f0682250b6cf8331b7ee68fd8"));
    }

    [Fact]
    public void A_suffix_that_is_not_listed_counts_zero()
    {
        Assert.Equal(0, PwnedPasswords.Count(Range, "FFFFFB93F3F0682250B6CF8331B7EE68FD8"));
    }

    [Fact]
    public void Padding_lines_count_zero()
    {
        Assert.Equal(0, PwnedPasswords.Count(Range, "0018A45C4D1DEF81644B54AB7F969B88D65"));
    }
}
