using BACprobe.Core.Discovery;
using BACprobe.Core.Mstp;

namespace BACprobe.Core.Tests;

public class MstpJoinPlannerTests
{
    private static MstpNodeRow Node(byte mac, string role = "master") => new(mac, role, 10, 5, 0, 0, 0, "-");

    /// <summary>A survey of a healthy trunk: masters 1, 2, 3 passing the token, MAC 4 never polled-yet, a slave at 130.</summary>
    private static MstpSnapshot Survey(int frames = 200, int errors = 0, int highestPolled = 4, params MstpNodeRow[] nodes) =>
        new(frames, errors, 10, 0.2, TimeSpan.FromMilliseconds(30), true, 38400,
            nodes.Length > 0 ? nodes : [Node(1), Node(2), Node(3)], [], 5000, highestPolled);

    [Fact]
    public void A_healthy_trunk_lets_us_join_at_the_lowest_free_address()
    {
        var plan = MstpJoinPlanner.Plan(Survey(), 38400, requestedMac: null, latencyMs: 1);
        Assert.True(plan.CanJoin);
        Assert.Equal(4, plan.Mac);                        // 1, 2, 3 are taken; 4 is the lowest free one the masters look for
        Assert.Equal(8, plan.MaxMaster);                  // our own MAC (above the highest master, 3) plus the margin of 4
        var info = Assert.Single(plan.Notes, n => n.Severity == FindingSeverity.Info);
        Assert.Contains("MAC 4 with Max_Master 8", info.Title);
        Assert.Contains("BACprobe itself", info.Detail);  // says why 8
        Assert.Contains("127", info.Detail);              // and why not 127
    }

    [Theory]
    [InlineData(4, 3, 8)]      // above every master: from our own MAC
    [InlineData(4, 40, 44)]    // between masters: from the highest master heard
    [InlineData(4, 125, 127)]  // capped at 127
    [InlineData(126, 10, 127)]
    [InlineData(0, -1, 4)]     // nothing heard (only reachable in tests: the plan refuses first)
    public void Max_master_is_the_highest_master_heard_plus_a_margin_and_never_below_our_mac(byte mac, int highestMaster, int expected)
        => Assert.Equal(expected, MstpJoinPlanner.MaxMasterFor(mac, highestMaster));

    [Fact]
    public void Max_master_ignores_polls_up_to_127()
    {
        // An existing master with Max_Master 127 polls every empty address: that must not push ours to 127.
        var plan = MstpJoinPlanner.Plan(Survey(highestPolled: 127, nodes: [Node(1), Node(2), Node(10)]), 38400, null, 1);
        Assert.True(plan.CanJoin);
        Assert.Equal(3, plan.Mac);
        Assert.Equal(14, plan.MaxMaster);
    }

    [Fact]
    public void First_turn_polls_count_the_empty_addresses_up_to_the_next_master()
    {
        Assert.Equal(6, MstpJoinPlanner.FirstTurnPolls(3, 14, [1, 2, 10]));    // 4..9
        Assert.Equal(5, MstpJoinPlanner.FirstTurnPolls(4, 8, [1, 2, 3]));      // 5..8, then 0, then 1 answers
        Assert.Equal(124, MstpJoinPlanner.FirstTurnPolls(4, 127, [1, 2, 3]));  // why 127 is too costly: about 12 s at 95 ms each
        Assert.Equal(0, MstpJoinPlanner.FirstTurnPolls(4, 8, [5]));
    }

    [Fact]
    public void Never_picks_an_address_that_was_heard_even_as_a_slave()
    {
        var plan = MstpJoinPlanner.Plan(Survey(nodes: [Node(1), Node(2), Node(3, "slave?"), Node(5)], highestPolled: 6), 38400, null, 1);
        Assert.True(plan.CanJoin);
        Assert.Equal(4, plan.Mac);
        var full = MstpJoinPlanner.Plan(Survey(nodes: [Node(1), Node(2), Node(3), Node(4)], highestPolled: 4), 38400, null, 1);
        Assert.False(full.CanJoin);
        Assert.Contains(full.Refusals, n => n.Title.Contains("No free master address"));
    }

    [Fact]
    public void An_address_that_was_only_polled_is_free()
    {
        // Masters poll every empty address looking for newcomers: a row with nothing sent and no token received is not a device.
        var polledOnly = new MstpNodeRow(2, "slave?", FramesSent: 0, TokensReceived: 0, 0, 0, 0, "-");
        var plan = MstpJoinPlanner.Plan(Survey(nodes: [Node(1), polledOnly, Node(3)], highestPolled: 10), 38400, null, 1);
        Assert.True(plan.CanJoin);
        Assert.Equal(2, plan.Mac);
        Assert.True(MstpJoinPlanner.Plan(Survey(nodes: [Node(1), polledOnly, Node(3)], highestPolled: 10), 38400, requestedMac: 2, 1).CanJoin);
    }

