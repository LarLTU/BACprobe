using BACprobe.Core.Export;

namespace BACprobe.Core.Browsing;

/// <summary>
/// Several points as text for the clipboard: a tab-separated table that pastes into Excel as columns, or plain lines (names,
/// object IDs). Pure, so it can be tested. Text from devices is untrusted: a tab or line break inside a name would shift the
/// columns or start a new row, so they become spaces, and a cell Excel would run as a formula is neutralised as in CSV exports.
/// </summary>
public static class PointTable
{
    public static IReadOnlyList<string> Columns { get; } = ["Object", "Name", "Value", "Units", "Override", "Status"];

    /// <summary>
    /// A header row and one row per point, in the order given, with Windows line ends. The value is at full precision with its
    /// state name (as the properties panel shows it), and the units are a column of their own, so a number stays a number in Excel.
    /// </summary>
    public static string TabSeparated(IEnumerable<ObjectSummary> points)
    {
        var lines = new List<string> { string.Join('\t', Columns) };
        foreach (var p in points)
            lines.Add(string.Join('\t', new[]
            {
                $"{BacnetNames.ObjectTypeShort(p.Id.type)} {p.Id.instance}",
                p.Name ?? "",
                p.FullValue,
                p.Units ?? "",
                p.OverrideText,
                p.ProblemText,
            }.Select(Cell)));
        return string.Join("\r\n", lines) + "\r\n";
    }

    /// <summary>One line per item (names, values, object IDs), each flattened to one line.</summary>
    public static string Lines(IEnumerable<string?> items) => string.Join("\r\n", items.Select(i => OneLine(i ?? "")));

    /// <summary>
    /// A cell: on one line, no tabs, no control characters, and not a formula. A cell with a double quote in it is quoted (inner
    /// quotes doubled): Excel reads a pasted cell that starts with a quote as a quoted field, so an unpaired one would swallow
    /// the tabs and line ends after it and shift every column and row that follows.
    /// </summary>
    public static string Cell(string? text)
    {
        var cell = CsvWriter.SafeText(OneLine(text ?? ""));
        return cell.Contains('"') ? "\"" + cell.Replace("\"", "\"\"") + "\"" : cell;
    }

    // Line and paragraph separators (U+2028, U+2029) end a line in some programs too.
    private static readonly char[] Breaks = ['\t', '\r', '\n', (char)0x2028, (char)0x2029];

    private static string OneLine(string text)
    {
        if (text.IndexOfAny(Breaks) < 0) return CsvWriter.StripControl(text).Trim();
        var flat = text.Replace("\r\n", " ");
        foreach (var c in Breaks) flat = flat.Replace(c, ' ');
        return CsvWriter.StripControl(flat).Trim();
    }
}
