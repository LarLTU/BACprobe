namespace BACprobe.Core.Mstp;

/// <summary>Where the MS/TP window's picture of the trunk came from.</summary>
public enum MstpListenKind
{
    /// <summary>Nothing heard yet.</summary>
    None,
    /// <summary>A listen on a real adapter (running or stopped).</summary>
    Live,
    /// <summary>The made-up sample trunk (<see cref="MstpSampleCapture"/>): never a real trunk.</summary>
    Demo,
    /// <summary>A capture file replayed from disk: no live port.</summary>
    Recording,
}

/// <summary>
/// What the MS/TP window is showing, as far as joining cares. Only a <see cref="MstpListenKind.Live"/> listen on a real port can make a
/// join plan; a listen that a join has used is <see cref="Spent"/>, since BACprobe itself was on the trunk after it, and one the adapter
/// dropped out of is <see cref="Interrupted"/> (the adapter is gone, so what it heard before says nothing about joining now).
/// </summary>
public sealed record MstpListenState(MstpListenKind Kind, string? Port, int Baud, DateTimeOffset StartedAt, DateTimeOffset? StoppedAt,
    bool Spent = false, bool Interrupted = false)
{
    public static readonly MstpListenState Nothing = new(MstpListenKind.None, null, 0, default, null);

    public static MstpListenState LiveFrom(string port, int baud, DateTimeOffset startedAt) => new(MstpListenKind.Live, port, baud, startedAt, null);

    /// <summary>A live listen whose port is still open.</summary>
    public bool IsListening => Kind == MstpListenKind.Live && StoppedAt is null;

    public TimeSpan Listened(DateTimeOffset now) => (StoppedAt ?? now) - StartedAt;

    /// <summary>When the trunk was last heard: now while still listening, else the moment the listen stopped (the plan's age counts from there).</summary>
    public DateTimeOffset SurveyedAt(DateTimeOffset now) => StoppedAt ?? now;

    public MstpListenState Stop(DateTimeOffset at) => IsListening ? this with { StoppedAt = at } : this;
}

/// <summary>
/// Whether the MS/TP window may offer "Join the trunk", and the one-line verdict it shows. Joining TRANSMITS, so it is offered only
/// from a live listen of at least <see cref="MinListen"/> that <see cref="MstpJoinPlanner"/> says is safe and that is not too old
/// (<see cref="MstpJoinPlan.ValidFor"/>, counted from when the listen stopped). Never for the demo or a recording.
/// </summary>
public sealed record MstpJoinOffer(bool CanJoin, string Verdict, MstpJoinPlan? Plan)
{
    /// <summary>The shortest listen a join is judged on (the length of the old separate survey, and the CLI's default).</summary>
    public static readonly TimeSpan MinListen = TimeSpan.FromSeconds(15);

    /// <summary>
    /// "Auto" or empty = let the planner pick a free address (null); otherwise a master address 0-127. False with
    /// <paramref name="error"/> (cause and next step) for anything else.
    /// </summary>
    public static bool TryParseMac(string? text, out byte? mac, out string? error)
    {
        mac = null;
        error = null;
        var t = (text ?? "").Trim();
        if (t.Length == 0 || t.Equals("Auto", StringComparison.OrdinalIgnoreCase)) return true;
        if (byte.TryParse(t, out var m) && m <= MstpJoinPlanner.HighestMasterMac)
        {
            mac = m;
            return true;
        }
        error = $"'{t}' is not a master MAC. Likely cause: a typing slip, or a slave address (128 and up cannot hold the token). " +
                "Next step: type a master address from 0 to 127 that no device uses, or Auto to let BACprobe pick a free one.";
        return false;
    }