    [Fact]
    public void An_address_that_was_passed_the_token_is_taken_even_if_it_stayed_silent()
    {
        // A master only passes the token to an address that answered its poll, so something lives there (perhaps restarting).
        var silentButKnown = new MstpNodeRow(2, "master", FramesSent: 0, TokensReceived: 4, 4, 0, 0, "-");
        var plan = MstpJoinPlanner.Plan(Survey(nodes: [Node(1), silentButKnown, Node(3)], highestPolled: 10), 38400, null, 1);
        Assert.Equal(4, plan.Mac);
        Assert.False(MstpJoinPlanner.Plan(Survey(nodes: [Node(1), silentButKnown, Node(3)], highestPolled: 10), 38400, requestedMac: 2, 1).CanJoin);
    }

    [Fact]
    public void A_master_that_was_only_passed_the_token_does_not_count_as_a_master_heard()
    {
        var silent = new MstpNodeRow(9, "master", FramesSent: 0, TokensReceived: 4, 4, 0, 0, "-");
        var plan = MstpJoinPlanner.Plan(Survey(nodes: [silent, Node(130, "slave?")]), 38400, null, 1);
        Assert.Contains(plan.Refusals, n => n.Title.Contains("No master"));
    }

    [Fact]
    public void Too_little_traffic_means_do_not_transmit()
    {
        var plan = MstpJoinPlanner.Plan(Survey(frames: 5), 38400, null, 1);
        Assert.False(plan.CanJoin);
        var r = Assert.Single(plan.Refusals);
        Assert.Contains("Not enough", r.Title);
        Assert.Contains("passive monitor", r.NextStep);
    }

    [Fact]
    public void Silence_is_never_a_green_light()
        => Assert.False(MstpJoinPlanner.Plan(Survey(frames: 0, errors: 0, nodes: []), 38400, null, 1).CanJoin);

    [Fact]
    public void Frames_with_no_master_in_them_are_refused()
    {
        var plan = MstpJoinPlanner.Plan(Survey(nodes: [Node(130, "slave?")]), 38400, null, 1);
        Assert.False(plan.CanJoin);
        Assert.Contains(plan.Refusals, n => n.Title.Contains("No master"));
    }

    [Theory]
    [InlineData(200, 5, true)]    // under 1 percent: fine
    [InlineData(200, 4, true)]
    [InlineData(100, 10, false)]  // about 9 percent: refuse
    public void A_noisy_trunk_is_refused(int frames, int errors, bool canJoin)
        => Assert.Equal(canJoin, MstpJoinPlanner.Plan(Survey(frames, errors), 38400, null, 1).CanJoin);

    [Fact]
    public void A_little_noise_is_a_warning_not_a_refusal()
    {
        var plan = MstpJoinPlanner.Plan(Survey(frames: 190, errors: 4), 38400, null, 1); // 2 percent
        Assert.True(plan.CanJoin);
        Assert.Contains(plan.Notes, n => n.Severity == FindingSeverity.Warning && n.Title.Contains("damaged"));
    }

    [Fact]
    public void A_slow_usb_adapter_is_refused_with_the_fix()
    {
        var plan = MstpJoinPlanner.Plan(Survey(), 38400, null, latencyMs: 16);
        Assert.False(plan.CanJoin);
        var r = Assert.Single(plan.Refusals);
        Assert.Contains("latency", r.Title);
        Assert.Contains("1 ms", r.NextStep);
    }

