using System.Text.RegularExpressions;
using System.Xml.Linq;
using BACprobe.Core.Browsing;
using BACprobe.Core.Display;

namespace BACprobe.Core.Tests;

/// <summary>
/// Reads src/BACprobe.App/Themes/Light.xaml and Dark.xaml (as text, no WPF) and checks every meaning colour against every surface it
/// can be drawn on, so a colour change that makes something unreadable, or two meanings look alike, fails here instead of in the field.
/// The Fluent theme's own surfaces are not in our files; their values are below, read from PresentationFramework.Fluent on .NET 10
/// (light / dark). If Fluent changes them, update these and re-run.
/// </summary>
public class ThemeColourTests
{
    private const double MinimumMeaningDifference = 18; // CIEDE2000; about 2 is "just noticeable"

    private sealed record Surface(string Name, string Colour, string? Over = null);

    // What Fluent draws under our text. A translucent brush is blended over the window base (or the brush named in Over). Read from
    // Microsoft.WindowsDesktop.App 10.0.16: the DataGrid's and ListBox's Background, the theme's list and tree item brushes, and the
    // Button brushes (the pre-flight and network-check labels are buttons with meaning-coloured text). A TreeView is transparent.
    private static readonly Surface[] FluentLight =
    [
        new("window (SolidBackgroundFillColorBase, the Mica fallback)", "#F3F3F3"),
        new("WindowBackground", "#FAFAFA"),
        new("SolidBackgroundFillColorSecondary", "#EEEEEE"),
        new("SolidBackgroundFillColorTertiary (drop-downs)", "#F9F9F9"),
        new("white", "#FFFFFF"),
        new("DataGrid background", "#B3FFFFFF"),
        new("ListBoxBackground", "#F2F2F2"),
        new("tooltip", "#F9F9F9"),
        new("list item hover", "#0F000000"),
        new("tree item hover / selected", "#09000000"),
        new("button", "#B3FFFFFF"),
        new("button hover", "#80F9F9F9"),
        new("button pressed", "#4DF9F9F9"),
    ];

    private static readonly Surface[] FluentDark =
    [
        new("window (SolidBackgroundFillColorBase, the Mica fallback)", "#202020"),
        new("SolidBackgroundFillColorSecondary", "#1C1C1C"),
        new("SolidBackgroundFillColorTertiary (drop-downs)", "#282828"),
        new("SolidBackgroundFillColorQuarternary", "#2C2C2C"),
        new("DataGrid background", "#0FFFFFFF"),
        new("ListBoxBackground", "#0DFFFFFF"),
        new("tooltip", "#2C2C2C"),
        new("list item hover", "#0BFFFFFF"),
        new("tree item hover / selected", "#0FFFFFFF"),
        new("button", "#0FFFFFFF"),
        new("button hover", "#15FFFFFF"),
        new("button pressed", "#08FFFFFF"),
    ];

    private static readonly string FluentTextLight = "#E4000000"; // TextFillColorPrimary
    private static readonly string FluentTextDark = "#FFFFFF";

    // Our own brushes that meaning colours are drawn on (text sits on them; borders in the meaning colours frame the banners).
    private static readonly string[] OurSurfaces =
        ["PaneHeaderBrush", "SuccessBackgroundBrush", "WarningBackgroundBrush", "DangerBackgroundBrush", "DataGridRowSelectedBackgroundThemeBrush"];

    // Keys Fluent's own templates read (we override them), so nothing in the app names them.
    private static readonly string[] FluentKeys =
    [
        "DataGridRowSelectedBackgroundThemeBrush", "DataGridRowSelectedForegroundThemeBrush", "ListBoxItemSelectedBackgroundThemeBrush",
        "ListBoxItemSelectedBackgroundPointerOverThemeBrush", "ListBoxItemSelectedBackgroundPressedThemeBrush", "ListBoxItemSelectedForegroundThemeBrush",
    ];

    public static TheoryData<string> Themes => new() { "Light", "Dark" };

