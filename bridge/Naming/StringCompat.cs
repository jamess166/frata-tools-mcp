namespace FrataToolsMcpBridge.Naming;

/// <summary>string.Contains overloads missing on .NET Framework 4.8 (Revit 2022-2024). On newer targets the instance methods win.</summary>
internal static class StringCompat
{
    public static bool Contains(this string text, char value) => text.IndexOf(value) >= 0;

    public static bool Contains(this string text, string value, StringComparison comparison) =>
        text.IndexOf(value, comparison) >= 0;
}