    [Fact]
    public void An_adapter_whose_latency_cannot_be_read_is_warned_about_but_not_refused()
    {
        var plan = MstpJoinPlanner.Plan(Survey(), 38400, null, latencyMs: null);
        Assert.True(plan.CanJoin);
        var w = Assert.Single(plan.Notes, n => n.Severity == FindingSeverity.Warning);
        Assert.Contains("could not be checked", w.Title);
        Assert.Contains("1 ms", w.NextStep);
        Assert.NotEmpty(w.LikelyCause);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void A_low_latency_timer_says_nothing(int ms)
        => Assert.DoesNotContain(MstpJoinPlanner.Plan(Survey(), 38400, null, ms).Notes, n => n.Title.Contains("latency"));

    [Fact]
    public void A_slow_baud_rate_is_only_a_warning()
    {
        var plan = MstpJoinPlanner.Plan(Survey(), 9600, null, 1);
        Assert.True(plan.CanJoin);
        Assert.Contains(plan.Notes, n => n.Severity == FindingSeverity.Warning && n.Title.Contains("9600"));
    }

    [Fact]
    public void A_requested_address_in_use_is_refused()
    {
        var plan = MstpJoinPlanner.Plan(Survey(), 38400, requestedMac: 2, latencyMs: 1);
        Assert.False(plan.CanJoin);
        Assert.Contains(plan.Refusals, n => n.Title.Contains("MAC 2 is already in use"));
    }

    [Fact]
    public void A_requested_free_address_is_used()
    {
        var plan = MstpJoinPlanner.Plan(Survey(), 38400, requestedMac: 4, latencyMs: 1);
        Assert.True(plan.CanJoin);
        Assert.Equal(4, plan.Mac);
    }

    [Theory]
    [InlineData(128)]
    [InlineData(200)]
    [InlineData(255)]
    public void A_slave_or_broadcast_address_cannot_be_a_master(byte mac)
    {
        var plan = MstpJoinPlanner.Plan(Survey(), 38400, mac, 1);
        Assert.False(plan.CanJoin);
        Assert.Contains(plan.Refusals, n => n.Title.Contains("not a master address"));
    }

    [Fact]
    public void An_address_above_what_the_masters_poll_is_allowed_but_warned_about()
    {
        var plan = MstpJoinPlanner.Plan(Survey(highestPolled: 4), 38400, requestedMac: 20, latencyMs: 1);
        Assert.True(plan.CanJoin);
        Assert.Contains(plan.Notes, n => n.Severity == FindingSeverity.Warning && n.Title.Contains("MAC 20 is above"));
    }

    [Fact]
    public void Every_refusal_names_a_likely_cause_and_a_next_step()
    {
        foreach (var plan in new[]
                 {
                     MstpJoinPlanner.Plan(Survey(frames: 3), 38400, null, 1),
                     MstpJoinPlanner.Plan(Survey(100, 20), 38400, null, 1),
                     MstpJoinPlanner.Plan(Survey(), 38400, null, 16),
                     MstpJoinPlanner.Plan(Survey(), 38400, 1, 1),
                 })
            Assert.All(plan.Refusals, r => { Assert.NotEmpty(r.LikelyCause); Assert.NotEmpty(r.NextStep); });
    }

    [Fact]
    public void The_joined_message_says_what_it_will_do_and_not_to_leave_it_running()
    {
        var info = MstpJoinPlanner.Plan(Survey(), 38400, null, 1).Notes.Single(n => n.Severity == FindingSeverity.Info);
        Assert.Contains("answer Poll For Master", info.Detail);
        Assert.Contains("unattended", info.NextStep);
    }

    [Fact]
    public void A_listen_is_trusted_for_two_minutes_only()
    {
        var at = new DateTimeOffset(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);
        var plan = MstpJoinPlanner.Plan(Survey(), 38400, null, 1, surveyedAt: at);
        Assert.Equal(at, plan.SurveyedAt);
        Assert.False(plan.IsExpired(at.AddSeconds(90)));
        Assert.True(plan.IsExpired(at.AddMinutes(60)));
        var text = plan.ExpiredText(at.AddMinutes(60));
        Assert.Contains("60 minutes", text);
        Assert.Contains("Likely cause", text);
        Assert.Contains("listen again", text);
    }

    [Fact]
    public void Join_refuses_an_old_listen_before_touching_the_port()
    {
        // The port name does not exist: if Join got as far as opening it, the error would be a different one.
        var old = MstpJoinPlanner.Plan(Survey(), 38400, null, 1, surveyedAt: DateTimeOffset.UtcNow.AddHours(-1));
        var ex = Assert.Throws<MstpJoinRefusedException>(() => MstpActive.Join("COM_DOES_NOT_EXIST", 38400, old));
        Assert.Contains("listen again", ex.Message);
    }

    /// <summary>A port that cannot be opened (another program took it between the listen and the join), recording what was asked of it.</summary>
    private sealed class BusyPort : System.IO.BACnet.IBacnetSerialTransport
    {
        public bool Opened, Closed, Disposed;
        public int BytesToRead => 0;
        public void Open() { Opened = true; throw new UnauthorizedAccessException("Access to the port 'COM3' is denied."); }
        public void Close() => Closed = true;
        public void Dispose() => Disposed = true;
        public int Read(byte[] buffer, int offset, int length, int timeoutMs) => throw new InvalidOperationException("not open");
        public void Write(byte[] buffer, int offset, int length) => throw new InvalidOperationException("not open");
    }

    [Fact]
    public void A_join_whose_port_will_not_open_throws_and_lets_the_port_go()
    {
        var port = new BusyPort();
        var plan = MstpJoinPlanner.Plan(Survey(), 38400, null, 1);
        Assert.ThrowsAny<Exception>(() => MstpActive.JoinOver(port, "COM3", plan));
        Assert.True(port.Opened);
        Assert.True(port.Closed && port.Disposed); // nothing keeps a handle the next listen or join would trip over
    }

    [Fact]
    public void JoinOver_refuses_an_old_plan_before_touching_the_port()
    {
        var port = new BusyPort();
        var old = MstpJoinPlanner.Plan(Survey(), 38400, null, 1, surveyedAt: DateTimeOffset.UtcNow.AddHours(-1));
        Assert.Throws<MstpJoinRefusedException>(() => MstpActive.JoinOver(port, "COM3", old));
        Assert.False(port.Opened);
    }

    [Fact]
    public void Join_refuses_a_plan_that_says_no()
    {
        var no = MstpJoinPlanner.Plan(Survey(frames: 3), 38400, null, 1);
        var ex = Assert.Throws<MstpJoinRefusedException>(() => MstpActive.Join("COM_DOES_NOT_EXIST", 38400, no));
        Assert.Contains("Next step", ex.Message);
    }
}