    [Fact]
    public void Both_themes_define_the_same_brushes()
    {
        var light = Brushes("Light").Keys.Order().ToArray();
        var dark = Brushes("Dark").Keys.Order().ToArray();
        Assert.Equal(light, dark);
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void Every_meaning_has_a_brush(string theme)
    {
        var brushes = Brushes(theme);
        foreach (var m in Meanings.Coloured) Assert.True(brushes.ContainsKey(Meanings.BrushKey(m)!), $"{theme}.xaml has no {Meanings.BrushKey(m)}");
    }

    [Fact]
    public void Every_brush_is_used()
    {
        var app = Path.Combine(RepoRoot(), "src", "BACprobe.App");
        var text = string.Join("\n", Directory.EnumerateFiles(app, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".xaml", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
                        && !f.Contains(Path.DirectorySeparatorChar + "Themes" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                        && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                        && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Select(File.ReadAllText));
        // A mention in a comment does not count.
        text = Regex.Replace(text, "<!--.*?-->", "", RegexOptions.Singleline);
        text = Regex.Replace(text, @"^\s*///?.*$", "", RegexOptions.Multiline);
        // Meanings that reach a brush only through app:MeaningColour.Of (no key named in the app): what Meanings.ForPoint can return.
        var dynamicKeys = new HashSet<string>();
        if (text.Contains("MeaningColour.Of", StringComparison.Ordinal))
            foreach (var kind in Enum.GetValues<PointProblemKind>().Cast<PointProblemKind?>().Append(null))
                foreach (var overridden in new[] { false, true })
                {
                    var p = new ObjectSummary { Id = new(System.IO.BACnet.BacnetObjectTypes.OBJECT_ANALOG_VALUE, 1), StatusFlags = FlagsFor(kind) };
                    if (overridden) { p.PrioritySlots = [new PrioritySlot(8, "1")]; p.PriorityArrayRead = true; }
                    if (Meanings.BrushKey(Meanings.ForPoint(p)) is { } key) dynamicKeys.Add(key);
                }
        var unused = Brushes("Light").Keys
            .Where(k => !dynamicKeys.Contains(k) && !FluentKeys.Contains(k) && !Regex.IsMatch(text, $@"\b{Regex.Escape(k)}\b"))
            .ToList();
        Assert.True(unused.Count == 0, "Never used, so remove them from both themes: " + string.Join(", ", unused));
    }

    private static System.IO.BACnet.BacnetStatusFlags FlagsFor(PointProblemKind? kind) => kind switch
    {
        PointProblemKind.Fault => System.IO.BACnet.BacnetStatusFlags.STATUS_FLAG_FAULT,
        PointProblemKind.Alarm => System.IO.BACnet.BacnetStatusFlags.STATUS_FLAG_IN_ALARM,
        PointProblemKind.OutOfService => System.IO.BACnet.BacnetStatusFlags.STATUS_FLAG_OUT_OF_SERVICE,
        _ => 0,
    };

    [Theory]
    [MemberData(nameof(Themes))]
    public void Every_meaning_colour_reads_on_every_surface(string theme)
    {
        var brushes = Brushes(theme);
        var failures = new List<string>();
        foreach (var m in Meanings.Coloured)
        {
            var fg = brushes[Meanings.BrushKey(m)!];
            foreach (var (name, bg) in Surfaces(theme, brushes))
            {
                var ratio = ColourContrast.Ratio(fg, bg);
                if (ratio < ColourContrast.MinimumTextRatio) failures.Add($"{m} {fg} on {name} {bg}: {ratio:0.00}");
            }
        }
        Assert.True(failures.Count == 0, $"{theme}: below 4.5:1:\n" + string.Join("\n", failures));
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void Selected_rows_and_items_keep_their_text_readable(string theme)
    {
        var brushes = Brushes(theme);
        var pairs = new (string Fg, string Bg)[]
        {
            ("DataGridRowSelectedForegroundThemeBrush", "DataGridRowSelectedBackgroundThemeBrush"),
            ("ListBoxItemSelectedForegroundThemeBrush", "ListBoxItemSelectedBackgroundThemeBrush"),
            ("ListBoxItemSelectedForegroundThemeBrush", "ListBoxItemSelectedBackgroundPointerOverThemeBrush"),
            ("ListBoxItemSelectedForegroundThemeBrush", "ListBoxItemSelectedBackgroundPressedThemeBrush"),
        };
        var window = Rgba.Parse(Fluent(theme)[0].Colour);
        foreach (var (fg, bg) in pairs)
        {
            var ratio = ColourContrast.Ratio(ColourContrast.Over(brushes[fg], window), ColourContrast.Over(brushes[bg], window));
            Assert.True(ratio >= ColourContrast.MinimumTextRatio, $"{theme}: {fg} on {bg} is {ratio:0.00}");
        }
    }

    // ListBox items (the device list, drop-down lists) show plain text only, never a meaning colour, so their selected hover and
    // pressed colours are checked above against the selected-item text and are not in Surfaces.

    [Theory]
    [MemberData(nameof(Themes))]
    public void A_selected_row_stands_out_from_the_rows_around_it(string theme)
    {
        // Dark enough (light theme) or light enough (dark theme) for meaning colours is not all: the tech must still see which row is picked.
        const double minimum = 1.25; // the light theme's stock selection, #CCE4F7 on the grid, is 1.27
        var brushes = Brushes(theme);
        var window = Rgba.Parse(Fluent(theme)[0].Colour);
        // Each selection against the background of its own control: a grid row against the grid, a list item against the list.
        foreach (var (key, surface) in new[] { ("DataGridRowSelectedBackgroundThemeBrush", "DataGrid background"), ("ListBoxItemSelectedBackgroundThemeBrush", "ListBoxBackground") })
        {
            var under = ColourContrast.Over(Rgba.Parse(Fluent(theme).Single(s => s.Name == surface).Colour), window);
            var ratio = ColourContrast.Ratio(ColourContrast.Over(brushes[key], window), under);
            Assert.True(ratio >= minimum, $"{theme}: {key} is only {ratio:0.00}:1 against an unselected item ({surface})");
        }
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void Plain_text_reads_on_our_own_backgrounds(string theme)
    {
        var brushes = Brushes(theme);
        var window = Rgba.Parse(Fluent(theme)[0].Colour);
        foreach (var key in OurSurfaces.Where(k => !k.StartsWith("DataGridRow", StringComparison.Ordinal)))
        {
            var bg = ColourContrast.Over(brushes[key], window);
            var text = ColourContrast.Over(Rgba.Parse(theme == "Light" ? FluentTextLight : FluentTextDark), bg);
            var ratio = ColourContrast.Ratio(text, bg);
            Assert.True(ratio >= ColourContrast.MinimumTextRatio, $"{theme}: text on {key} is {ratio:0.00}");
        }
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void The_meaning_colours_do_not_look_alike(string theme)
    {
        var brushes = Brushes(theme);
        var coloured = Meanings.Coloured;
        var failures = new List<string>();
        for (var i = 0; i < coloured.Count; i++)
            for (var j = i + 1; j < coloured.Count; j++)
            {
                var (a, b) = (brushes[Meanings.BrushKey(coloured[i])!], brushes[Meanings.BrushKey(coloured[j])!]);
                var d = ColourContrast.DeltaE2000(a, b);
                if (d < MinimumMeaningDifference) failures.Add($"{coloured[i]} {a} and {coloured[j]} {b}: {d:0.0}");
            }
        Assert.True(failures.Count == 0, $"{theme}: too alike (CIEDE2000 under {MinimumMeaningDifference}):\n" + string.Join("\n", failures));
    }

    private static Surface[] Fluent(string theme) => theme == "Light" ? FluentLight : FluentDark;

    /// <summary>Every surface of the theme, as the opaque colour it ends up on screen.</summary>
    private static IEnumerable<(string Name, Rgba Colour)> Surfaces(string theme, IReadOnlyDictionary<string, Rgba> brushes)
    {
        var fluent = Fluent(theme);
        var window = Rgba.Parse(fluent[0].Colour);
        foreach (var s in fluent)
        {
            var under = s.Over is null ? window : ColourContrast.Over(Rgba.Parse(s.Over), window);
            yield return (s.Name, ColourContrast.Over(Rgba.Parse(s.Colour), under));
        }
        foreach (var key in OurSurfaces) yield return (key, ColourContrast.Over(brushes[key], window));
    }

    private static readonly Dictionary<string, IReadOnlyDictionary<string, Rgba>> Cache = [];

    /// <summary>The SolidColorBrush entries of Themes/{theme}.xaml: key to colour.</summary>
    private static IReadOnlyDictionary<string, Rgba> Brushes(string theme)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(theme, out var cached)) return cached;
            var path = Path.Combine(RepoRoot(), "src", "BACprobe.App", "Themes", theme + ".xaml");
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var result = XDocument.Load(path).Root!.Elements()
                .Where(e => e.Name.LocalName == "SolidColorBrush")
                .ToDictionary(e => (string)e.Attribute(x + "Key")!, e => Rgba.Parse((string)e.Attribute("Color")!));
            Cache[theme] = result;
            return result;
        }
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "BACprobe.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Could not find the repository (BACprobe.slnx) above " + AppContext.BaseDirectory);
    }
}
