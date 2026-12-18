using System.Globalization;
using System.Text.RegularExpressions;

namespace BACprobe.Core.Browsing;

/// <summary>
/// Numbers as text. Values are kept at the device's full precision (summaries, live values, job files, exports); only what is put on
/// screen in lists and sentences is rounded, with <see cref="ForDisplay"/>. Pure.
/// </summary>
public static partial class NumberText
{
    /// <summary>A REAL exactly as the device sent it: the shortest text that reads back as the same float (72.125 stays 72.125).</summary>
    public static string Full(float value) => Plain(value.ToString(CultureInfo.InvariantCulture), value);

    /// <summary>A DOUBLE exactly as the device sent it (shortest round-trip text).</summary>
    public static string Full(double value) => Plain(value.ToString(CultureInfo.InvariantCulture), value);

    // Prefer 0.00001 to 1E-05 where a decimal can hold it exactly as printed: easier to read, and every spreadsheet takes it as a number.
    private static string Plain(string shortest, double value)
    {
        if (!shortest.Contains('E') || !double.IsFinite(value) || Math.Abs(value) is > 1e20 or < 1e-20) return shortest;
        var asDecimal = decimal.Parse(shortest, NumberStyles.Float, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
        return asDecimal;
    }

    /// <summary>
    /// Strictly a number as BACprobe writes one (invariant culture): optional leading minus, digits, optional decimal point and digits,
    /// optional exponent. Nothing else at all, so "-1+cmd" or "-2,3" is not one.
    /// </summary>
    public static bool IsPlainNumber(string text) => PlainNumber().IsMatch(text);

    [GeneratedRegex(@"\A-?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex PlainNumber();

    /// <summary>
    /// A value as shown in lists: numbers with a fraction get 2 decimals (72.125 shows as 72.13), but a small one keeps 3 significant
    /// digits (0.004217 shows as 0.00422) so it never collapses to 0. Whole numbers and anything that is not a plain number
    /// (state names, "Active", errors) come back unchanged.
    /// </summary>
    public static string ForDisplay(string? text)
    {
        if (string.IsNullOrEmpty(text) || !IsPlainNumber(text) || !text.AsSpan().ContainsAny('.', 'e', 'E')) return text ?? "";
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v)) return text;
        var abs = Math.Abs(v);
        var decimals = abs is 0 or >= 1 ? 2 : Math.Clamp(2 - (int)Math.Floor(Math.Log10(abs)), 2, 15);
        var rounded = Math.Round(v, decimals, MidpointRounding.AwayFromZero);
        if (rounded == 0) rounded = 0; // no "-0"
        return rounded.ToString("0." + new string('#', decimals), CultureInfo.InvariantCulture);
    }
}
