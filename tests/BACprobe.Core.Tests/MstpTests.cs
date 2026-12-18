using BACprobe.Core.Discovery;
using BACprobe.Core.Mstp;

namespace BACprobe.Core.Tests;

public class MstpTests
{
    private const long Tps = 1000; // test clock: 1 tick = 1 ms

    private static byte[] Token(byte from, byte to) => MstpCrc.Encode((byte)MstpFrameType.Token, to, from, []);
    private static byte[] Poll(byte from, byte to) => MstpCrc.Encode((byte)MstpFrameType.PollForMaster, to, from, []);
    private static byte[] Data(byte from, byte to, params byte[] data) =>
        MstpCrc.Encode((byte)MstpFrameType.BacnetDataNotExpectingReply, to, from, data);

    private static List<object> Parse(byte[] bytes, long ts = 0)
    {
        var p = new MstpFrameParser();
        return [.. p.Feed(bytes, ts)];
    }

    [Fact]
    public void Header_crc_of_a_good_header_ends_on_the_spec_residual()
    {
        byte[] header = [0x00, 0x04, 0x03, 0x00, 0x00];
        var crc = MstpCrc.HeaderCrc(header);
        byte run = 0xFF;
        foreach (var b in header) run = MstpCrc.Header(run, b);
        run = MstpCrc.Header(run, crc);
        Assert.Equal(MstpCrc.HeaderResidual, run);
    }

    [Fact]
    public void Data_crc_of_good_data_ends_on_the_spec_residual()
    {
        byte[] data = [0x01, 0x02, 0x03, 0xFE, 0x80];
        var (lo, hi) = MstpCrc.DataCrc(data);
        ushort run = 0xFFFF;
        foreach (var b in data) run = MstpCrc.Data(run, b);
        run = MstpCrc.Data(run, lo);
        run = MstpCrc.Data(run, hi);
        Assert.Equal(MstpCrc.DataResidual, run);
    }

    [Fact]
    public void Token_frame_round_trips()
    {
        var found = Parse(Token(3, 4));
        var f = Assert.IsType<MstpFrame>(Assert.Single(found));
        Assert.Equal((byte)MstpFrameType.Token, f.Type);
        Assert.Equal(3, f.Source);
        Assert.Equal(4, f.Destination);
        Assert.Equal(8, f.WireBytes);
        Assert.Equal("MAC 3 passes the token to MAC 4", f.Meaning);
    }

    [Fact]
    public void Data_frame_round_trips_with_its_payload()
    {
        var f = Assert.IsType<MstpFrame>(Assert.Single(Parse(Data(5, 9, 1, 2, 3, 4))));
        Assert.Equal([1, 2, 3, 4], f.Data);
        Assert.Equal(8 + 4 + 2, f.WireBytes);
    }

    [Fact]
    public void Frames_split_across_reads_are_still_found()
    {
        var bytes = Data(5, 9, 10, 20, 30).Concat(Token(1, 2)).ToArray();
        var p = new MstpFrameParser();
        var found = new List<object>();
        foreach (var b in bytes) found.AddRange(p.Feed([b], 0)); // one byte at a time
        Assert.Equal(2, found.OfType<MstpFrame>().Count());
        Assert.Empty(found.OfType<MstpError>());
    }

    [Fact]
    public void Noise_before_a_frame_is_discarded_without_losing_the_frame()
    {
        var bytes = new byte[] { 0x12, 0x55, 0x34, 0xAA }.Concat(Token(1, 2)).ToArray();
        var p = new MstpFrameParser();
        var found = p.Feed(bytes, 0);
        Assert.Single(found.OfType<MstpFrame>());
        Assert.True(p.DiscardedBytes >= 4);
    }

    [Fact]
    public void A_corrupted_header_is_counted_and_the_next_frame_is_still_read()
    {
        var bad = Token(1, 2);
        bad[3] ^= 0x10; // damage the destination
        var found = Parse(bad.Concat(Token(2, 3)).ToArray());
        Assert.Contains(found.OfType<MstpError>(), e => e.Kind == MstpErrorKind.HeaderCrc);
        var good = Assert.Single(found.OfType<MstpFrame>());
        Assert.Equal(2, good.Source);
    }

