using BACprobe.Core.Mstp;

namespace BACprobe.Core.Tests;

public class MstpJoinOfferTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);

    private static MstpNodeRow Node(byte mac, string role = "master") => new(mac, role, 10, 5, 0, 0, 0, "-");

    /// <summary>Masters 1, 2, 3 passing the token cleanly: safe to join at MAC 4.</summary>
    private static MstpSnapshot Healthy(int errors = 0, params MstpNodeRow[] nodes) =>
        new(200, errors, 20, 0.2, TimeSpan.FromMilliseconds(30), true, 38400,
            nodes.Length > 0 ? nodes : [Node(1), Node(2), Node(3)], [], 5000, 8); // the masters poll up to 8

    /// <summary>The last 15 s of a clean listen: 40 good frames, nothing damaged.</summary>
    private static MstpRecent Recent(int frames = 40, int errors = 0, double seconds = 15) => new(frames, errors, TimeSpan.FromSeconds(seconds));

    private static MstpListenState Live(double seconds, bool stopped = false) =>
        stopped
            ? MstpListenState.LiveFrom("COM3", 38400, T0).Stop(T0.AddSeconds(seconds))
            : MstpListenState.LiveFrom("COM3", 38400, T0);

    [Fact]
    public void A_clean_live_listen_of_15_seconds_offers_the_join()
    {
        var offer = MstpJoinOffer.Evaluate(Live(20), Healthy(), Recent(), "Auto", 1, T0.AddSeconds(20));
        Assert.True(offer.CanJoin, offer.Verdict);
        Assert.Equal(4, offer.Plan!.Mac);
        Assert.Contains("MAC 4", offer.Verdict);
        Assert.Contains("JOIN", offer.Verdict);
        Assert.Equal(T0.AddSeconds(20), offer.Plan.SurveyedAt); // still listening: heard up to now
    }

    [Fact]
    public void Too_short_a_listen_says_how_long_is_left_and_offers_nothing()
    {
        var offer = MstpJoinOffer.Evaluate(Live(0), Healthy(), Recent(), "Auto", 1, T0.AddSeconds(6));
        Assert.False(offer.CanJoin);
        Assert.Null(offer.Plan);
        Assert.Contains("6 s so far", offer.Verdict);

        var stopped = MstpJoinOffer.Evaluate(Live(8, stopped: true), Healthy(), Recent(), "Auto", 1, T0.AddSeconds(30));
        Assert.False(stopped.CanJoin);
        Assert.Contains("stopped after 8 s", stopped.Verdict);
        Assert.Contains("Next step", stopped.Verdict);
    }

    [Theory]
    [InlineData(MstpListenKind.Demo, "made-up")]
    [InlineData(MstpListenKind.Recording, "saved capture")]
    [InlineData(MstpListenKind.None, "Listen first")]
    public void The_demo_a_recording_or_nothing_never_offer_a_join(MstpListenKind kind, string says)
    {
        // Even with a perfect-looking snapshot and a long "listen": there is no live port behind it.
        var listen = new MstpListenState(kind, "COM3", 38400, T0.AddHours(-1), null);
        var offer = MstpJoinOffer.Evaluate(listen, Healthy(), Recent(), "Auto", 1, T0);
        Assert.False(offer.CanJoin);
        Assert.Null(offer.Plan);
        Assert.Contains(says, offer.Verdict);
    }

    [Fact]
    public void A_listen_a_join_has_used_is_spent()
    {
        var offer = MstpJoinOffer.Evaluate(Live(60, stopped: true) with { Spent = true }, Healthy(), Recent(), "Auto", 1, T0.AddSeconds(61));
        Assert.False(offer.CanJoin);
        Assert.Contains("used for a join", offer.Verdict);
        Assert.Contains("Next step", offer.Verdict);
    }

    [Fact]
    public void A_listen_the_adapter_dropped_out_of_is_not_used()
    {
        var offer = MstpJoinOffer.Evaluate(Live(60, stopped: true) with { Interrupted = true }, Healthy(), Recent(), "Auto", 1, T0.AddSeconds(61));
        Assert.False(offer.CanJoin);
        Assert.Contains("stopped answering", offer.Verdict);
        Assert.Contains("Next step", offer.Verdict);
    }

    [Fact]
    public void A_stopped_listen_expires_two_minutes_after_it_stopped_not_after_it_started()
    {
        var listen = Live(600, stopped: true); // ten minutes of listening, stopped at T0+600 s
        Assert.True(MstpJoinOffer.Evaluate(listen, Healthy(), Recent(), "Auto", 1, T0.AddSeconds(600 + 90)).CanJoin);
        var old = MstpJoinOffer.Evaluate(listen, Healthy(), Recent(), "Auto", 1, T0.AddSeconds(600 + 180));
        Assert.False(old.CanJoin);
        Assert.Contains("only trusted for 2 minutes", old.Verdict);
    }

    [Fact]
    public void A_running_listen_never_expires()
    {
        Assert.True(MstpJoinOffer.Evaluate(Live(0), Healthy(), Recent(), "Auto", 1, T0.AddHours(2)).CanJoin);
    }

    [Fact]
    public void An_unsafe_trunk_names_the_first_reason()
    {
        var offer = MstpJoinOffer.Evaluate(Live(30), Healthy(errors: 50), Recent(), "Auto", 1, T0.AddSeconds(30));
        Assert.False(offer.CanJoin);
        Assert.NotNull(offer.Plan); // the window lists the reasons
        Assert.Contains("too noisy", offer.Verdict);
    }

    [Theory]
    [InlineData("128")]
    [InlineData("abc")]
    [InlineData("-1")]
    public void A_mac_that_is_not_a_master_address_is_refused_with_a_next_step(string text)
    {
        Assert.False(MstpJoinOffer.TryParseMac(text, out _, out var error));
        Assert.Contains("Next step", error);
        var offer = MstpJoinOffer.Evaluate(Live(30), Healthy(), Recent(), text, 1, T0.AddSeconds(30));
        Assert.False(offer.CanJoin);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData(" auto ", null)]
    [InlineData("0", (byte)0)]
    [InlineData("127", (byte)127)]
    public void Auto_or_a_master_address_parses(string text, byte? expected)
    {
        Assert.True(MstpJoinOffer.TryParseMac(text, out var mac, out _));
        Assert.Equal(expected, mac);
    }

    [Fact]
    public void A_mac_in_use_is_refused_by_the_planner()
    {
        var offer = MstpJoinOffer.Evaluate(Live(30), Healthy(), Recent(), "2", 1, T0.AddSeconds(30));
        Assert.False(offer.CanJoin);
        Assert.Contains("MAC 2 is already in use", offer.Verdict);
    }

    // ---- The hand-over after JOIN was typed ----

    private static MstpJoinPlan PlanFrom(MstpSnapshot s, DateTimeOffset at, byte? mac = null) => MstpJoinPlanner.Plan(s, 38400, mac, 1, at);

    [Fact]
    public void The_same_plan_at_the_end_of_the_listen_goes_ahead()
    {
        var agreed = PlanFrom(Healthy(), T0);
        var final = PlanFrom(Healthy(), T0.AddSeconds(20));
        Assert.Null(MstpJoinOffer.ConfirmHandover(agreed, final, Recent(), "COM3", T0.AddSeconds(20)));
    }

    [Fact]
    public void A_device_that_took_the_agreed_mac_during_the_prompt_stops_the_join()
    {
        var agreed = PlanFrom(Healthy(), T0); // MAC 4
        var final = PlanFrom(Healthy(0, Node(1), Node(2), Node(3), Node(4)), T0.AddSeconds(20)); // auto now picks another
        var why = MstpJoinOffer.ConfirmHandover(agreed, final, Recent(), "COM3", T0.AddSeconds(20));
        Assert.NotNull(why);
        Assert.Contains("MAC 4", why);
        Assert.Contains("Nothing was sent", why);
        Assert.Contains("Next step", why);
    }

    [Fact]
    public void A_new_master_above_that_changes_max_master_stops_the_join()
    {
        var agreed = PlanFrom(Healthy(), T0); // Max_Master 8
        var final = PlanFrom(Healthy(0, Node(1), Node(2), Node(3), Node(20)), T0.AddSeconds(20)); // MAC 4 still free, Max_Master 24
        Assert.Equal(agreed.Mac, final.Mac);
        var why = MstpJoinOffer.ConfirmHandover(agreed, final, Recent(), "COM3", T0.AddSeconds(20));
        Assert.Contains("Max_Master", why);
        Assert.Contains("Nothing was sent", why);
    }

    [Fact]
    public void A_trunk_that_turned_unsafe_during_the_prompt_stops_the_join()
    {
        var agreed = PlanFrom(Healthy(), T0);
        var final = PlanFrom(Healthy(errors: 50), T0.AddSeconds(20));
        var why = MstpJoinOffer.ConfirmHandover(agreed, final, Recent(), "COM3", T0.AddSeconds(20));
        Assert.Contains("too noisy", why);
        Assert.Contains("Nothing was sent", why);
    }

    [Fact]
    public void A_prompt_left_open_past_two_minutes_stops_the_join()
    {
        var agreed = PlanFrom(Healthy(), T0);
        var final = PlanFrom(Healthy(), T0.AddMinutes(3));
        var why = MstpJoinOffer.ConfirmHandover(agreed, final, Recent(), "COM3", T0.AddMinutes(3));
        Assert.Contains("only trusted for 2 minutes", why);
        Assert.Contains("JOIN prompt was open", why); // not "last listened to 3 minutes ago": it may have been listening all along
        Assert.Contains("Nothing was sent", why);
    }

    [Fact]
    public void A_trunk_that_went_quiet_after_a_long_clean_listen_is_not_offered()
    {
        // 20 minutes of good totals, but the last 15 s heard almost nothing: the adapter's wires came off the trunk.
        var offer = MstpJoinOffer.Evaluate(Live(0), Healthy(), Recent(frames: 2), "Auto", 1, T0.AddMinutes(20));
        Assert.False(offer.CanJoin);
        Assert.Contains("only 2 good frames in the last 15 s", offer.Verdict);
        Assert.Contains("Next step", offer.Verdict);
    }

    [Fact]
    public void A_trunk_that_turned_noisy_lately_is_not_offered()
    {
        var offer = MstpJoinOffer.Evaluate(Live(0), Healthy(), Recent(frames: 40, errors: 10), "Auto", 1, T0.AddMinutes(20));
        Assert.False(offer.CanJoin);
        Assert.Contains("10 of 50 frames were damaged", offer.Verdict);
    }

    [Fact]
    public void Without_the_last_15_seconds_measured_there_is_no_offer()
    {
        Assert.False(MstpJoinOffer.Evaluate(Live(0), Healthy(), null, "Auto", 1, T0.AddSeconds(30)).CanJoin);
        Assert.False(MstpJoinOffer.Evaluate(Live(0), Healthy(), Recent(seconds: 5), "Auto", 1, T0.AddSeconds(30)).CanJoin);
    }

    [Fact]
    public void A_trunk_that_went_quiet_during_the_prompt_stops_the_join()
    {
        var agreed = PlanFrom(Healthy(), T0);
        var final = PlanFrom(Healthy(), T0.AddSeconds(20));
        var why = MstpJoinOffer.ConfirmHandover(agreed, final, Recent(frames: 0), "COM3", T0.AddSeconds(20));
        Assert.Contains("only 0 good frames", why);
        Assert.Contains("Nothing was sent", why);
    }

    [Fact]
    public void Recent_traffic_counts_only_the_last_15_seconds()
    {
        var t = new MstpRecentTraffic();
        Assert.Null(t.Latest);
        t.Restart(T0);
        // 10 good frames a second for 60 s, then silence for 20 s.
        for (var sec = 1; sec <= 60; sec++) t.Add(T0.AddSeconds(sec), sec * 10, 0);
        Assert.Equal(new MstpRecent(150, 0, TimeSpan.FromSeconds(15)), t.Latest);
        for (var sec = 61; sec <= 80; sec++) t.Add(T0.AddSeconds(sec), 600, 0);
        Assert.Equal(0, t.Latest!.Frames);
        Assert.Equal(TimeSpan.FromSeconds(15), t.Latest.Span);
    }

    [Fact]
    public void Recent_traffic_starts_from_the_listen_start()
    {
        var t = new MstpRecentTraffic();
        t.Restart(T0);
        t.Add(T0.AddSeconds(1), 20, 0); // the listen's start is the baseline until a sample is 15 s old
        Assert.Equal(new MstpRecent(20, 0, TimeSpan.FromSeconds(1)), t.Latest);
        for (var sec = 2; sec <= 16; sec++) t.Add(T0.AddSeconds(sec), sec * 20, sec == 16 ? 3 : 0);
        Assert.Equal(new MstpRecent(300, 3, TimeSpan.FromSeconds(15)), t.Latest);
        t.Restart(T0.AddMinutes(1)); // a new listen forgets the old one
        Assert.Null(t.Latest);
    }

    [Fact]
    public void A_gap_in_the_samples_starts_the_recent_window_again()
    {
        // 1000 frames heard, then the PC slept for 5 minutes; 50 more frames were counted somewhere in that time.
        var t = new MstpRecentTraffic();
        t.Restart(T0);
        for (var sec = 1; sec <= 30; sec++) t.Add(T0.AddSeconds(sec), sec * 33, 0);
        t.Add(T0.AddSeconds(330), 1040, 0);
        Assert.Null(t.Latest); // nothing measured since the gap
        Assert.NotNull(MstpJoinOffer.RecentProblem(t.Latest));
        for (var sec = 331; sec <= 345; sec++) t.Add(T0.AddSeconds(sec), 1040, 0); // and since then the trunk is silent
        Assert.Contains("only 0 good frames", MstpJoinOffer.RecentProblem(t.Latest));
    }
}
