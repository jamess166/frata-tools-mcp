using FrataToolsMcpBridge.Stirrups;
using Xunit;

public class StirrupRulesTests
{
    [Theory]
    [InlineData("auto", true, false, StirrupOrigin.FromModel)]
    [InlineData("auto", true, true, StirrupOrigin.FromModel)]
    [InlineData("auto", false, true, StirrupOrigin.New)]
    [InlineData("auto", false, false, StirrupOrigin.NeedsBarType)]
    [InlineData("model", false, true, StirrupOrigin.NoTemplate)]
    [InlineData("new", true, true, StirrupOrigin.New)]
    [InlineData("new", true, false, StirrupOrigin.NeedsBarType)]
    public void ChoosesOrigin(string source, bool templates, bool barType, StirrupOrigin expected) =>
        Assert.Equal(expected, StirrupRules.ChooseOrigin(source, templates, barType));

    [Theory]
    [InlineData("auto", true, "radial")]
    [InlineData("auto", false, "grid")]
    [InlineData("grid", true, "grid")]
    [InlineData("radial", true, "radial")]
    [InlineData("radial", false, null)]
    public void ResolvesLayout(string requested, bool canRadial, string expected) =>
        Assert.Equal(expected, StirrupRules.ResolveLayout(requested, canRadial));

    [Fact]
    public void ValidatesDistributions()
    {
        SpacingZone[] none = [], good = [new(9, 100)], bad = [new(0, 100)];

        Assert.Null(StirrupRules.Validate("uniform", 200, 0, none, none));
        Assert.Null(StirrupRules.Validate("endCenter", 0, 200, good, none));
        Assert.Null(StirrupRules.Validate("custom", 0, 0, none, good));
        Assert.NotNull(StirrupRules.Validate("uniform", 0, 0, none, none));
        Assert.NotNull(StirrupRules.Validate("endCenter", 0, 200, none, none));
        Assert.NotNull(StirrupRules.Validate("custom", 0, 0, none, bad));
        Assert.NotNull(StirrupRules.Validate("other", 0, 0, none, none));
    }

    [Fact]
    public void RejectsUnknownSource() => Assert.Throws<ArgumentException>(() => StirrupRules.ChooseOrigin("x", true, true));
}
