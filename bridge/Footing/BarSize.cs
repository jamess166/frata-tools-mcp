using System.Globalization;
using System.Text.RegularExpressions;

namespace FrataToolsMcpBridge.Footing;

public enum BarMatchKind { Exact, SameNameIgnoringSymbols, ByDiameter, Ambiguous, None }

public sealed record BarCandidate(string Name, double DiameterMm);

public sealed record BarMatch(BarMatchKind Kind, BarCandidate Chosen, double? RequestedDiameterMm, IReadOnlyList<BarCandidate> Candidates);

/// <summary>
/// Finds the project's bar type for a bar size written on a drawing ("Ø1\"", "#8", "25M", "AC-3/4\""). Project bar types are rarely named exactly like the drawing,
/// so after an exact name match the match is made by DIAMETER: 1 inch = 25.4 mm whatever the type is called. Pure logic, no Revit.
/// </summary>
public static class BarSize
{
    /// <summary>Diameters closer than this are the same bar (a 1 inch bar is 25.4 mm; metric "25" bars are 25.0).</summary>
    public const double ToleranceMm = 0.6;

    private const double MmPerInch = 25.4;

    /// <summary>ASTM A615 US bar designations (#3 ... #18) and their actual diameters.</summary>
    private static readonly Dictionary<int, double> UsDesignations = new()
    {
        [3] = 9.525, [4] = 12.7, [5] = 15.875, [6] = 19.05, [7] = 22.225, [8] = 25.4, [9] = 28.65, [10] = 32.26, [11] = 35.81, [14] = 43.0, [18] = 57.3,
    };

    private static readonly Regex Inches  = new(@"(?<whole>\d+)?\s*(?:[-\s]\s*)?(?:(?<num>\d+)\s*/\s*(?<den>\d+))?\s*(?:""|”|″|in\b|inch)", RegexOptions.IgnoreCase);
    private static readonly Regex DecimalInches = new(@"(?<value>\d+(?:[.,]\d+)?)\s*(?:""|”|″|in\b|inch)", RegexOptions.IgnoreCase);
    private static readonly Regex Designation = new(@"(?:^|[^\w])#\s*(?<n>\d{1,2})\b");
    private static readonly Regex MetricM = new(@"(?<![\w.])(?<n>\d{1,2})\s*M\b", RegexOptions.IgnoreCase);
    private static readonly Regex Millimetres = new(@"(?<value>\d+(?:[.,]\d+)?)\s*mm\b", RegexOptions.IgnoreCase);

    /// <summary>
    /// The diameter a bar size text stands for, in mm: inches ("1\"", "3/4\"", "1 1/2\"", "Ø1\"", "AC-1\""), US designations ("#8"), metric ("25M", "Ø12mm").
    /// A bare number with no unit ("Ø8") is ambiguous and returns null.
    /// </summary>
    public static double? TryParseDiameterMm(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var mm = Millimetres.Match(text);
        if (mm.Success) return ParseNumber(mm.Groups["value"].Value);

        var us = Designation.Match(text);
        if (us.Success && UsDesignations.TryGetValue(int.Parse(us.Groups["n"].Value, CultureInfo.InvariantCulture), out var designated)) return designated;

        var metric = MetricM.Match(text);
        if (metric.Success) return double.Parse(metric.Groups["n"].Value, CultureInfo.InvariantCulture);

        // Fractions first ("3/4\"", "1 1/2\""), then plain decimals ("0.75\"").
        foreach (Match match in Inches.Matches(text))
        {
            if (!match.Groups["num"].Success) continue;

            var whole = match.Groups["whole"].Success ? double.Parse(match.Groups["whole"].Value, CultureInfo.InvariantCulture) : 0;
            var den   = double.Parse(match.Groups["den"].Value, CultureInfo.InvariantCulture);
            if (den == 0) continue;

            return Math.Round((whole + double.Parse(match.Groups["num"].Value, CultureInfo.InvariantCulture) / den) * MmPerInch, 3);
        }

        var decimalInches = DecimalInches.Match(text);
        return decimalInches.Success ? Math.Round(ParseNumber(decimalInches.Groups["value"].Value) * MmPerInch, 3) : null;
    }

    /// <summary>Picks the project bar type for what the drawing says: exact name, same name ignoring symbols, else by diameter. Ambiguity is reported, never guessed.</summary>
    public static BarMatch Find(IReadOnlyList<BarCandidate> available, string requestedName, double? diameterMmOverride)
    {
        if (!string.IsNullOrWhiteSpace(requestedName))
        {
            var exact = available.FirstOrDefault(c => string.Equals(c.Name, requestedName, StringComparison.OrdinalIgnoreCase));
            if (exact is not null) return new BarMatch(BarMatchKind.Exact, exact, exact.DiameterMm, [exact]);

            var key  = SymbolFree(requestedName);
            var same = available.Where(c => SymbolFree(c.Name) == key).ToList();
            if (same.Count == 1) return new BarMatch(BarMatchKind.SameNameIgnoringSymbols, same[0], same[0].DiameterMm, same);
        }

        var wanted = diameterMmOverride ?? TryParseDiameterMm(requestedName);
        if (wanted is null)
            return new BarMatch(BarMatchKind.None, null, null, available.OrderBy(c => c.DiameterMm).ToList());

        var close = available.Where(c => Math.Abs(c.DiameterMm - wanted.Value) <= ToleranceMm).OrderBy(c => Math.Abs(c.DiameterMm - wanted.Value)).ToList();

        if (close.Count == 1) return new BarMatch(BarMatchKind.ByDiameter, close[0], wanted, close);
        if (close.Count > 1)  return new BarMatch(BarMatchKind.Ambiguous, null, wanted, close);

        return new BarMatch(BarMatchKind.None, null, wanted, available.OrderBy(c => Math.Abs(c.DiameterMm - wanted.Value)).ToList());
    }

    private static double ParseNumber(string text) => double.Parse(text.Replace(',', '.'), CultureInfo.InvariantCulture);

    private static string SymbolFree(string name) =>
        new(name.ToLowerInvariant().Where(c => c is not (' ' or '"' or '\'' or 'ø' or 'φ' or '⌀' or '-' or '_')).ToArray());
}
