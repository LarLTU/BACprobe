using System.IO.BACnet;
using BACprobe.Core.Discovery;
using BACprobe.Core.Writing;

namespace BACprobe.Core.Tests;

public class WritingTests
{
    private static DiscoveredDevice Device(uint instance = 1001) => new()
    {
        InstanceId = instance, Address = null!, MaxApdu = 480,
        Segmentation = BacnetSegmentations.SEGMENTATION_NONE, VendorId = 999,
    };

    private static readonly BacnetObjectId Ao1 = new(BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, 1);

    [Theory]
    [InlineData(BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, "72.5", BacnetApplicationTags.BACNET_APPLICATION_TAG_REAL)]
    [InlineData(BacnetObjectTypes.OBJECT_BINARY_OUTPUT, "on", BacnetApplicationTags.BACNET_APPLICATION_TAG_ENUMERATED)]
    [InlineData(BacnetObjectTypes.OBJECT_BINARY_VALUE, "Inactive", BacnetApplicationTags.BACNET_APPLICATION_TAG_ENUMERATED)]
    [InlineData(BacnetObjectTypes.OBJECT_MULTI_STATE_OUTPUT, "3", BacnetApplicationTags.BACNET_APPLICATION_TAG_UNSIGNED_INT)]
    public void Values_get_the_right_bacnet_type(BacnetObjectTypes type, string text, BacnetApplicationTags tag)
    {
        Assert.True(WriteValueParser.TryParse(type, text, out var v, out _));
        Assert.Equal(tag, v.Tag);
    }

    [Theory]
    [InlineData(BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, "abc")]
    [InlineData(BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, "NaN")]
    [InlineData(BacnetObjectTypes.OBJECT_ANALOG_OUTPUT, "")]
    [InlineData(BacnetObjectTypes.OBJECT_BINARY_OUTPUT, "maybe")]
    [InlineData(BacnetObjectTypes.OBJECT_MULTI_STATE_VALUE, "0")]
    [InlineData(BacnetObjectTypes.OBJECT_SCHEDULE, "1")]
    public void Bad_values_are_rejected_with_a_message(BacnetObjectTypes type, string text)
    {
        Assert.False(WriteValueParser.TryParse(type, text, out _, out var error));
        Assert.NotEmpty(error);
    }

    [Fact]
    public void Binary_on_maps_to_1_and_off_to_0()
    {
        WriteValueParser.TryParse(BacnetObjectTypes.OBJECT_BINARY_OUTPUT, "on", out var on, out _);
        WriteValueParser.TryParse(BacnetObjectTypes.OBJECT_BINARY_OUTPUT, "off", out var off, out _);
        Assert.Equal(1u, on.Value);
        Assert.Equal(0u, off.Value);
    }

    [Fact]
    public void Manual_operator_is_the_default_choice()
    {
        Assert.Equal(8, PriorityChoice.Default.Number);
        Assert.Equal("Manual Operator", PriorityChoice.Default.Name);
        Assert.False(PriorityChoice.Default.Advanced);
        Assert.All(PriorityChoice.All.Where(p => p.Number <= 6), p => Assert.True(p.Advanced));
    }