    [Fact]
    public void A_corrupted_data_field_is_reported_as_a_data_crc_error_once()
    {
        var bad = Data(1, 2, 9, 8, 7);
        bad[8] ^= 0xFF; // damage the first data byte
        var found = Parse(bad.Concat(Token(2, 3)).ToArray());
        var err = Assert.Single(found.OfType<MstpError>());
        Assert.Equal(MstpErrorKind.DataCrc, err.Kind);
        Assert.Single(found.OfType<MstpFrame>());
    }

    /// <summary>
    /// An extended frame as it is on the wire: header with a Length two less than what follows, then <paramref name="encoded"/>
    /// (COBS data and the encoded 32-bit CRC). The bytes here are made up: BACprobe skips them without checking.
    /// </summary>
    private static byte[] Extended(byte type, byte to, byte from, byte[] encoded)
    {
        var length = encoded.Length - 2;
        var header = new byte[] { type, to, from, (byte)(length >> 8), (byte)(length & 0xFF) };
        return [0x55, 0xFF, .. header, MstpCrc.HeaderCrc(header), .. encoded];
    }

    [Theory]
    [InlineData((byte)MstpFrameType.ExtendedDataExpectingReply)]
    [InlineData((byte)MstpFrameType.ExtendedDataNotExpectingReply)]
    [InlineData((byte)MstpFrameType.Ipv6Encapsulation)]
    public void An_extended_frame_is_skipped_cleanly_not_called_damaged(byte type)
    {
        // Its 32-bit CRC would fail the 16-bit check: it must not count as damage, and the next frame must still be found.
        var encoded = Enumerable.Range(1, 30).Select(i => (byte)i).ToArray();
        var ext = Extended(type, 3, 2, encoded);
        var found = Parse([.. ext, .. Token(2, 3)]);
        Assert.Empty(found.OfType<MstpError>());
        var frames = found.OfType<MstpFrame>().ToList();
        Assert.Equal(2, frames.Count);
        Assert.True(frames[0].IsExtended);
        Assert.Equal(ext.Length, frames[0].WireBytes);
        Assert.Contains("not decoded", frames[0].Meaning);
        Assert.Equal(ext, frames[0].WireImage()); // the Wireshark export gets the frame exactly as sent
        Assert.Equal((byte)MstpFrameType.Token, frames[1].Type);
    }

    [Fact]
    public void An_extended_frame_may_be_longer_than_an_ordinary_one()
    {
        var ext = Extended((byte)MstpFrameType.ExtendedDataNotExpectingReply, 255, 2, new byte[1510]);
        var f = Assert.IsType<MstpFrame>(Assert.Single(Parse(ext)));
        Assert.Equal(1510, f.Data.Length);
    }

    [Fact]
    public void A_frame_cut_off_part_way_does_not_swallow_the_frames_after_it()
    {
        // A data frame's header arrives, the sender stops after 3 of its 20 data bytes, the line is quiet, then tokens follow.
        var cut = Data(5, 9, [.. Enumerable.Range(1, 20).Select(i => (byte)i)])[..11];
        var after = Ring(4, 1, 2).SelectMany(f => f).ToArray();

        var p = new MstpFrameParser(abortTicks: 10);
        var found = p.Feed(cut, 0).Concat(p.Feed(after, 50)).ToList();
        Assert.Equal(MstpErrorKind.Truncated, Assert.Single(found.OfType<MstpError>()).Kind);
        Assert.Equal(8, found.OfType<MstpFrame>().Count());

        // Without the abort the tokens are taken for the missing data.
        var old = new MstpFrameParser();
        var swallowed = old.Feed(cut, 0).Concat(old.Feed(after, 50)).ToList();
        Assert.True(swallowed.OfType<MstpFrame>().Count() < 8);
    }