    public static MstpJoinOffer Evaluate(MstpListenState listen, MstpSnapshot? snapshot, string? macText, int? latencyMs, DateTimeOffset now)
    {
        switch (listen.Kind)
        {
            case MstpListenKind.Demo:
                return No("This is the made-up demo trunk, not a real one, so there is nothing to join. " +
                          "Next step: pick the adapter's port and press Start listening.");
            case MstpListenKind.Recording:
                return No("This is a saved capture, not a live listen, so there is nothing to join. " +
                          $"Next step: press Start listening on the adapter's port; Join is offered after {MinListen.TotalSeconds:0} s.");
            case MstpListenKind.None:
                return No($"Listen first: Join is offered after {MinListen.TotalSeconds:0} s of a live listen that looks safe. Nothing is sent while listening.");
        }

        if (listen.Spent)
            return No("This listen was used for a join, so it is not used again: once a join has started, BACprobe may have been on the trunk since. " +
                      $"Next step: press Start listening; Join is offered again after {MinListen.TotalSeconds:0} s.");
        if (listen.Interrupted)
            return No("The adapter stopped answering during this listen, so it is not used to join. Likely cause: it was unplugged or its cable came loose. " +
                      "Next step: plug it back in, press Refresh, and Start listening again.");
        if (snapshot is null || listen.Port is null)
            return No($"Listen first: Join is offered after {MinListen.TotalSeconds:0} s of a live listen that looks safe.");

        var listened = listen.Listened(now);
        if (listened < MinListen)
            return No(listen.IsListening
                ? $"Listening: Join is offered after {MinListen.TotalSeconds:0} s ({Math.Max(0, (int)listened.TotalSeconds)} s so far). Nothing is sent."
                : $"This listen was stopped after {Math.Max(0, (int)listened.TotalSeconds)} s, too short to judge the trunk ({MinListen.TotalSeconds:0} s needed). " +
                  "Next step: press Start listening again.");

        if (!TryParseMac(macText, out var mac, out var macError)) return No(macError!);

        var plan = MstpJoinPlanner.Plan(snapshot, listen.Baud, mac, latencyMs, listen.SurveyedAt(now));
        if (!plan.CanJoin)
            return new(false, $"Not safe to join, so nothing will be sent: {plan.Refusals[0].Title}. The reasons are listed under \"If you join\".", plan);
        if (plan.IsExpired(now)) return new(false, plan.ExpiredText(now), plan);
        return new(true, $"Safe to join as master MAC {plan.Mac} (Max_Master {plan.MaxMaster}). Joining transmits on the trunk, and you type JOIN to confirm.", plan);

        static MstpJoinOffer No(string why) => new(false, why, null);
    }

    /// <summary>
    /// After JOIN was typed and the listen stopped (the port is closed): may BACprobe go ahead with <paramref name="final"/>, the plan
    /// made from everything heard up to that moment? Null = yes. Otherwise the reason, with likely cause and next step. The tech agreed
    /// to <paramref name="agreed"/>: the final plan must still allow joining with the same MAC and Max_Master, and the agreed one must not
    /// be too old (typing JOIN can take a while).
    /// </summary>
    public static string? ConfirmHandover(MstpJoinPlan agreed, MstpJoinPlan final, string port, DateTimeOffset now)
    {
        const string after = " Nothing was sent, and the adapter has been let go.";
        if (agreed.IsExpired(now)) return agreed.ExpiredText(now);
        if (!final.CanJoin)
            return $"Not joining: the trunk changed while you were confirming ({final.Refusals[0].Title}).{after} " +
                   $"Likely cause: something on the trunk changed in the last moments of the listen. Next step: press Start listening on {port}, read the reasons under \"If you join\", then decide again.";
        if (final.Mac != agreed.Mac)
            return $"Not joining: you agreed to MAC {agreed.Mac}, but by the end of the listen BACprobe would have used MAC {final.Mac}.{after} " +
                   $"Likely cause: a device started using MAC {agreed.Mac} while you were confirming. Next step: press Start listening on {port}, then join again with the new address.";
        if (final.MaxMaster != agreed.MaxMaster)
            return $"Not joining: you agreed to Max_Master {agreed.MaxMaster}, but by the end of the listen it would have been {final.MaxMaster}.{after} " +
                   $"Likely cause: a master above MAC {agreed.MaxMaster - MstpJoinPlanner.MaxMasterMargin} started transmitting while you were confirming. " +
                   $"Next step: press Start listening on {port}, then join again.";
        if (final.IsExpired(now)) return final.ExpiredText(now);
        return null;
    }
}
