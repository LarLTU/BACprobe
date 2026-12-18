namespace BACprobe.Core.Search;

/// <summary>
/// The filter box over a list (devices, points, properties, watch list, alarms, compare results, write log, network findings):
/// the same word rules as Find (<see cref="PointSearch"/>). Every word must appear in at least one of the row's fields,
/// case-insensitive, with "-", "_" and ":" read as spaces, so "zone-temp" finds "Zone_Temp" and "av:3" (the CLI's and Copy object
/// ID's form) finds "AV 3"; a "quoted phrase" must appear as
/// written inside ONE field. Words can match different fields: "ahu 1001" finds device 1001 named AHU-1. There is no scoring
/// and no <c>is:</c> filter here: a list keeps its own order, and "is:fault" is just text.
/// </summary>
public sealed class TextFilter
{
    // Fields are joined with a character no normalized word contains, so a phrase cannot match across two fields.
    private const char FieldBreak = '\n';

    public static readonly TextFilter Empty = new([]);

    private TextFilter(IReadOnlyList<string> words) => Words = words;

    /// <summary>The words (and phrases) to find, normalized. Empty: everything matches.</summary>
    public IReadOnlyList<string> Words { get; }

    public bool IsEmpty => Words.Count == 0;

    public static TextFilter Parse(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return Empty;
        var words = PointSearch.Tokens(query)
            .Select(t => Normalize(t).Trim())
            .Where(w => w.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return words.Count == 0 ? Empty : new TextFilter(words);
    }

    /// <summary>True when every word appears in one of the fields (null fields are skipped).</summary>
    public bool Matches(params string?[] fields) => Matches((IEnumerable<string?>)fields);

    public bool Matches(IEnumerable<string?> fields)
    {
        if (IsEmpty) return true;
        var all = string.Join(FieldBreak, fields.Where(f => !string.IsNullOrEmpty(f)).Select(Normalize));
        foreach (var w in Words)
            if (!all.Contains(w, StringComparison.Ordinal)) return false;
        return true;
    }

    // Find's normalization, plus ":" as a space, and line breaks as spaces so a pasted multi-line phrase still filters and a field
    // with a line break in it cannot look like two fields. The same mapping on both sides only ever adds matches.
    private static string Normalize(string? s) =>
        PointSearch.Normalize(s).Replace(':', ' ').Replace('\r', ' ').Replace(FieldBreak, ' ');

    /// <summary>Two queries that find the same rows ("zone  temp" and "Zone temp "): no need to filter the list again.</summary>
    public bool SameAs(TextFilter other) => Words.SequenceEqual(other.Words, StringComparer.Ordinal);

    /// <summary>
    /// The count beside a filter box: "12 of 340" while a filter is on, nothing while the list is unfiltered. When nothing matches
    /// the box says so in words instead (see <see cref="NoMatches"/>), so this is only the number.
    /// </summary>
    public static string CountText(int shown, int total, bool filtering) => filtering ? $"{shown} of {total}" : "";

    /// <summary>The text filter is on, the list has rows, and none of them match: time to say so and offer to clear it.</summary>
    public static bool NoMatches(int shown, int total, bool textFiltering) => textFiltering && total > 0 && shown == 0;

    public const string NoMatchesText = "No matches.";
    public const string ClearText = "Clear the filter";
}
