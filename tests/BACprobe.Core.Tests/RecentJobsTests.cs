using BACprobe.Core.Jobs;
using BACprobe.Core.Settings;

namespace BACprobe.Core.Tests;

public sealed class RecentJobsTests
{
    private const string A = @"C:\Jobs\City Hall.bacprobe";
    private const string B = @"C:\Jobs\Library.bacprobe";

    [Fact]
    public void The_newest_comes_first_and_a_reopened_job_moves_to_the_top_once()
    {
        var list = RecentJobs.Add([], A);
        list = RecentJobs.Add(list, B);
        Assert.Equal([B, A], list);

        list = RecentJobs.Add(list, @"c:\JOBS\city hall.BACPROBE"); // the same file, spelled differently
        Assert.Equal(2, list.Count);
        Assert.Equal(@"c:\JOBS\city hall.BACPROBE", list[0]); // kept as last given (the Open dialog gives the real spelling)
        Assert.Equal(B, list[1]);
    }

    [Fact]
    public void Paths_are_compared_after_making_them_full()
    {
        var list = RecentJobs.Add([A], @"C:\Jobs\Old\..\City Hall.bacprobe");
        Assert.Single(list);
        Assert.Equal(A, list[0]);
        Assert.True(RecentJobs.SamePath(@"C:\Jobs\.\city hall.bacprobe", A));
        Assert.False(RecentJobs.SamePath(A, B));
    }

    [Fact]
    public void The_list_keeps_the_last_ten()
    {
        IReadOnlyList<string> list = [];
        for (var i = 1; i <= 12; i++) list = RecentJobs.Add(list, $@"C:\Jobs\job{i}.bacprobe");
        Assert.Equal(RecentJobs.Max, list.Count);
        Assert.Equal(@"C:\Jobs\job12.bacprobe", list[0]);
        Assert.Equal(@"C:\Jobs\job3.bacprobe", list[^1]);
    }

    [Fact]
    public void Remove_takes_out_every_spelling_of_one_file_and_nothing_else()
    {
        var list = RecentJobs.Remove([A, B], @"c:\jobs\CITY HALL.bacprobe");
        Assert.Equal([B], list);
        Assert.Equal([A, B], RecentJobs.Remove([A, B], @"C:\Jobs\Other.bacprobe"));
        Assert.Equal([A, B], RecentJobs.Remove([A, B], ""));
    }

    [Fact]
    public void A_messy_list_from_the_settings_file_is_cleaned_not_thrown_away()
    {
        string?[] messy = [null, "", "   ", A, A.ToUpperInvariant(), "bad\0path", B];
        Assert.Equal([A, B], RecentJobs.Clean(messy));
        Assert.Empty(RecentJobs.Clean(null));
        Assert.Equal([A], RecentJobs.Add([A], "  ")); // an unusable path changes nothing
    }

