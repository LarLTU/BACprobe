using BACprobe.Core.Display;

namespace BACprobe.Core.Tests;

public class ScreenFitTests
{
    // A 1366x728 laptop work area, and a 1920x1040 monitor to its right.
    private static readonly ScreenRect Laptop = new(0, 0, 1366, 728);
    private static readonly ScreenRect Second = new(1366, 0, 1920, 1040);

    [Fact]
    public void A_window_on_the_second_monitor_stays_there()
    {
        var window = new ScreenRect(1800, 200, 900, 600);
        Assert.Equal((1800, 200), ScreenFit.KeepInside(window, Second));
    }

    [Fact]
    public void A_window_past_the_right_or_bottom_edge_is_pulled_back_onto_that_monitor()
    {
        var window = new ScreenRect(2900, 800, 900, 600);
        Assert.Equal((3286 - 900, 1040 - 600), ScreenFit.KeepInside(window, Second));
    }

    [Fact]
    public void A_window_left_of_or_above_the_area_is_moved_in()
    {
        Assert.Equal((1366, 0), ScreenFit.KeepInside(new ScreenRect(1200, -50, 800, 500), Second));
    }

    [Fact]
    public void A_window_bigger_than_the_area_keeps_its_title_bar_on_screen()
    {
        Assert.Equal((0, 0), ScreenFit.KeepInside(new ScreenRect(100, 100, 2000, 900), Laptop));
    }

    [Fact]
    public void Sizes_are_capped_at_a_share_of_the_area_and_size_to_content_is_kept()
    {
        Assert.Equal(728 * ScreenFit.Share, ScreenFit.Fit(900, 728), 6);
        Assert.Equal(600, ScreenFit.Fit(600, 728));
        Assert.True(double.IsNaN(ScreenFit.Fit(double.NaN, 728)));
    }
}
