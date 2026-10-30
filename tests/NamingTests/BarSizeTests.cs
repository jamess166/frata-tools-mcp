using FrataToolsMcpBridge.Footing;
using Xunit;

namespace NamingTests;

public class BarSizeTests
{
    [Theory]
    [InlineData("1\"", 25.4)]
    [InlineData("Ø1\"", 25.4)]
    [InlineData("AC-1\"", 25.4)]
    [InlineData("Ø 1 \"", 25.4)]
    [InlineData("3/4\"", 19.05)]
    [InlineData("Ø3/4\"", 19.05)]
    [InlineData("1/2\"", 12.7)]
    [InlineData("1 1/2\"", 38.1)]
    [InlineData("0.75\"", 19.05)]
    [InlineData("#8", 25.4)]
    [InlineData("Rebar #5", 15.875)]
    [InlineData("25M", 25)]
    [InlineData("Ø12mm", 12)]
    [InlineData("16 mm", 16)]
    public void The_diameter_is_read_from_how_a_drawing_writes_a_bar(string text, double expectedMm)
    {
        Assert.Equal(expectedMm, BarSize.TryParseDiameterMm(text)!.Value, 3);
    }

    [Theory]
    [InlineData("Ø8")]      // no unit: could be mm or a #8 bar, so no guess
    [InlineData("Estribo")]
    [InlineData("")]
    [InlineData(null)]
    public void A_size_without_a_clear_unit_is_not_guessed(string text)
    {
        Assert.Null(BarSize.TryParseDiameterMm(text));
    }

    private static readonly BarCandidate[] Project =
    [
        new("AC-3/8\"", 9.525), new("AC-1/2\"", 12.7), new("AC-3/4\"", 19.05), new("AC-1\"", 25.4), new("AC-1 3/8\"", 35.81),
    ];

    [Fact]
    public void An_exact_name_wins()
    {
        var match = BarSize.Find(Project, "ac-1\"", null);

        Assert.Equal(BarMatchKind.Exact, match.Kind);
        Assert.Equal("AC-1\"", match.Chosen.Name);
    }

    [Fact]
    public void The_drawing_name_finds_the_project_type_even_when_it_is_named_differently()
    {
        // The drawing says Ø1" and the project calls the same bar AC-1": found by diameter.
        var match = BarSize.Find(Project, "Ø1\"", null);

        Assert.Equal(BarMatchKind.ByDiameter, match.Kind);
        Assert.Equal("AC-1\"", match.Chosen.Name);
    }

    [Fact]
    public void An_explicit_diameter_overrides_what_the_name_says()
    {
        var match = BarSize.Find(Project, "barra principal", 19.05);

        Assert.Equal("AC-3/4\"", match.Chosen.Name);
    }

    [Fact]
    public void Two_project_types_with_the_same_diameter_are_reported_as_ambiguous_not_picked()
    {
        var twins = new BarCandidate[] { new("AC-1\"", 25.4), new("#8 ASTM", 25.4), new("AC-3/4\"", 19.05) };

        var match = BarSize.Find(twins, "Ø1\"", null);

        Assert.Equal(BarMatchKind.Ambiguous, match.Kind);
        Assert.Null(match.Chosen);
        Assert.Equal(2, match.Candidates.Count);
    }

    [Fact]
    public void No_bar_of_that_diameter_lists_the_closest_ones_first()
    {
        var match = BarSize.Find(Project, "Ø0.8\"", null); // 20.3 mm: not in the project, nearest is the 19.05 bar

        Assert.Equal(BarMatchKind.None, match.Kind);
        Assert.Equal("AC-3/4\"", match.Candidates[0].Name);
    }

    [Fact]
    public void A_metric_bar_within_tolerance_matches_an_inch_name()
    {
        var metric = new BarCandidate[] { new("Ø25", 25.0), new("Ø20", 20.0) };

        Assert.Equal("Ø25", BarSize.Find(metric, "1\"", null).Chosen.Name); // 25.4 vs 25.0
    }

    [Fact]
    public void An_unreadable_request_returns_every_option_so_the_user_can_choose()
    {
        var match = BarSize.Find(Project, "Ø8", null);

        Assert.Equal(BarMatchKind.None, match.Kind);
        Assert.Equal(Project.Length, match.Candidates.Count);
    }
}
