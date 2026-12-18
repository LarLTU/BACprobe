using BACprobe.Core.Display;

namespace BACprobe.Core.Tests;

public class ColourContrastTests
{
    [Theory]
    [InlineData("#FFF", 255, 255, 255, 255)]
    [InlineData("#8000", 0, 0, 0, 0x88)]
    [InlineData("#B91C1C", 0xB9, 0x1C, 0x1C, 255)]
    [InlineData("#33000000", 0, 0, 0, 0x33)]
    [InlineData(" #1e3e60 ", 0x1E, 0x3E, 0x60, 255)]
    public void Parses_the_XAML_colour_forms(string text, int r, int g, int b, int a) =>
        Assert.Equal(new Rgba((byte)r, (byte)g, (byte)b, (byte)a), Rgba.Parse(text));

    [Theory]
    [InlineData("")]
    [InlineData("B91C1C")]
    [InlineData("#B91C1")]
    [InlineData("#GG0000")]
    [InlineData("Red")]
    public void Rejects_anything_else(string text) => Assert.False(Rgba.TryParse(text, out _));

    [Fact]
    public void Black_on_white_is_21_and_a_colour_on_itself_is_1()
    {
        Assert.Equal(21, ColourContrast.Ratio(Rgba.Parse("#000000"), Rgba.Parse("#FFFFFF")), 6);
        Assert.Equal(21, ColourContrast.Ratio(Rgba.Parse("#FFFFFF"), Rgba.Parse("#000000")), 6);
        Assert.Equal(1, ColourContrast.Ratio(Rgba.Parse("#B91C1C"), Rgba.Parse("#B91C1C")), 6);
    }

    [Fact]
    public void Matches_the_well_known_WCAG_threshold_greys()
    {
        // #767676 is the lightest grey that passes AA on white; #777777 just fails.
        Assert.Equal(4.54, ColourContrast.Ratio(Rgba.Parse("#767676"), Rgba.Parse("#FFFFFF")), 2);
        Assert.Equal(4.48, ColourContrast.Ratio(Rgba.Parse("#777777"), Rgba.Parse("#FFFFFF")), 2);
    }

    [Fact]
    public void A_translucent_brush_is_judged_by_what_it_looks_like_over_its_background()
    {
        Assert.Equal(Rgba.Parse("#7F7F7F"), ColourContrast.Over(Rgba.Parse("#80000000"), Rgba.Parse("#FFFFFF")));
        Assert.Equal(Rgba.Parse("#202020"), ColourContrast.Over(Rgba.Parse("#00FFFFFF"), Rgba.Parse("#202020")));
        Assert.Equal(Rgba.Parse("#B91C1C"), ColourContrast.Over(Rgba.Parse("#B91C1C"), Rgba.Parse("#FFFFFF")));
        Assert.Throws<ArgumentException>(() => ColourContrast.Luminance(Rgba.Parse("#80000000")));
    }

    [Fact]
    public void Lab_of_white_and_black()
    {
        var (l, a, b) = ColourContrast.Lab(Rgba.Parse("#FFFFFF"));
        Assert.Equal(100, l, 2);
        Assert.Equal(0, a, 2);
        Assert.Equal(0, b, 2);
        Assert.Equal(0, ColourContrast.Lab(Rgba.Parse("#000000")).L, 6);
    }

    [Theory]
    // Test data from Sharma, Wu and Dalal, "The CIEDE2000 color-difference formula" (2005), table 1: pairs 1, 7 and 17.
    [InlineData(50, 2.6772, -79.7751, 50, 0, -82.7485, 2.0425)]
    [InlineData(50, 0, 0, 50, -1, 2, 2.3669)]
    [InlineData(50, 2.5, 0, 73, 25, -18, 27.1492)]
    public void CIEDE2000_matches_the_published_test_pairs(double l1, double a1, double b1, double l2, double a2, double b2, double expected)
    {
        Assert.Equal(expected, ColourContrast.DeltaE2000((l1, a1, b1), (l2, a2, b2)), 3);
        Assert.Equal(expected, ColourContrast.DeltaE2000((l2, a2, b2), (l1, a1, b1)), 3);
    }

    [Fact]
    public void The_same_colour_is_no_difference()
    {
        Assert.Equal(0, ColourContrast.DeltaE2000(Rgba.Parse("#6A35C9"), Rgba.Parse("#6A35C9")), 6);
    }
}