    [Fact]
    public void A_slow_read_in_the_middle_of_a_frame_is_not_called_cut_off()
    {
        // The PC read the rest of the frame late: a quiet gap, but the new bytes are a continuation, not a new frame.
        var frame = Data(5, 9, [.. Enumerable.Range(1, 20).Select(i => (byte)i)]);
        var p = new MstpFrameParser(abortTicks: 10);
        var found = p.Feed(frame[..11], 0).Concat(p.Feed(frame[11..], 500)).ToList();
        Assert.Empty(found.OfType<MstpError>());
        Assert.Single(found.OfType<MstpFrame>());
    }

    [Fact]
    public void The_abort_time_is_60_bit_times_but_never_under_5_ms()
    {
        Assert.Equal(5, MstpFrameParser.AbortTicksFor(76800, 1000));   // 0.8 ms of bits: the 5 ms floor
        Assert.Equal(6, MstpFrameParser.AbortTicksFor(9600, 1000));    // 6.25 ms
    }

    [Fact]
    public void One_ff_pad_after_each_frame_is_not_noise()
    {
        // Senders may add one 0xFF after a frame. With 8-byte tokens that is 1 byte in 9: it must not count as stray bytes.
        var padded = Ring(30, 1, 2, 3).SelectMany(f => f.Append((byte)0xFF)).ToArray();
        var p = new MstpFrameParser();
        var a = new MstpBusAnalyzer(38400, Tps);
        foreach (var chunk in padded.Chunk(7)) foreach (var item in p.Feed(chunk, 0)) a.Add(item); // pads land on chunk edges too
        a.DiscardedBytes = p.DiscardedBytes;
        Assert.Equal(90, a.Frames);
        Assert.Equal(0, p.DiscardedBytes);
        Assert.Equal(90, p.PadBytes);
        Assert.DoesNotContain(a.Findings(), f => f.Title.Contains("stray"));
    }

    [Fact]
    public void Only_one_pad_byte_is_allowed()
    {
        var p = new MstpFrameParser();
        p.Feed([.. Token(1, 2), 0xFF, 0xFF, .. Token(2, 1)], 0);
        Assert.Equal(1, p.PadBytes);
        Assert.Equal(1, p.DiscardedBytes);
    }

    [Fact]
    public void An_impossible_length_is_flagged()
    {
        var header = new byte[] { 6, 1, 2, 0xFF, 0xFF };
        var bytes = new byte[] { 0x55, 0xFF }.Concat(header).Append(MstpCrc.HeaderCrc(header)).ToArray();
        var found = Parse(bytes);
        Assert.Contains(found.OfType<MstpError>(), e => e.Kind == MstpErrorKind.BadLength);
    }

    /// <summary>Play a list of frames onto the analyzer, 10 ms apart.</summary>
    private static MstpBusAnalyzer Run(int baud, IEnumerable<byte[]> frames, long stepMs = 10, IEnumerable<MstpError>? errors = null)
    {
        var a = new MstpBusAnalyzer(baud, Tps);
        var p = new MstpFrameParser();
        long t = 0;
        foreach (var f in frames)
        {
            foreach (var item in p.Feed(f, t)) a.Add(item);
            t += stepMs;
        }
        foreach (var e in errors ?? []) a.AddError(e);
        return a;
    }

    private static IEnumerable<byte[]> Ring(int laps, params byte[] macs)
    {
        for (var i = 0; i < laps; i++)
            for (var j = 0; j < macs.Length; j++)
                yield return Token(macs[j], macs[(j + 1) % macs.Length]);
    }

    [Fact]
    public void A_healthy_ring_has_no_findings_and_a_token_loop_time()
    {
        var a = Run(38400, Ring(6, 1, 2, 3));
        Assert.Equal(3, a.Masters.Count);
        Assert.Equal(TimeSpan.FromMilliseconds(30), a.AverageTokenLoop);
        Assert.DoesNotContain(a.Findings(), f => f.Severity != FindingSeverity.Info);
        Assert.All(a.Nodes, n => Assert.Equal(0, n.TokenNotTaken));
    }

