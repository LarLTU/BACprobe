using System.IO.BACnet;
using BACprobe.Core.Browsing;
using BACprobe.Core.Live;
using BACprobe.Core.Shortcuts;

namespace BACprobe.Core.Tests;

/// <summary>The pure parts behind acting on several selected points at once: watch add/remove, copy text, the Wireshark filter.</summary>
public class MultiSelectTests
{
    private static BacnetObjectId Av(uint i) => new(BacnetObjectTypes.OBJECT_ANALOG_VALUE, i);

    [Fact]
    public void Watch_adds_only_the_missing_points_when_any_are_missing()
    {
        var list = new WatchList();
        list.Add(1001, Av(1), "one");
        var plan = list.PlanBulk(1001, [Av(1), Av(2), Av(3)]);
        Assert.Equal(WatchBulkKind.Add, plan.Kind);
        Assert.Equal([Av(2), Av(3)], plan.Points);
        Assert.Equal(1, plan.AlreadyOn);
        Assert.Equal("Add 2 to watch list", plan.ButtonText);

        var text = list.ApplyBulk(plan, id => $"AV {id.instance}");
        Assert.Equal(3, list.Count);
        Assert.Equal("AV 2", list.Items[1].Label);
        Assert.Contains("Added 2 points on device 1001", text);
        Assert.Contains("1 was already on it", text);
    }

    [Fact]
    public void Watch_removes_them_all_when_every_point_is_already_on_the_list()
    {
        var list = new WatchList();
        list.Add(1001, Av(1), "one");
        list.Add(1001, Av(2), "two");
        list.Add(2002, Av(1), "other device");
        var plan = list.PlanBulk(1001, [Av(1), Av(2)]);
        Assert.Equal(WatchBulkKind.Remove, plan.Kind);
        Assert.Equal("Remove 2 from watch list", plan.ButtonText);
        Assert.Equal("Took 2 points off the watch list (1 point left).", list.ApplyBulk(plan, _ => ""));
        Assert.True(list.Contains(2002, Av(1))); // the same object on another device is another point
    }

    [Fact]
    public void Watch_adds_nothing_when_the_missing_points_do_not_all_fit()
    {
        var list = new WatchList();
        for (uint i = 0; i < WatchList.MaxEntries - 2; i++) list.Add(9, Av(i), "");
        var plan = list.PlanBulk(1001, [Av(1), Av(2), Av(3)]);
        Assert.Equal(WatchBulkKind.NoRoom, plan.Kind);
        Assert.Equal(2, plan.Room);
        var text = list.ApplyBulk(plan, _ => "");
        Assert.Equal(WatchList.MaxEntries - 2, list.Count); // all or nothing
        Assert.Contains("Nothing was added", text);
        Assert.Contains("room for 2 more", text);
        Assert.Contains("Next step", text);
    }

    [Fact]
    public void Watch_counts_a_point_chosen_twice_once()
    {
        var list = new WatchList();
        var plan = list.PlanBulk(1001, [Av(1), Av(1)]);
        Assert.Single(plan.Points);
        list.ApplyBulk(plan, _ => "");
        Assert.Equal(1, list.Count);
    }

    [Fact]
    public void Exactly_full_still_fits()
    {
        var list = new WatchList();
        for (uint i = 0; i < WatchList.MaxEntries - 2; i++) list.Add(9, Av(i), "");
        var plan = list.PlanBulk(1001, [Av(1), Av(2)]);
        Assert.Equal(WatchBulkKind.Add, plan.Kind);
        list.ApplyBulk(plan, _ => "");
        Assert.Equal(WatchList.MaxEntries, list.Count);
    }

    [Fact]
    public void Wireshark_filter_ors_the_objects_of_one_device()
    {
        Assert.Equal(
            "bacnet && ip.addr == 10.1.2.3 && ((bacapp.objectType == 2 && bacapp.instance_number == 7) || (bacapp.objectType == 0 && bacapp.instance_number == 1))",
            QuickCopy.WiresharkFilterForObjects("10.1.2.3:47808", [(2, 7), (0, 1), (2, 7)]));
    }