    [Fact]
    public void Confirmation_names_the_priority_in_plain_english()
    {
        var req = new WriteRequest(Device(), "AHU-1", Ao1, "Damper Position",
            new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_REAL, 25f), "25", 8, "50");
        var text = req.ConfirmationText();
        Assert.Contains("priority 8 (Manual Operator)", text);
        Assert.Contains("Damper Position", text);
        Assert.Contains("1001", text);
        Assert.Contains("currently 50", text);
        Assert.Contains("until you release", text);
        Assert.DoesNotContain("WARNING", text);
    }

    [Fact]
    public void Life_safety_priorities_get_a_warning()
    {
        var req = new WriteRequest(Device(), "AHU-1", Ao1, "Damper Position",
            new BacnetValue(BacnetApplicationTags.BACNET_APPLICATION_TAG_REAL, 25f), "25", 1);
        Assert.Contains("WARNING", req.ConfirmationText());
    }

    [Fact]
    public void Release_confirmation_says_release_and_names_the_priority()
    {
        var req = new WriteRequest(Device(), "AHU-1", Ao1, "Damper Position", null, "release", 8);
        Assert.True(req.IsRelease);
        var text = req.ConfirmationText();
        Assert.StartsWith("Release your override", text);
        Assert.Contains("priority 8 (Manual Operator)", text);
    }

    [Fact]
    public void Tracker_keeps_one_entry_per_point_and_priority()
    {
        var t = new OverrideTracker();
        var d = Device();
        t.Record(new TrackedOverride(d, "AHU-1", Ao1, "Damper", 8, "25"));
        t.Record(new TrackedOverride(d, "AHU-1", Ao1, "Damper", 8, "30")); // same slot: replaced
        t.Record(new TrackedOverride(d, "AHU-1", Ao1, "Damper", 16, "40"));
        Assert.Equal(2, t.Active.Count);
        Assert.Equal("30", t.Active.Single(o => o.Priority == 8).ValueText);

        t.Remove(1001, Ao1, 8);
        Assert.Single(t.Active);
        t.Remove(1001, Ao1, 8); // removing twice is harmless
        Assert.Single(t.Active);

        t.Clear(); // the tech chose to leave them in place
        Assert.Empty(t.Active);
    }

    [Fact]
    public void Log_records_entries_and_mirrors_to_file()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bacprobe-test-{Guid.NewGuid():N}", "log.txt");
        try
        {
            var log = new WriteLog(path);
            WriteLogEntry? seen = null;
            log.Added += e => seen = e;
            log.Add(new WriteLogEntry(DateTimeOffset.Now, 1001, "AHU-1", "Damper (Analog Output 1)", "write 25", 8, true, "ok"));
            log.Add(new WriteLogEntry(DateTimeOffset.Now, 1001, "AHU-1", "Damper (Analog Output 1)", "release", 8, false, "timeout"));

            Assert.Equal(2, log.Entries.Count);
            Assert.NotNull(seen);
            var lines = File.ReadAllLines(path);
            Assert.Equal(2, lines.Length);
            Assert.Contains("write 25 @ 8 (Manual Operator) | OK", lines[0]);
            Assert.Contains("FAILED: timeout", lines[1]);
        }
        finally
        {
            var dir = Path.GetDirectoryName(path)!;
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void A_device_name_with_a_line_break_cannot_add_a_line_to_the_log()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bacprobe-test-{Guid.NewGuid():N}", "log.txt");
        try
        {
            var log = new WriteLog(path);
            const string forged = "Damper\r\n2026-12-18 09:00:00 | device 1 \"x\" | y | release @ 8 (Manual Operator) | OK: released";
            log.Add(new WriteLogEntry(DateTimeOffset.Now, 1001, "AHU\n1", forged, "write 25", 8, true, "ok\u2028done"));

            var line = Assert.Single(File.ReadAllLines(path));
            Assert.Contains("\"AHU\\n1\"", line);
            Assert.Contains("Damper\\r\\n2026-12-18", line);
            Assert.EndsWith("OK: ok\\u2028done", line);
        }
        finally
        {
            var dir = Path.GetDirectoryName(path)!;
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void A_log_file_that_cannot_be_written_is_reported_once_and_never_stops_the_entry()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"bacprobe-test-{Guid.NewGuid():N}");
        var path = Path.Combine(dir, "log.txt");
        Directory.CreateDirectory(path); // a folder where the file should be: Windows refuses to append to it
        try
        {
            var log = new WriteLog(path);
            var reported = new List<WriteErrorText>();
            log.FileFailed += reported.Add;
            WriteLogEntry Entry(string action) => new(DateTimeOffset.Now, 1001, "AHU-1", "Damper (Analog Output 1)", action, 8, true, "ok");

            log.Add(Entry("write 25"));
            log.Add(Entry("write 30"));

            Assert.Equal(2, log.Entries.Count); // kept in memory: the session list and Save job still have them
            Assert.Equal(2, log.UnsavedCount);
            var problem = Assert.Single(reported); // said once, not for every entry
            Assert.Equal(problem, log.FileProblem); // the latest failure, worded the same
            Assert.Contains(path, problem.Summary);
            Assert.Contains("did not stop or change anything sent to the device", problem.Summary);
            Assert.False(string.IsNullOrWhiteSpace(problem.Cause));
            Assert.False(string.IsNullOrWhiteSpace(problem.NextStep));

            // The file works again: nothing is said, and a later failure is reported again.
            Directory.Delete(path);
            log.Add(Entry("release"));
            Assert.Null(log.FileProblem);
            Assert.Single(File.ReadAllLines(path));
            File.Delete(path);
            Directory.CreateDirectory(path);
            log.Add(Entry("write 35"));
            Assert.Equal(2, reported.Count);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Each_kind_of_log_file_failure_gets_its_own_cause_and_next_step()
    {
        const string path = @"C:\Users\x\AppData\Local\BACprobe\write-log.txt";
        var denied = WriteLogErrors.Explain(new UnauthorizedAccessException("Access denied."), path);
        Assert.Contains("read-only", denied.Cause);
        var locked = WriteLogErrors.Explain(new IOException("in use", unchecked((int)0x80070020)), path);
        Assert.Contains("Another program", locked.Cause);
        Assert.Contains("Close", locked.NextStep);
        var full = WriteLogErrors.Explain(new IOException("full", unchecked((int)0x80070070)), path);
        Assert.Contains("disk is full", full.Cause);
        var other = WriteLogErrors.Explain(new DirectoryNotFoundException("gone"), path);
        Assert.Contains(@"C:\Users\x\AppData\Local\BACprobe", other.NextStep);
        Assert.All(new[] { denied, locked, full, other }, e => Assert.Contains("Likely cause", e.Full));

        var prompt = Prompts.ForWriteLogProblem(locked);
        Assert.Contains(prompt.Facts, f => f.Label == "Next step");
        Assert.Contains("Save job", prompt.Body);
    }

    [Theory]
    [InlineData("Zone Temp", "Zone Temp")]
    [InlineData("", "")]
    [InlineData("a\tb", "a\\tb")]
    [InlineData("a\u0000b\u001Bc\u007F\u0085", "a\\u0000b\\u001Bc\\u007F\\u0085")] // NUL, ESC (terminal escapes), DEL, NEL
    [InlineData("left\u202Eright", "left\\u202Eright")] // a right-to-left override would make the rest read backwards
    [InlineData("a\u061Cb", "a\\u061Cb")]            // the Arabic letter mark is a bidi control too
    [InlineData("72 °F – café", "72 °F – café")]   // ordinary non-ASCII text is kept
    [InlineData("AHU | OK", "AHU \\| OK")]         // a field separator cannot start a fake field
    [InlineData("say \"hi\"", "say \\\"hi\\\"")]    // nor a quote end a quoted one
    [InlineData("C:\\x\\n", "C:\\\\x\\\\n")]     // a real backslash stays tellable from an escape
    public void Control_characters_are_written_out_visibly(string text, string expected) =>
        Assert.Equal(expected, LogText.OneLine(text));

    [Theory]
    [InlineData("Error from device: ERROR_CLASS_PROPERTY - ERROR_CODE_WRITE_ACCESS_DENIED", "access denied")]
    [InlineData("Error from device: ERROR_CODE_VALUE_OUT_OF_RANGE", "out of range")]
    [InlineData("Wait Timeout", "timeout")]
    [InlineData("something odd", "returned an error")]
    public void Write_errors_always_carry_cause_and_next_step(string message, string expectedSummaryPart)
    {
        var e = WriteErrors.Explain(new InvalidOperationException(message));
        Assert.Contains(expectedSummaryPart, e.Summary);
        Assert.NotEmpty(e.Cause);
        Assert.NotEmpty(e.NextStep);
    }
}