    [Fact]
    public void Lists_show_the_file_name_and_a_short_folder()
    {
        Assert.Equal("City Hall.bacprobe", RecentJobs.FileName(A));
        Assert.Equal("City Hall", RecentJobs.DisplayName(A));
        Assert.Equal("City Hall", RecentJobs.DisplayName(@"C:\Jobs\City Hall.BACPROBE"));
        Assert.Equal("old.sqlite", RecentJobs.DisplayName(@"C:\Jobs\old.sqlite")); // opened through All files: the extension tells it apart
        Assert.Equal(@"C:\…\City Hall\Visit 3", RecentJobs.ShortFolder(@"C:\Users\tech\Documents\Jobs\City Hall\Visit 3\x.bacprobe", 26));
        Assert.Equal(@"C:\Jobs", RecentJobs.ShortFolder(A));
        var deep = @"C:\Users\tech\OneDrive - Controls Co\Customers\2026\City Hall\Visit 3\City Hall.bacprobe";
        var shortened = RecentJobs.ShortFolder(deep);
        Assert.StartsWith(@"C:\…\", shortened);
        Assert.EndsWith(@"\Visit 3", shortened);
        Assert.True(shortened.Length <= 40, shortened);
        Assert.Equal(@"\\server\share\…\Visit 3", RecentJobs.ShortFolder(@"\\server\share\a very long folder name indeed\Visit 3\x.bacprobe"));
        // Nothing to leave out: no "…" that would suggest folders were hidden (the list trims the end instead).
        Assert.Equal(@"C:\A very long single folder name, over 26", RecentJobs.ShortFolder(@"C:\A very long single folder name, over 26\x.bacprobe", 26));
        Assert.Equal(@"\\a-long-server-name\a-long-share-name", RecentJobs.ShortFolder(@"\\a-long-server-name\a-long-share-name\x.bacprobe", 26));
    }

    [Fact]
    public void A_missing_file_says_whether_the_drive_the_folder_or_the_file_is_gone()
    {
        var drive = RecentJobs.ExplainMissing(@"E:\Jobs\City Hall.bacprobe", _ => false);
        Assert.True(drive.DriveMissing);
        Assert.Contains("drive E:", drive.Headline);
        Assert.Contains("USB", drive.Cause);
        Assert.Contains("Keep it", drive.NextStep);

        var share = RecentJobs.ExplainMissing(@"\\nas\jobs\City Hall.bacprobe", _ => false);
        Assert.True(share.DriveMissing);
        Assert.Contains(@"\\nas\jobs", share.Headline);

        var folder = RecentJobs.ExplainMissing(@"C:\Jobs\Old\City Hall.bacprobe", p => p == @"C:\");
        Assert.False(folder.DriveMissing);
        Assert.Contains("folder", folder.Headline);
        Assert.Contains("moved, renamed or deleted", folder.Cause);
        Assert.Contains("not allowed", folder.Cause); // Directory.Exists is false on access denied too

        var file = RecentJobs.ExplainMissing(A, _ => true);
        Assert.False(file.DriveMissing);
        Assert.Contains("file", file.Headline);
        Assert.Contains("Open job", file.NextStep);
        Assert.Contains("not allowed to read", file.Cause); // File.Exists is false on access denied too

        var prompt = file.Prompt;
        Assert.Contains(prompt.Facts, f => f.Label == "Likely cause");
        Assert.Contains(prompt.Facts, f => f.Label == "Next step");
    }

    [Fact]
    public void A_file_that_will_not_open_passes_on_the_job_files_own_explanation()
    {
        var p = RecentJobs.ExplainUnreadable(A, "Could not read that file as a BACprobe job: file is not a database\n" +
                                                "  Likely cause: it is damaged, not a database, or open exclusively in another program.\n" +
                                                "  Next step:    try a backup copy of the job file.");
        Assert.True(p.Unreadable);
        Assert.Contains("Likely cause: it is damaged", p.Cause);
        Assert.Contains("Next step: try a backup copy", p.Cause);
        Assert.Contains("remove it from the recent list", p.Prompt.Body);
    }
}

public sealed class RecentJobsSettingsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "bacprobe-recent-" + Guid.NewGuid().ToString("N"));

    public RecentJobsSettingsTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string SettingsFile => Path.Combine(_folder, UserSettingsStore.FileName);

    [Fact]
    public void The_list_survives_a_restart()
    {
        var list = RecentJobs.Add(RecentJobs.Add([], @"C:\Jobs\a.bacprobe"), @"\\nas\jobs\b.bacprobe");
        Assert.True(UserSettingsStore.Save(_folder, new UserSettings { ReadOnly = false, RecentJobs = list }));
        var s = UserSettingsStore.Load(_folder);
        Assert.Equal([@"\\nas\jobs\b.bacprobe", @"C:\Jobs\a.bacprobe"], s.RecentJobs);
        Assert.False(s.ReadOnly);
    }

