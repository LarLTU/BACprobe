namespace BACprobe.Core.ToolWindows;

/// <summary>What a Chart press does when its opener already has a chart open.</summary>
public enum ChartReuseChoice
{
    /// <summary>Nothing open: open one.</summary>
    Open,

    /// <summary>The open chart already shows exactly these points: bring it forward, samples kept.</summary>
    BringForward,

    /// <summary>Other points, and the open chart has no samples yet: nothing is lost, so close it and open the new one.</summary>
    Replace,

    /// <summary>Other points, and the open chart has samples: ask before discarding them (keeping it is the safe answer).</summary>
    AskFirst,
}

/// <summary>One chart per opener (the watch list, the point list): what a new Chart press does with the one that is open.</summary>
public static class ChartReuse
{
    /// <param name="open">The points the open chart shows, or null when no chart is open for this opener.</param>
    /// <param name="samples">Samples the open chart holds (discarded if it closes).</param>
    /// <param name="requested">The points this press asks for. The same points in another order are the same chart.</param>
    public static ChartReuseChoice Decide<TPoint>(IEnumerable<TPoint>? open, int samples, IEnumerable<TPoint> requested)
    {
        if (open is null) return ChartReuseChoice.Open;
        var wanted = requested.ToHashSet();
        if (wanted.SetEquals(open)) return ChartReuseChoice.BringForward;
        return samples > 0 ? ChartReuseChoice.AskFirst : ChartReuseChoice.Replace;
    }

    /// <summary>The question for <see cref="ChartReuseChoice.AskFirst"/>: headline and body (keep is the safe answer).</summary>
    public static (string Headline, string Body) Question(int samples, int openPoints, int requestedPoints) =>
        ($"Replace the open chart and discard its {Count(samples, "sample")}?",
         $"A chart is already open from here, showing {Count(openPoints, "point")}. Charting the {Count(requestedPoints, "point")} now picked " +
         "replaces it, and its samples are only kept while it is open. To keep them, choose Keep the open chart and use Export in it first.");

    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";
}
