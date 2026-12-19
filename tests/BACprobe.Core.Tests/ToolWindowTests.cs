using System.IO.BACnet;
using BACprobe.Core.Discovery;
using BACprobe.Core.Live;
using BACprobe.Core.ToolWindows;

namespace BACprobe.Core.Tests;

public sealed class ToolWindowTests
{
    private sealed class FakeWindow(string name)
    {
        public override string ToString() => name;
    }

    private static readonly DeviceKey DevA = new(1001, "192.168.1.10:47808");
    private static readonly DeviceKey DevASameNumberOtherAddress = new(1001, "192.168.1.11:47808");
    private static readonly BacnetObjectId Ai1 = new(BacnetObjectTypes.OBJECT_ANALOG_INPUT, 1);
    private static readonly BacnetObjectId Ai2 = new(BacnetObjectTypes.OBJECT_ANALOG_INPUT, 2);

    [Fact]
    public void Every_kind_has_a_scope_and_the_factories_refuse_the_wrong_one()
    {
        foreach (var kind in Enum.GetValues<ToolKind>())
        {
            var made = ToolWindowRules.ScopeOf(kind) switch
            {
                ToolScope.OnePerApp => ToolWindowKey.ForApp(kind),
                ToolScope.OnePerPoint => ToolWindowKey.ForPoint(kind, DevA, Ai1),
                ToolScope.OnePerDevice => ToolWindowKey.ForDevice(kind, DevA),
                _ => ToolWindowKey.ForOpener(kind, ToolWindowKey.WatchListOpener),
            };
            Assert.Equal(kind, made.Kind);
        }
        Assert.Throws<ArgumentException>(() => ToolWindowKey.ForApp(ToolKind.Trend));
        Assert.Throws<ArgumentException>(() => ToolWindowKey.ForPoint(ToolKind.Find, DevA, Ai1));
        Assert.Throws<ArgumentException>(() => ToolWindowKey.ForDevice(ToolKind.Chart, DevA));
        Assert.Throws<ArgumentException>(() => ToolWindowKey.ForOpener(ToolKind.Alarms, "x"));
    }

    [Fact]
    public void The_same_request_is_the_same_key_and_a_different_one_is_not()
    {
        Assert.Equal(ToolWindowKey.ForApp(ToolKind.Alarms), ToolWindowKey.ForApp(ToolKind.Alarms));
        Assert.NotEqual(ToolWindowKey.ForApp(ToolKind.Alarms), ToolWindowKey.ForApp(ToolKind.Find));

        Assert.Equal(ToolWindowKey.ForPoint(ToolKind.LiveTrend, DevA, Ai1), ToolWindowKey.ForPoint(ToolKind.LiveTrend, new DeviceKey(1001, "192.168.1.10:47808"), new BacnetObjectId(BacnetObjectTypes.OBJECT_ANALOG_INPUT, 1)));
        Assert.NotEqual(ToolWindowKey.ForPoint(ToolKind.LiveTrend, DevA, Ai1), ToolWindowKey.ForPoint(ToolKind.LiveTrend, DevA, Ai2));
        // Two devices sharing a number are two devices: their points get their own windows.
        Assert.NotEqual(ToolWindowKey.ForPoint(ToolKind.LiveTrend, DevA, Ai1), ToolWindowKey.ForPoint(ToolKind.LiveTrend, DevASameNumberOtherAddress, Ai1));
        // A live trend and a trend log window of the same point are different windows.
        Assert.NotEqual(ToolWindowKey.ForPoint(ToolKind.LiveTrend, DevA, Ai1), ToolWindowKey.ForPoint(ToolKind.Trend, DevA, Ai1));

        Assert.Equal(ToolWindowKey.ForDevice(ToolKind.DeviceCheck, null), ToolWindowKey.ForDevice(ToolKind.DeviceCheck, null));
        Assert.NotEqual(ToolWindowKey.ForDevice(ToolKind.DeviceCheck, DevA), ToolWindowKey.ForDevice(ToolKind.DeviceCheck, DevASameNumberOtherAddress));
        Assert.NotEqual(ToolWindowKey.ForDevice(ToolKind.DeviceCheck, DevA), ToolWindowKey.ForDevice(ToolKind.DeviceCheck, null));

        Assert.NotEqual(ToolWindowKey.ForOpener(ToolKind.Chart, ToolWindowKey.WatchListOpener), ToolWindowKey.ForOpener(ToolKind.Chart, ToolWindowKey.PointListOpener));
    }