    [Fact]
    public void Wireshark_filter_for_one_object_is_the_single_point_filter()
    {
        Assert.Equal(QuickCopy.WiresharkFilterForObject("10.1.2.3", 2, 7), QuickCopy.WiresharkFilterForObjects("10.1.2.3", [(2, 7)]));
        Assert.Null(QuickCopy.WiresharkFilterForObjects("MS/TP 12", [(2, 7)]));
        Assert.Null(QuickCopy.WiresharkFilterForObjects("10.1.2.3", []));
    }

    [Fact]
    public void Object_ids_are_written_as_the_cli_takes_them()
    {
        var text = QuickCopy.ObjectIdText(Av(3));
        Assert.True(BacnetNames.TryParseObject(text, out var back));
        Assert.Equal(Av(3), back);
    }

    [Fact]
    public void Table_has_a_header_and_one_tab_separated_row_per_point()
    {
        var points = new[]
        {
            new ObjectSummary { Id = Av(1), Name = "Zone Setpoint", PresentValue = "72.125", Units = "°F", PrioritySlots = [new PrioritySlot(8, "72.125")] },
            new ObjectSummary { Id = new(BacnetObjectTypes.OBJECT_ANALOG_INPUT, 2), Name = "Zone Temp", PresentValue = "-40",
                StatusFlags = BacnetStatusFlags.STATUS_FLAG_OUT_OF_SERVICE },
        };
        var lines = PointTable.TabSeparated(points).Split("\r\n");
        Assert.Equal("Object\tName\tValue\tUnits\tOverride\tStatus", lines[0]);
        var first = lines[1].Split('\t');
        Assert.Equal(["AV 1", "Zone Setpoint", "72.125", "°F", "P8 Manual Operator", ""], first); // full precision, units apart
        var second = lines[2].Split('\t');
        Assert.Equal("-40", second[2]); // a plain number stays a number
        Assert.Equal("Out of service", second[5]);
        Assert.Equal("", lines[3]); // ends with a line break, so a paste ends on the last row
        Assert.Equal(4, lines.Length);
    }

    [Fact]
    public void Device_text_cannot_shift_columns_add_rows_or_run_a_formula()
    {
        var evil = new ObjectSummary { Id = Av(1), Name = "=HYPERLINK(\"x\")\tfake\r\nrow", Description = "", PresentValue = "1" };
        var lines = PointTable.TabSeparated([evil]).Split("\r\n");
        Assert.Equal(3, lines.Length);
        var cells = lines[1].Split('\t');
        Assert.Equal(PointTable.Columns.Count, cells.Length);
        Assert.StartsWith("\"'=", cells[1]); // guarded against the formula, and quoted because of the quotes inside
        Assert.Equal("a b c", PointTable.Lines(["a\tb\nc"]));
        // An unpaired quote would make Excel read on past the tab and line end: the cell is quoted instead.
        Assert.Equal("\"\"\"Zone 1\"", PointTable.Cell("\"Zone 1"));
        Assert.Equal("\"say \"\"hi\"\"\"", PointTable.Cell("say \"hi\""));
        Assert.Equal("Zone 1", PointTable.Cell("Zone 1"));
        // A quoted formula ("=1+1" with the quotes) comes back as quoted text starting with a quote, never as "=1+1" to run.
        Assert.Equal("\"\"\"=1+1\"\"\"", PointTable.Cell("\"=1+1\""));
        Assert.Equal("x\r\ny", PointTable.Lines(["x", "y"]));
    }

    [Fact]
    public void Select_all_is_a_point_list_key_and_not_a_window_key()
    {
        var all = ShortcutTable.For(ShortcutAction.SelectAllPoints);
        Assert.Equal(ShortcutScope.PointList, all.Scope);
        Assert.Equal("Ctrl+A", all.Keys.Text);
        // Ctrl+A stays a text-box key everywhere else: no main-window binding may take it from a filter box.
        Assert.DoesNotContain(ShortcutTable.All, s => s.Scope == ShortcutScope.MainWindow && s.Keys == all.Keys);
    }
}
