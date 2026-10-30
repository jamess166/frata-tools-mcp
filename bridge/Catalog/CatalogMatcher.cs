using System.Globalization;
using System.Text;

namespace FrataToolsMcpBridge.Catalog;

public sealed record Suggestion(string Value, string Reason);

/// <summary>Pure text matching used to suggest which allowed value a wrong one was probably meant to be.</summary>
public static class CatalogMatcher
{
    /// <summary>
    /// Suggests an allowed value for <paramref name="value"/>: first one that differs only by case, spaces or accents
    /// ("sameIgnoringCaseSpacesAccents"), else a single clearly closest one ("closeMatch"). Returns null when nothing is close
    /// or when two allowed values are equally close, so a guess is never made between ambiguous options.
    /// </summary>
    public static Suggestion Suggest(string value, IReadOnlyCollection<string> allowed)
    {
        if (string.IsNullOrWhiteSpace(value) || allowed.Count == 0) return null;

        var key   = Normalize(value);
        var exact = allowed.Where(a => Normalize(a) == key).ToList();
        if (exact.Count == 1) return new Suggestion(exact[0], "sameIgnoringCaseSpacesAccents");
        if (exact.Count > 1)  return null;

        var scored = allowed
            .Select(a => (Value: a, Distance: Distance(key, Normalize(a))))
            .OrderBy(s => s.Distance)
            .ToList();

        var best      = scored[0];
        var tolerance = Math.Max(1, key.Length / 5); // about 20 percent of the length, at least one edit

        if (best.Distance > tolerance) return null;
        if (scored.Count > 1 && scored[1].Distance == best.Distance) return null;

        return new Suggestion(best.Value, "closeMatch");
    }

    /// <summary>Lower-case, accents removed, runs of spaces collapsed, trimmed.</summary>
    public static string Normalize(string text)
    {
        var decomposed = text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var builder    = new StringBuilder(decomposed.Length);

        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsWhiteSpace(c) && builder.Length > 0 && builder[builder.Length - 1] == ' ') continue;
            builder.Append(char.IsWhiteSpace(c) ? ' ' : c);
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    public static int Distance(string a, string b)
    {
        var previous = Enumerable.Range(0, b.Length + 1).ToArray();

        for (var i = 1; i <= a.Length; i++)
        {
            var current = new int[b.Length + 1];
            current[0] = i;

            for (var j = 1; j <= b.Length; j++)
            {
                var cost   = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            previous = current;
        }

        return previous[b.Length];
    }
}
