using FrataToolsMcpBridge.Footing;
using Xunit;

namespace NamingTests;

public class FootingAxesTests
{
    [Theory]
    [InlineData(1, 0, Axis.X, Axis.X)]
    [InlineData(1, 0, Axis.Y, Axis.Y)]
    [InlineData(-1, 0, Axis.X, Axis.X)]   // turned 180 degrees: still parallel
    [InlineData(0, 1, Axis.X, Axis.Y)]    // quarter turn: plan X runs along the footing's local Y
    [InlineData(0, 1, Axis.Y, Axis.X)]
    [InlineData(0, -1, Axis.Y, Axis.X)]
    public void Aligned_footings_map_plan_directions_to_their_own_axes(double x, double y, Axis plan, Axis expected)
    {
        Assert.Equal(expected, FootingAxes.LocalAxisAlong(x, y, plan));
    }

    [Theory]
    [InlineData(0.866, 0.5)]   // 30 degrees
    [InlineData(0.7071, 0.7071)]
    [InlineData(0.9990, 0.0447)] // about 2.6 degrees: outside the tolerance
    public void Angled_footings_have_no_plan_mapping(double x, double y)
    {
        Assert.Null(FootingAxes.LocalAxisAlong(x, y, Axis.X));
    }

    [Fact]
    public void A_tiny_misalignment_is_still_treated_as_aligned()
    {
        Assert.Equal(Axis.X, FootingAxes.LocalAxisAlong(1, 0.01, Axis.X)); // about 0.6 degrees
    }

    [Fact]
    public void A_zero_length_axis_is_not_mapped()
    {
        Assert.Null(FootingAxes.LocalAxisAlong(0, 0, Axis.X));
    }

    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(0, 1, 90)]
    [InlineData(-1, 0, 180)]
    [InlineData(0, -1, -90)]
    public void Angle_is_reported_in_degrees(double x, double y, double expected)
    {
        Assert.Equal(expected, FootingAxes.AngleDegrees(x, y));
    }

    [Fact]
    public void The_outer_layer_axis_decides_the_add_ins_invert_flag()
    {
        Assert.False(FootingAxes.InvertPreviewFor(Axis.X)); // first direction along local X is the add-in default
        Assert.True(FootingAxes.InvertPreviewFor(Axis.Y));
    }
}