    [Fact]
    public void A_node_that_never_takes_the_token_is_a_problem()
    {
        // 1 passes to 5, 5 stays silent, 1 tries again; repeated.
        var frames = new List<byte[]>();
        for (var i = 0; i < 4; i++) { frames.Add(Token(1, 5)); frames.Add(Token(1, 2)); frames.Add(Token(2, 1)); }
        var a = Run(38400, frames);
        var f = Assert.Single(a.Findings(), x => x.Title.Contains("MAC 5 never takes"));
        Assert.Equal(FindingSeverity.Problem, f.Severity);
        Assert.NotEmpty(f.LikelyCause);
        Assert.NotEmpty(f.NextStep);
    }

    [Fact]
    public void A_master_polling_the_gap_below_the_next_master_is_normal_not_a_low_max_master()
    {
        // Master 1's next station is 9, so it polls 2..8 for newcomers. That says nothing about anybody's Max_Master.
        var frames = new List<byte[]> { Poll(1, 2), Poll(1, 3), Poll(1, 4) };
        frames.AddRange(Ring(3, 1, 9));
        var a = Run(38400, frames);
        Assert.Equal(4, a.HighestPolled);
        Assert.DoesNotContain(a.Findings(), f => f.Title.Contains("Max Master"));
        Assert.Empty(a.MaxMasterSeen);
    }

    [Fact]
    public void The_highest_masters_polls_wrapping_show_its_max_master()
    {
        // Master 9 is the highest: it polls 10, 11, 12, then wraps to 0. Its Max_Master is 12.
        var frames = Ring(2, 1, 9).ToList();
        frames.AddRange([Poll(9, 10), Poll(9, 11), Poll(9, 12), Poll(9, 0)]);
        var a = Run(38400, frames);
        Assert.Equal(12, a.MaxMasterSeen[9]);
        var f = Assert.Single(a.Findings(), x => x.Title.Contains("Max Master"));
        Assert.Equal(FindingSeverity.Info, f.Severity);
        Assert.Contains("above MAC 12", f.Title);
        Assert.NotEmpty(f.NextStep);
    }

    [Fact]
    public void Polls_that_never_wrap_do_not_claim_a_max_master()
    {
        var frames = Ring(2, 1, 9).ToList();
        frames.AddRange([Poll(9, 10), Poll(9, 11)]);
        Assert.Empty(Run(38400, frames).MaxMasterSeen);
    }

    [Fact]
    public void A_max_master_of_127_is_not_reported()
    {
        var frames = Ring(2, 1, 9).ToList();
        frames.AddRange([Poll(9, 126), Poll(9, 127), Poll(9, 0)]);
        var a = Run(38400, frames);
        Assert.Equal(127, a.MaxMasterSeen[9]);
        Assert.DoesNotContain(a.Findings(), f => f.Title.Contains("Max Master"));
    }

    [Fact]
    public void Addresses_that_were_only_polled_are_not_listed_as_nodes()
    {
        // Master 1 looks for newcomers at 2..6 and nobody answers: those addresses are empty, not "seen".
        var frames = new List<byte[]> { Poll(1, 2), Poll(1, 3), Poll(1, 4), Poll(1, 5), Poll(1, 6) };
        frames.AddRange(Ring(3, 1, 9));
        var a = Run(38400, frames);
        Assert.Equal([1, 9], a.Nodes.Select(n => (int)n.Mac));
        Assert.Equal(6, a.HighestPolled);

        var monitor = new MstpMonitor(38400, ticksPerSecond: Tps);
        long t = 0;
        foreach (var f in frames) monitor.Feed(f, t += 10);
        Assert.Equal([1, 9], monitor.Snapshot().Nodes.Select(n => (int)n.Mac));
    }

    [Fact]
    public void A_dead_master_that_is_still_passed_the_token_stays_listed()
    {
        var frames = new List<byte[]>();
        for (var i = 0; i < 4; i++) { frames.Add(Token(1, 5)); frames.Add(Token(1, 2)); frames.Add(Token(2, 1)); }
        var five = Assert.Single(Run(38400, frames).Nodes, n => n.Mac == 5);
        Assert.Equal(0, five.FramesSent);
        Assert.True(five.IsInUse);
    }

