using FrataToolsMcpBridge.Beams;
using Xunit;

namespace NamingTests;

public class BeamRulesTests
{
    [Theory]
    [InlineData(0, 3, false, 0)]
    [InlineData(0, 3, true, 2)]
    [InlineData(2, 3, true, 0)]
    public void SpanFollowsTheDrawing(int index, int spans, bool reversed, int expected) =>
        Assert.Equal(expected, BeamRules.Span(index, spans, reversed));

    [Fact]
    public void ThereIsOneJointMoreThanSpans() => Assert.Equal(0, BeamRules.Joint(3, 3, true));

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    public void SpanOutsideTheRunIsRejected(int index) => Assert.Throws<ArgumentException>(() => BeamRules.Span(index, 3, false));

    [Fact]
    public void SidesSwapWhenReversed() => Assert.Equal((2, 1), BeamRules.Sides(1, 2, true));

    [Theory]
    [InlineData(1, 0, false)]
    [InlineData(-1, 0, true)]
    [InlineData(0, 1, false)]
    [InlineData(0, -1, true)]
    public void RunsDrawnWestOrSouthAreReversed(double dx, double dy, bool reversed) => Assert.Equal(reversed, BeamRules.IsReversed(dx, dy));
}