    [Fact]
    public void Only_windows_built_on_the_connection_use_it()
    {
        Assert.True(ToolWindowRules.UsesConnection(ToolKind.Find));
        Assert.True(ToolWindowRules.UsesConnection(ToolKind.Alarms));
        Assert.True(ToolWindowRules.UsesConnection(ToolKind.Watch));
        Assert.True(ToolWindowRules.UsesConnection(ToolKind.Compare));
        Assert.True(ToolWindowRules.UsesConnection(ToolKind.Trend));
        Assert.True(ToolWindowRules.UsesConnection(ToolKind.LiveTrend));
        Assert.True(ToolWindowRules.UsesConnection(ToolKind.DeviceCheck));
        Assert.True(ToolWindowRules.UsesConnection(ToolKind.Chart));
        Assert.False(ToolWindowRules.UsesConnection(ToolKind.BbmdCheck));   // its own socket on the adapter
        Assert.False(ToolWindowRules.UsesConnection(ToolKind.Mstp));        // its own COM port while listening; follows the join
        Assert.False(ToolWindowRules.UsesConnection(ToolKind.Lessons));
        Assert.False(ToolWindowRules.UsesConnection(ToolKind.Shortcuts));
    }

    [Fact]
    public void A_listed_window_is_found_until_it_closes_then_a_new_one_can_open()
    {
        var reg = new ToolWindowRegistry<FakeWindow>();
        var key = ToolWindowKey.ForApp(ToolKind.Alarms);
        Assert.Null(reg.Find(key));
        var first = new FakeWindow("first");
        reg.Add(key, first);
        Assert.Same(first, reg.Find(key));
        Assert.Equal(key, reg.KeyOf(first));

        Assert.True(reg.Forget(first));   // its Closed event
        Assert.Null(reg.Find(key));
        Assert.False(reg.Forget(first));  // a second Closed (or one after a reset) changes nothing

        var second = new FakeWindow("second");
        reg.Add(key, second);
        Assert.Same(second, reg.Find(key));
    }

    [Fact]
    public void A_replaced_window_closing_late_does_not_forget_its_replacement()
    {
        var reg = new ToolWindowRegistry<FakeWindow>();
        var key = ToolWindowKey.ForOpener(ToolKind.Chart, ToolWindowKey.WatchListOpener);
        var old = new FakeWindow("old chart");
        var replacement = new FakeWindow("new chart");
        reg.Add(key, old);
        reg.Add(key, replacement); // the new chart is listed before the old one's Closed event arrives
        Assert.Same(replacement, reg.Find(key));
        Assert.True(reg.Forget(old));
        Assert.Same(replacement, reg.Find(key));
        Assert.Equal(1, reg.Count);
    }

    [Fact]
    public void A_window_whose_key_was_taken_over_still_closes_on_a_reset_and_answers_again_if_the_newer_one_closes()
    {
        var reg = new ToolWindowRegistry<FakeWindow>();
        var forA = ToolWindowKey.ForDevice(ToolKind.DeviceCheck, DevA);
        var older = new FakeWindow("older check");
        var newer = new FakeWindow("newer check");
        reg.Add(forA, older);
        reg.Add(ToolWindowKey.ForDevice(ToolKind.DeviceCheck, null), newer);
        reg.Add(forA, newer); // the blank check was retyped to device A and run
        Assert.Same(newer, reg.Find(forA));
        Assert.Null(reg.Find(ToolWindowKey.ForDevice(ToolKind.DeviceCheck, null)));
        Assert.Equal(2, reg.Count);

        reg.Forget(newer);
        Assert.Same(older, reg.Find(forA));

        reg.Add(forA, newer);
        Assert.Equal(["newer check", "older check"], reg.TakeConnectionBound().Select(w => w.ToString()).Order());
        Assert.Equal(0, reg.Count);
    }

    [Fact]
    public void A_retyped_window_moves_to_its_new_key()
    {
        var reg = new ToolWindowRegistry<FakeWindow>();
        var w = new FakeWindow("check");
        reg.Add(ToolWindowKey.ForDevice(ToolKind.DeviceCheck, DevA), w);
        reg.Add(ToolWindowKey.ForDevice(ToolKind.DeviceCheck, DevASameNumberOtherAddress), w);
        Assert.Equal(1, reg.Count);
        Assert.Null(reg.Find(ToolWindowKey.ForDevice(ToolKind.DeviceCheck, DevA))); // a press for the first device opens a fresh check
        Assert.Same(w, reg.Find(ToolWindowKey.ForDevice(ToolKind.DeviceCheck, DevASameNumberOtherAddress)));
        Assert.Equal(ToolWindowKey.ForDevice(ToolKind.DeviceCheck, DevASameNumberOtherAddress), reg.KeyOf(w));
    }