    [Fact]
    public void Many_damaged_frames_are_a_problem()
    {
        var frames = Ring(5, 1, 2).ToList(); // 10 good frames
        var errors = Enumerable.Range(0, 3).Select(i => new MstpError(100 + i, MstpErrorKind.HeaderCrc));
        var a = Run(38400, frames, errors: errors);
        var f = Assert.Single(a.Findings(), x => x.Title.Contains("damaged frames"));
        Assert.Equal(FindingSeverity.Problem, f.Severity); // 3 of 13 is about 23 percent
    }

    [Fact]
    public void Utilisation_counts_ten_bits_per_wire_byte()
    {
        // 1000 token frames of 8 bytes in 10 s at 9600 baud: 1000*8*10/9600/10 = 83 percent.
        var a = Run(9600, Ring(500, 1, 2), stepMs: 10);
        Assert.InRange(a.Utilisation, 0.8, 0.9);
        Assert.Contains(a.Findings(), f => f.Title.Contains("busy"));
    }

    [Fact]
    public void A_capture_of_a_moment_is_not_called_busy()
    {
        // Ten frames 1 ms apart: back to back, but a fraction of a second says nothing about load.
        var a = Run(9600, Ring(5, 1, 2), stepMs: 1);
        Assert.True(a.ElapsedSeconds < MstpBusAnalyzer.MinLoadSeconds);
        Assert.DoesNotContain(a.Findings(), f => f.Title.Contains("busy"));
    }

    [Fact]
    public void Elapsed_time_starts_when_the_first_frame_began_not_when_it_ended()
    {
        // One 8-byte token at 9600 baud takes 8.3 ms on the wire.
        var a = new MstpBusAnalyzer(9600, Tps);
        a.AddFrame(new MstpFrame(100, (byte)MstpFrameType.Token, 2, 1, [], 8));
        Assert.InRange(a.ElapsedSeconds, 0.007, 0.009);
        Assert.InRange(a.Utilisation, 0.9, 1.0);
    }

    [Fact]
    public void Sample_capture_shows_the_dead_node_and_the_max_master_but_not_a_made_up_load()
    {
        var parser = new MstpFrameParser();
        var a = new MstpBusAnalyzer(38400, Tps) { TimingKnown = false };
        long t = 0;
        foreach (var item in parser.Feed(MstpSampleCapture.Build(), t++)) { a.Add(item); t += 5; }
        a.DiscardedBytes = parser.DiscardedBytes;

        var titles = a.Findings().Select(f => f.Title).ToList();
        Assert.Contains(titles, x => x.Contains("MAC 7 never takes"));
        Assert.Contains(titles, x => x.Contains("Max Master on MAC 5 is 8"));
        Assert.DoesNotContain(titles, x => x.Contains("busy"));
    }

    [Fact]
    public void Only_slaves_heard_says_there_is_no_master()
    {
        var frames = Enumerable.Range(0, 25).Select(i => Data((byte)(130 + i % 2), 1, 1, 2, 3));
        var f = Assert.Single(Run(38400, frames).Findings(), x => x.Title.Contains("No token passing"));
        Assert.Equal(FindingSeverity.Warning, f.Severity);
        Assert.Contains("130, 131", f.Detail);
        Assert.Contains("Listen longer", f.NextStep);
    }

    [Fact]
    public void A_few_data_frames_are_not_enough_to_say_there_is_no_master()
        => Assert.DoesNotContain(Run(38400, Enumerable.Range(0, 5).Select(_ => Data(130, 1, 1))).Findings(), x => x.Title.Contains("No token passing"));

    [Fact]
    public void Silence_says_what_to_check()
    {
        var f = Assert.Single(new MstpBusAnalyzer(38400, Tps).Findings());
        Assert.Equal(FindingSeverity.Problem, f.Severity);
        Assert.Contains("COM port", f.NextStep);
    }

    [Fact]
    public void Bytes_but_no_frames_points_at_baud_rate_and_polarity()
    {
        var a = new MstpBusAnalyzer(9600, Tps) { DiscardedBytes = 500 };
        var f = Assert.Single(a.Findings());
        Assert.Contains("baud", f.NextStep);
        Assert.Contains("swap A and B", f.NextStep);
    }
}
