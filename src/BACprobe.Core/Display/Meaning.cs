using BACprobe.Core.Browsing;

namespace BACprobe.Core.Display;

/// <summary>
/// What a coloured piece of text means. Each meaning has exactly one colour, the same in every window (Themes/Light.xaml and
/// Themes/Dark.xaml, key <see cref="Meanings.BrushKey"/>), and the text beside it always says the same thing in words, so the colour is
/// never the only signal.
/// </summary>
public enum Meaning
{
    /// <summary>Plain text: no meaning colour.</summary>
    None,
    /// <summary>Red: something is broken: a point in fault, a Problem finding, a failed pre-flight check, a damaged frame, a read that failed, a life-safety alarm.</summary>
    Fault,
    /// <summary>Amber: needs attention: a point in alarm, a Warning finding or pre-flight check, a life-safety priority.</summary>
    Alarm,
    /// <summary>Magenta: the point is out of service (the controller ignores its real input or program).</summary>
    OutOfService,
    /// <summary>Violet: someone commanded the point at a priority (overridden).</summary>
    Override,
    /// <summary>Green: passed, done.</summary>
    Ok,
    /// <summary>Blue: for information.</summary>
    Info,
    /// <summary>Teal: a value that just changed, or differs between the two sides of a comparison.</summary>
    Changed,
}

public static class Meanings
{
    /// <summary>Every meaning that has a colour.</summary>
    public static IReadOnlyList<Meaning> Coloured { get; } = [.. Enum.GetValues<Meaning>().Where(m => m != Meaning.None)];

    /// <summary>The theme dictionaries' brush for a meaning ("FaultBrush"); null for <see cref="Meaning.None"/>.</summary>
    public static string? BrushKey(Meaning meaning) => meaning == Meaning.None ? null : meaning + "Brush";

    /// <summary>The colour of a point's worst problem: fault, then alarm, then out of service; None for a healthy point.</summary>
    public static Meaning ForProblem(PointProblemKind? kind) => kind switch
    {
        PointProblemKind.Fault => Meaning.Fault,
        PointProblemKind.Alarm => Meaning.Alarm,
        PointProblemKind.OutOfService => Meaning.OutOfService,
        _ => Meaning.None,
    };

    /// <summary>
    /// One colour for a whole point, where only one fits (the folder tree, the watch list's Status): its worst problem first, since a fault
    /// behind an override is what needs looking at, else the override. The words beside it name both.
    /// </summary>
    public static Meaning ForPoint(ObjectSummary point) =>
        point.WorstProblem is { } worst ? ForProblem(worst) : point.IsOverridden ? Meaning.Override : Meaning.None;
}