    [Fact]
    public void A_new_connection_forgets_the_windows_built_on_the_old_one_but_keeps_the_others()
    {
        var reg = new ToolWindowRegistry<FakeWindow>();
        var find = new FakeWindow("find");
        var trend = new FakeWindow("trend");
        var bbmd = new FakeWindow("bbmd");
        var mstp = new FakeWindow("mstp");
        var chart = new FakeWindow("chart");
        reg.Add(ToolWindowKey.ForApp(ToolKind.Find), find);
        reg.Add(ToolWindowKey.ForPoint(ToolKind.LiveTrend, DevA, Ai1), trend);
        reg.Add(ToolWindowKey.ForApp(ToolKind.BbmdCheck), bbmd);
        reg.Add(ToolWindowKey.ForApp(ToolKind.Mstp), mstp);
        reg.Add(ToolWindowKey.ForOpener(ToolKind.Chart, ToolWindowKey.PointListOpener), chart);

        var toClose = reg.TakeConnectionBound();
        Assert.Equal(["chart", "find", "trend"], toClose.Select(w => w.ToString()).Order());
        // Forgotten at once: the next press opens a window on the new connection even while the old one is still closing.
        Assert.Null(reg.Find(ToolWindowKey.ForApp(ToolKind.Find)));
        Assert.Null(reg.Find(ToolWindowKey.ForPoint(ToolKind.LiveTrend, DevA, Ai1)));
        Assert.False(reg.Forget(find)); // its late Closed event
        Assert.Same(bbmd, reg.Find(ToolWindowKey.ForApp(ToolKind.BbmdCheck)));
        Assert.Same(mstp, reg.Find(ToolWindowKey.ForApp(ToolKind.Mstp)));
        Assert.Empty(reg.TakeConnectionBound());
    }

    [Fact]
    public void A_chart_press_reuses_replaces_or_asks()
    {
        int[] none = [], one = [1], oneTwo = [1, 2], twoOne = [2, 1], oneTwoTwo = [1, 2, 2], oneThree = [1, 3], oneTwoThree = [1, 2, 3];
        Assert.Equal(ChartReuseChoice.Open, ChartReuse.Decide(null, 0, oneTwo));
        Assert.Equal(ChartReuseChoice.BringForward, ChartReuse.Decide(oneTwo, 50, twoOne)); // same points, any order
        Assert.Equal(ChartReuseChoice.BringForward, ChartReuse.Decide(oneTwo, 0, oneTwoTwo));
        Assert.Equal(ChartReuseChoice.Replace, ChartReuse.Decide(oneTwo, 0, oneThree));      // nothing to lose
        Assert.Equal(ChartReuseChoice.AskFirst, ChartReuse.Decide(oneTwo, 1, one));          // samples would be lost
        Assert.Equal(ChartReuseChoice.AskFirst, ChartReuse.Decide(oneTwo, 9, oneTwoThree));
        Assert.Equal(ChartReuseChoice.Replace, ChartReuse.Decide(none, 0, one));
        // A chart that stopped getting values (its watch list was refreshed) is never the same chart, even for the same points.
        Assert.Equal(ChartReuseChoice.AskFirst, ChartReuse.Decide(oneTwo, 5, twoOne, openIsCurrent: false));
        Assert.Equal(ChartReuseChoice.Replace, ChartReuse.Decide(oneTwo, 0, oneTwo, openIsCurrent: false));
        Assert.Contains("stopped getting new values", ChartReuse.Question(5, 2, 2, openIsCurrent: false).Body);
        Assert.DoesNotContain("stopped", ChartReuse.Question(5, 2, 2).Body);

        var (headline, body) = ChartReuse.Question(120, 3, 2);
        Assert.Contains("120 samples", headline);
        Assert.Contains("3 points", body);
        Assert.Contains("1 sample?", ChartReuse.Question(1, 1, 2).Headline);
        Assert.Contains("showing 1 point.", ChartReuse.Question(1, 1, 2).Body);
        Assert.Contains("Export", body);
    }

    [Fact]
    public void A_chart_press_tells_points_on_different_devices_apart()
    {
        (DeviceKey, BacnetObjectId)[] open = [(DevA, Ai1)], same = [(DevA, Ai1)], otherDevice = [(DevASameNumberOtherAddress, Ai1)];
        Assert.Equal(ChartReuseChoice.BringForward, ChartReuse.Decide(open, 5, same));
        Assert.Equal(ChartReuseChoice.AskFirst, ChartReuse.Decide(open, 5, otherDevice));
    }

    [Fact]
    public void The_watch_list_says_what_changed_since_a_window_read_it()
    {
        var list = new WatchList();
        list.Add(1001, Ai1, "Zone Temp");
        var shown = list.Items;
        Assert.Null(list.ChangedSince(shown));
        Assert.Null(list.ChangedSince([new WatchEntry(1001, Ai1, "renamed since")])); // the label is not which point it is

        list.Add(1001, Ai2, "Supply Temp");
        list.Add(1002, Ai1, "Zone Temp");
        Assert.Contains("2 point(s) added", list.ChangedSince(shown));
        Assert.Contains("Refresh", list.ChangedSince(shown));

        list.Remove(1001, Ai1);
        var text = list.ChangedSince(shown)!;
        Assert.Contains("2 point(s) added", text);
        Assert.Contains("1 taken off", text);
    }
}
