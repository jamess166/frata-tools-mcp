namespace FrataToolsMcpBridge.Footing;

public enum Axis { X, Y }

/// <summary>
/// A drawing shows rebar in plan (running along X or along Y), but the FootingRebar add-in works in each footing's own axes.
/// This maps one to the other. Pure maths, no Revit.
/// </summary>
public static class FootingAxes
{
    /// <summary>cos of about 1.1 degrees: a footing closer than this to the plan axes is treated as aligned.</summary>
    public const double AlignedTolerance = 0.9998;

    /// <summary>The footing's own axis that points along <paramref name="plan"/>, or null when the footing is angled (not parallel to the plan axes).</summary>
    /// <param name="localXx">X component of the footing's local X axis in world coordinates.</param>
    /// <param name="localXy">Y component of the footing's local X axis in world coordinates.</param>
    public static Axis? LocalAxisAlong(double localXx, double localXy, Axis plan)
    {
        var length = Math.Sqrt(localXx * localXx + localXy * localXy);
        if (length < 1e-9) return null;

        var x = Math.Abs(localXx / length);
        var y = Math.Abs(localXy / length);

        if (x >= AlignedTolerance) return plan;                       // local X lies along plan X, so the axes coincide
        if (y >= AlignedTolerance) return plan == Axis.X ? Axis.Y : Axis.X; // quarter turn: local X lies along plan Y

        return null;
    }

    /// <summary>Rotation of the footing's local X axis in plan, degrees in (-180, 180].</summary>
    public static double AngleDegrees(double localXx, double localXy) =>
        Math.Round(Math.Atan2(localXy, localXx) * 180.0 / Math.PI, 2);

    /// <summary>
    /// The add-in's single InvertPreview flag decides which of its two directions comes first (outer layer): off = the first direction runs along local X.
    /// </summary>
    public static bool InvertPreviewFor(Axis outerLocalAxis) => outerLocalAxis == Axis.Y;
}
