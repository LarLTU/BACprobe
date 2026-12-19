using BACprobe.Core.Display;
using BACprobe.Core.Shortcuts;

namespace BACprobe.Core.Tests;

public class EmptyListTextTests
{
    [Fact]
    public void A_list_with_rows_says_nothing()
    {
        Assert.Equal("", EmptyListText.Find(hasQuery: true, results: 3, pointsSearched: 50, unreadDevices: 2, askedNetwork: false));
        Assert.Equal("", EmptyListText.Watch(1));
        Assert.Equal("", EmptyListText.Compare(3, CompareStage.Compared, compared: 40, listed: 2, differencesOnly: true));
        Assert.Equal("", EmptyListText.Alarms(reading: false, failed: false, devicesAnswered: 3, devicesWithErrors: 0, events: 2, listed: 2));
    }

    [Fact]
    public void Find_tells_apart_before_a_search_no_match_and_no_points_read()
    {
        Assert.StartsWith("Type in the box above", EmptyListText.Find(false, 0, 50, 0, false));
        Assert.StartsWith("No points match", EmptyListText.Find(true, 0, 50, 0, false));
        Assert.StartsWith("No points have been read yet", EmptyListText.Find(false, 0, 0, 3, false));
        Assert.StartsWith("No device answered the Who-Has", EmptyListText.Find(true, 0, 50, 0, askedNetwork: true));
    }

    [Fact]
    public void Find_with_words_but_no_points_read_says_to_read_them_not_to_retype()
    {
        Assert.StartsWith("No points have been read yet", EmptyListText.Find(true, 0, 0, 3, false));
    }

    [Fact]
    public void Find_while_reading_all_devices_does_not_name_the_disabled_button()
    {
        var text = EmptyListText.Find(false, 0, 0, 3, false, readingAll: true);
        Assert.StartsWith("Reading every device's points", text);
        Assert.DoesNotContain("press Read all devices", text);
    }

    [Fact]
    public void Find_from_a_saved_job_says_scan_not_Read_all_devices()
    {
        Assert.StartsWith("This saved job holds no points", EmptyListText.Find(false, 0, 0, 3, false, offline: true));
        var some = EmptyListText.Find(true, 0, 50, 2, false, offline: true);
        Assert.Contains("2 device(s) have no points saved in this job: Scan to read them.", some);
        Assert.DoesNotContain("Read all devices", some);
        Assert.Equal("", EmptyListText.UnreadHint(0, offline: true));
    }

    [Fact]
    public void Find_names_Read_all_devices_only_while_devices_are_unread()
    {
        Assert.Contains("2 device(s) have not been read yet", EmptyListText.Find(true, 0, 50, 2, false));
        Assert.DoesNotContain("Read all devices", EmptyListText.Find(true, 0, 50, 0, false));
    }

    [Fact]
    public void Watch_names_the_button_and_its_shortcut_from_the_table()
    {
        var text = EmptyListText.Watch(0);
        Assert.StartsWith("No points on the watch list.", text);
        Assert.Contains($"press Watch ({ShortcutTable.KeysFor(ShortcutAction.WatchPoint)})", text);
    }

    [Fact]
    public void Compare_says_what_to_do_at_each_stage()
    {
        Assert.StartsWith("Compare needs two devices", EmptyListText.Compare(1, CompareStage.NotCompared, 0, 0, true));
        Assert.StartsWith("Pick device A and device B", EmptyListText.Compare(3, CompareStage.NotCompared, 0, 0, true));
        Assert.StartsWith("Reading both devices", EmptyListText.Compare(3, CompareStage.Reading, 0, 0, true));
        Assert.StartsWith("Nothing to show", EmptyListText.Compare(3, CompareStage.Failed, 0, 0, true));
        Assert.StartsWith("Neither device listed any points", EmptyListText.Compare(3, CompareStage.Compared, 0, 0, false));
    }

    [Fact]
    public void Compare_with_no_differences_points_at_the_tick_box_that_hides_the_rest()
    {
        var text = EmptyListText.Compare(2, CompareStage.Compared, compared: 40, listed: 0, differencesOnly: true);
        Assert.StartsWith("No differences", text);
        Assert.Contains("Untick Differences only", text);
    }

    [Fact]
    public void Compare_never_calls_set_aside_live_inputs_the_same()
    {
        var hidden = EmptyListText.Compare(2, CompareStage.Compared, compared: 40, listed: 0, differencesOnly: true, setAside: 2);
        Assert.StartsWith("Only live inputs differ (2 set aside)", hidden);
        Assert.DoesNotContain("the same", hidden);
        Assert.Contains("Untick Set aside live inputs", hidden);

        var allLive = EmptyListText.Compare(2, CompareStage.Compared, compared: 2, listed: 0, differencesOnly: false, setAside: 2);
        Assert.Contains("Untick Set aside live inputs", allLive);
    }

    [Fact]
    public void Alarms_with_some_devices_unasked_does_not_claim_there_are_none()
    {
        var text = EmptyListText.Alarms(false, false, devicesAnswered: 2, devicesWithErrors: 1, events: 0, listed: 0);
        Assert.Contains("1 could not be asked", text);
        Assert.DoesNotContain("no device reports", text);
    }

    [Fact]
    public void Alarms_tells_apart_reading_none_all_acknowledged_and_unreadable()
    {
        Assert.StartsWith("Asking the devices", EmptyListText.Alarms(true, false, 0, 0, 0, 0));
        Assert.StartsWith("Nothing to list", EmptyListText.Alarms(false, false, 3, 0, 0, 0));
        Assert.StartsWith("No alarm here is waiting to be acknowledged", EmptyListText.Alarms(false, false, 3, 0, events: 2, listed: 0));
        Assert.StartsWith("No device could be asked", EmptyListText.Alarms(false, false, 0, 3, 0, 0));
        Assert.StartsWith("The alarms could not be read", EmptyListText.Alarms(false, true, 0, 0, 0, 0));
    }

    [Fact]
    public void Alarms_says_nothing_before_the_first_read_has_asked_anyone()
    {
        Assert.Equal("", EmptyListText.Alarms(false, false, 0, 0, 0, 0));
    }

    [Fact]
    public void Every_text_is_one_sentence_or_more_ending_in_a_full_stop()
    {
        var texts = new[]
        {
            EmptyListText.Find(false, 0, 50, 2, false), EmptyListText.Find(true, 0, 50, 2, false), EmptyListText.Find(false, 0, 0, 0, false),
            EmptyListText.Find(true, 0, 50, 0, true), EmptyListText.Watch(0),
            EmptyListText.Compare(1, CompareStage.NotCompared, 0, 0, true), EmptyListText.Compare(3, CompareStage.NotCompared, 0, 0, true),
            EmptyListText.Compare(3, CompareStage.Failed, 0, 0, true), EmptyListText.Compare(3, CompareStage.Compared, 40, 0, true),
            EmptyListText.Alarms(false, false, 3, 0, 0, 0), EmptyListText.Alarms(false, true, 0, 0, 0, 0),
        };
        Assert.All(texts, t => Assert.EndsWith(".", t));
        Assert.All(texts, t => Assert.True(t.Length <= 160, t));
    }
}