    [Fact]
    public void A_settings_file_from_before_the_list_loads_with_it_empty()
    {
        File.WriteAllText(SettingsFile, "{\"ReadOnly\": false, \"Theme\": \"Dark\"}");
        var s = UserSettingsStore.Load(_folder);
        Assert.Empty(s.RecentJobs);
        Assert.False(s.ReadOnly);
        Assert.Equal(ThemeChoice.Dark, s.Theme);
        Assert.Empty(UserSettingsStore.Load(Path.Combine(_folder, "nothing-here")).RecentJobs); // first run
    }

    [Theory]
    [InlineData("null")]
    [InlineData("5")]
    [InlineData("\"C:\\\\Jobs\\\\a.bacprobe\"")]
    [InlineData("{\"x\": [1]}")]
    public void A_damaged_list_costs_only_the_list(string recent)
    {
        File.WriteAllText(SettingsFile, "{\"ReadOnly\": false, \"Theme\": \"Light\", \"RecentJobs\": " + recent + "}");
        var s = UserSettingsStore.Load(_folder);
        Assert.Empty(s.RecentJobs);
        Assert.False(s.ReadOnly);
        Assert.Equal(ThemeChoice.Light, s.Theme);
    }

    [Fact]
    public void Odd_entries_in_the_list_are_skipped_and_repeats_and_extras_dropped()
    {
        var many = string.Join(",", Enumerable.Range(1, 15).Select(i => $"\"C:\\\\J\\\\{i}.bacprobe\""));
        File.WriteAllText(SettingsFile,
            "{\"RecentJobs\": [1, null, {\"a\": 2}, [3], \"\", \"C:\\\\J\\\\0.bacprobe\", \"c:\\\\j\\\\0.BACPROBE\", " + many + "]}");
        var s = UserSettingsStore.Load(_folder);
        Assert.Equal(RecentJobs.Max, s.RecentJobs.Count);
        Assert.Equal(@"C:\J\0.bacprobe", s.RecentJobs[0]);
        Assert.Equal(@"C:\J\9.bacprobe", s.RecentJobs[^1]);
        Assert.True(s.ReadOnly); // not in the file: the safe default
    }

    [Fact]
    public void A_change_is_made_on_top_of_what_the_file_says_now_or_on_the_windows_own_copy()
    {
        Assert.Null(UserSettingsStore.LoadExisting(_folder)); // no file: the caller keeps its own copy
        File.WriteAllText(SettingsFile, "{ damaged");
        Assert.Null(UserSettingsStore.LoadExisting(_folder)); // never the defaults, which would wipe the caller's list
        File.WriteAllText(SettingsFile, "null");
        Assert.Null(UserSettingsStore.LoadExisting(_folder));
        File.Delete(SettingsFile);
        File.WriteAllText(Path.Combine(_folder, UserSettingsStore.LegacyFlagName), "on");
        Assert.Null(UserSettingsStore.LoadExisting(_folder)); // the old flag is only for a first Load, not a stand-in for the file
        Assert.False(UserSettingsStore.Load(_folder).ReadOnly);

        Assert.True(UserSettingsStore.Save(_folder, new UserSettings { Theme = ThemeChoice.Dark, RecentJobs = [@"C:\J\a.bacprobe"] }));
        Assert.Equal([UserSettingsStore.FileName], Directory.GetFiles(_folder).Select(Path.GetFileName)); // saved whole, no temp file, flag gone
        var now = UserSettingsStore.LoadExisting(_folder);
        Assert.Equal(ThemeChoice.Dark, now!.Theme);
        Assert.Equal([@"C:\J\a.bacprobe"], now.RecentJobs);
    }

    [Fact]
    public void A_damaged_file_is_still_read_only_with_no_list()
    {
        File.WriteAllText(SettingsFile, "{\"ReadOnly\": false, \"RecentJobs\": [\"C:\\\\a.bacprobe\"");
        var s = UserSettingsStore.Load(_folder);
        Assert.True(s.ReadOnly);
        Assert.Empty(s.RecentJobs);
    }
}
