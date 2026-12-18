using System.Globalization;
using System.Net;
using System.Text;
using BACprobe.Core.Browsing;
using BACprobe.Core.Discovery;
using BACprobe.Core.Writing;

namespace BACprobe.Core.Reporting;

/// <summary>
/// Writes a <see cref="HandoverReport"/> as one self-contained HTML file: inline CSS, no script, nothing loaded from anywhere (a
/// Content-Security-Policy says so too, in case anything ever slipped through), so it opens in any browser on a customer's PC, offline,
/// and prints cleanly (the print styles drop the colour panels' backgrounds and keep table rows whole). Every piece of text, from a
/// device or typed by the tech, goes through <see cref="Text"/>: device text is untrusted.
/// </summary>
public static class HandoverHtml
{
    public static string Render(HandoverReport r)
    {
        var input = r.Input;
        var h = new StringBuilder();
        var title = input.JobName.Trim().Length > 0 ? input.JobName.Trim() : "BACprobe visit";

        h.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n");
        h.Append("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\">\n");
        h.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
        h.Append("<title>Handover report - ").Append(Text(title)).Append("</title>\n<style>").Append(Css).Append("</style>\n</head>\n<body>\n");

        // Header
        h.Append("<header>\n<p class=\"kicker\">Handover report</p>\n<h1>").Append(Text(title)).Append("</h1>\n<p class=\"meta\">Made ")
            .Append(Text(When(input.MadeAt))).Append(" (").Append(Text(Offset(input.MadeAt))).Append(") with BACprobe")
            .Append(input.AppVersion.Length > 0 ? " " + Text(input.AppVersion) : "").Append(".</p>\n");
        if (input.SavedJobAt is { } saved)
            h.Append("<p class=\"banner\">Made from a saved job, not a live connection: values are as they were when the job was saved, ")
                .Append(Text(When(saved))).Append(".</p>\n");
        h.Append("<p class=\"screen-only hint\">To keep a PDF, print this page and choose Save as PDF (or Microsoft Print to PDF).</p>\n</header>\n");

        // At a glance
        var leftKnown = input.LeftInPlace is not null;
        h.Append("<section class=\"glance\">\n");
        Tile(h, r.DeviceCount.ToString(CultureInfo.InvariantCulture), "devices found", null);
        Tile(h, r.Problems.Count.ToString(CultureInfo.InvariantCulture), "points to look at", r.Problems.Count > 0 ? "warn" : null);
        Tile(h, leftKnown ? r.LeftByThisSession.Count.ToString(CultureInfo.InvariantCulture) : "?", "left in place by BACprobe",
            !leftKnown || r.LeftByThisSession.Count > 0 ? "bad" : "good");
        Tile(h, r.WriteCount.ToString(CultureInfo.InvariantCulture), "changes logged", null);
        Tile(h, input.Alarms is null ? "-" : r.ActiveAlarms.Count.ToString(CultureInfo.InvariantCulture),
            input.Alarms is null ? "alarms (not read)" : "active alarms", r.ActiveAlarms.Count > 0 ? "warn" : null);
        h.Append("</section>\n");

        // Still in place: first, and flagged, because it is what the next person most needs to know.
        h.Append("<section class=\"flag\">\n<h2>Still in place</h2>\n");
        if (!leftKnown)
            h.Append("<p>A saved job does not record which overrides BACprobe left. The overridden points as saved are listed below; " +
                     "the change log shows what was written.</p>\n");
        else if (r.LeftByThisSession.Count == 0)
            h.Append("<p class=\"ok\">Nothing BACprobe changed is still in place: every override was released.</p>\n");
        else
        {
            h.Append("<p><strong>BACprobe left these in place</strong> (this visit, or an earlier session it was asked about after the scan). They stay until someone releases them.</p>\n");
            Table(h, ["Device", "Point", "Held as", "Value now"], r.LeftByThisSession.Select(l => (IReadOnlyList<string>)
            [
                DeviceText(l.Override.Device.InstanceId, l.Override.DeviceName),
                $"{l.Override.ObjectName} ({BacnetNames.ObjectLabel(l.Override.Point)})",
                l.Override.HeldAs + l.Override.UnconfirmedNote,
                l.CurrentValue ?? "-",
            ]));
        }
        // From a saved job nobody knows who wrote a slot, so the heading must not say "someone else".
        h.Append(leftKnown ? "<h3>Overridden by someone else, or before this visit</h3>\n"
                           : "<h3>Overridden points, as saved</h3>\n");
        if (r.OverriddenByOthers.Count == 0)
            h.Append("<p>").Append(AnyPointsRead(input) ? "None found at priority 8 (Manual Operator) or higher." : "Not known: no points were read.").Append("</p>\n");
        else
            Table(h, ["Device", "Point", "Name", "Value now", "Held at"], r.OverriddenByOthers.Select(o => (IReadOnlyList<string>)
            [
                DeviceText(o.Device.Device.InstanceId, o.Device.Name),
                BacnetNames.ObjectLabel(o.Point.Id),
                o.Point.Name ?? "-",
                o.Point.FullValueText,
                string.Join("; ", o.Slots.Select(s => $"{s.Priority} ({BacnetNames.PriorityName(s.Priority)}) = {StateText.Label(o.Point.Id.type, s.ValueText, o.Point.StateNames)}")),
            ]));
        h.Append("</section>\n");

        // Changes made
        h.Append("<section>\n<h2>Changes made</h2>\n");
        if (input.IsFromSavedJob)
            WriteTable(h, input.EarlierWrites, "Nothing was written, as far as this job's log shows.");
        else
        {
            h.Append("<h3>This session</h3>\n");
            WriteTable(h, input.SessionWrites, "Nothing was written in this session.");
            if (input.EarlierWrites.Count > 0)
            {
                h.Append("<h3>Earlier, from the job file</h3>\n");
                WriteTable(h, input.EarlierWrites, "");
            }
        }
        h.Append("</section>\n");

        // Problem points
        h.Append("<section>\n<h2>Points to look at</h2>\n");
        if (r.Problems.Count == 0)
            h.Append("<p>").Append(AnyPointsRead(input) ? "No point is in fault, in alarm, out of service or overridden." : "Not known: no points were read.").Append("</p>\n");
        else
            Table(h, ["Device", "Point", "Name", "Value", "What", "Likely cause and next step"], r.Problems.Select(p => (IReadOnlyList<string>)
            [
                DeviceText(p.Device.Device.InstanceId, p.Device.Name),
                BacnetNames.ObjectLabel(p.Point.Id),
                p.Point.Name ?? "-",
                p.Point.FullValueText,
                p.Problems,
                p.Explanation,
            ]), multilineColumn: 5);
        h.Append("</section>\n");

        // Alarms
        h.Append("<section>\n<h2>Active alarms</h2>\n");
        if (input.Alarms is not { } alarms)
            h.Append("<p>Not read").Append(input.IsFromSavedJob ? " (a saved job does not keep alarms)." : " on this connection.").Append("</p>\n");
        else
        {
            h.Append("<p class=\"meta\">As last read or updated ").Append(Text(When(alarms.ReadAt))).Append(".</p>\n");
            if (r.ActiveAlarms.Count == 0) h.Append("<p class=\"ok\">No active or unacknowledged alarms.</p>\n");
            else
                Table(h, ["Device", "Point", "State", "Since", "Not acknowledged", "Explanation"], r.ActiveAlarms.Select(e => (IReadOnlyList<string>)
                [
                    DeviceText(e.Device.InstanceId, e.Device.DisplayName),
                    $"{e.DisplayName} ({e.ObjectLabel})",
                    e.StateText,
                    e.SinceText,
                    e.NeedsAck ? e.UnackedText : "-",
                    Alarms.EventText.Explanation(e),
                ]), multilineColumn: 5);
        }
        h.Append("</section>\n");

        // Network check and device health
        h.Append("<section>\n<h2>Network check and device health</h2>\n");
        if (input.Findings is not { } findings)
            h.Append("<p>Not available").Append(input.IsFromSavedJob ? " (a saved job does not keep it)." : ": no scan has run on this connection.").Append("</p>\n");
        else if (findings.Count == 0)
            h.Append("<p class=\"ok\">No problems found: no duplicate device numbers or addresses, and every device answered normally.</p>\n");
        else
            Table(h, ["", "Finding", "Detail", "Likely cause", "Next step"], findings.OrderByDescending(f => f.Severity).Select(f => (IReadOnlyList<string>)
            [
                f.Severity switch { FindingSeverity.Problem => "Problem", FindingSeverity.Warning => "Warning", _ => "Info" },
                f.Title, f.Detail, f.LikelyCause, f.NextStep,
            ]), severityColumn: true);
        h.Append("</section>\n");

        // Devices found
        h.Append("<section>\n<h2>Devices found</h2>\n");
        if (input.Devices.Count == 0) h.Append("<p>No devices.</p>\n");
        else
            Table(h, ["Device", "Name", "Address", "Vendor", "Model", "Firmware", "Points"], input.Devices.OrderBy(d => d.Device.InstanceId).Select(d => (IReadOnlyList<string>)
            [
                d.Device.InstanceId.ToString(CultureInfo.InvariantCulture),
                d.Name,
                d.Device.AddressText,
                d.Device.VendorName ?? $"vendor {d.Device.VendorId}",
                d.Device.ModelName ?? "-",
                d.Device.FirmwareRevision ?? "-",
                d.Points is { } pts ? pts.Count(p => p.Id.type != System.IO.BACnet.BacnetObjectTypes.OBJECT_DEVICE).ToString(CultureInfo.InvariantCulture) : "not read",
            ]));
        h.Append("</section>\n");

        // Notes
        h.Append("<section>\n<h2>Notes</h2>\n");
        if (r.Notes.Count == 0) h.Append("<p>No notes.</p>\n");
        else
            foreach (var n in r.Notes)
                h.Append("<div class=\"note\"><p class=\"about\">").Append(Text(n.About)).Append("</p><p>").Append(Text(n.Text, multiline: true)).Append("</p></div>\n");
        h.Append("</section>\n");

        // Connection
        h.Append("<section>\n<h2>Connection</h2>\n<dl>\n");
        h.Append("<dt>Connected by</dt><dd>").Append(Text(input.Connection ?? "Not known")).Append("</dd>\n");
        if (input.Bbmd is { Length: > 0 } bbmd) h.Append("<dt>BBMD</dt><dd>").Append(Text(bbmd)).Append("</dd>\n");
        h.Append("</dl>\n</section>\n");

        // Gaps
        h.Append("<section>\n<h2>Not included, and why</h2>\n");
        if (r.NotIncluded.Count == 0) h.Append("<p>Nothing left out.</p>\n");
        else
        {
            h.Append("<ul>\n");
            foreach (var g in r.NotIncluded) h.Append("<li>").Append(Text(g)).Append("</li>\n");
            h.Append("</ul>\n");
        }
        h.Append("</section>\n");

        h.Append("<footer>Made by BACprobe on this PC. Nothing in this report was sent anywhere.</footer>\n</body>\n</html>\n");
        return h.ToString();
    }

    private static bool AnyPointsRead(HandoverInput input) => input.Devices.Any(d => d.Points is not null);

    private static void WriteTable(StringBuilder h, IReadOnlyList<WriteLogEntry> entries, string empty)
    {
        if (entries.Count == 0)
        {
            if (empty.Length > 0) h.Append("<p>").Append(Text(empty)).Append("</p>\n");
            return;
        }
        Table(h, ["Time", "Device", "Point", "Action", "Priority", "Result"], entries.OrderBy(e => e.Time).Select(e => (IReadOnlyList<string>)
        [
            When(e.Time),
            DeviceText(e.DeviceInstance, e.DeviceName),
            e.Point,
            e.Action,
            e.Priority is >= 1 and <= 16 ? $"{e.Priority} ({BacnetNames.PriorityName(e.Priority)})" : "-",
            ResultText(e),
        ]), resultColumn: 5);
    }

    /// <summary>OK, Blocked (read-only mode refused it before anything was sent) or Failed (sent, and refused or not answered).</summary>
    public static string ResultWord(WriteLogEntry e) =>
        e.Success ? "OK" : e.Result.StartsWith("blocked", StringComparison.OrdinalIgnoreCase) ? "Blocked" : "Failed";

    /// <summary>The result cell: "OK: accepted", "Blocked: read-only mode", "Failed: timed out".</summary>
    public static string ResultText(WriteLogEntry e)
    {
        var word = ResultWord(e);
        var detail = word == "Blocked" ? e.Result["blocked".Length..].TrimStart(':', ' ') : e.Result;
        return detail.Length == 0 ? word : $"{word}: {detail}";
    }

    private static void Tile(StringBuilder h, string number, string label, string? tone) =>
        h.Append("<div class=\"tile").Append(tone is null ? "" : " " + tone).Append("\"><span class=\"n\">").Append(Text(number))
            .Append("</span><span class=\"l\">").Append(Text(label)).Append("</span></div>\n");

    private static void Table(StringBuilder h, IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows,
        int multilineColumn = -1, bool severityColumn = false, int resultColumn = -1)
    {
        h.Append("<table>\n<thead><tr>");
        foreach (var head in headers) h.Append("<th>").Append(Text(head)).Append("</th>");
        h.Append("</tr></thead>\n<tbody>\n");
        foreach (var row in rows)
        {
            h.Append("<tr>");
            for (var i = 0; i < row.Count; i++)
            {
                // Class names come from a fixed list, never from the cell's text.
                var cls = severityColumn && i == 0 ? ClassFor("sev", row[0])
                    : i == resultColumn ? ClassFor("res", row[i].Split(':')[0])
                    : "";
                h.Append("<td").Append(cls).Append('>').Append(Text(row[i], multiline: i == multilineColumn)).Append("</td>");
            }
            h.Append("</tr>\n");
        }
        h.Append("</tbody>\n</table>\n");
    }

    private static readonly string[] KnownWords = ["problem", "warning", "info", "ok", "blocked", "failed"];

    private static string ClassFor(string kind, string word)
    {
        var w = word.Trim().ToLowerInvariant();
        return KnownWords.Contains(w) ? $" class=\"{kind} {w}\"" : "";
    }

    private static string DeviceText(uint instance, string name) => $"{instance} \"{name}\"";

    private static string When(DateTimeOffset t) => t.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string Offset(DateTimeOffset t)
    {
        var o = t.ToLocalTime().Offset;
        return $"PC time, UTC{(o < TimeSpan.Zero ? "-" : "+")}{o.Duration():hh\\:mm}";
    }

    /// <summary>
    /// Text made safe for the page: characters that could hide or disguise what a line says (control characters, the Unicode line and
    /// paragraph separators, bidirectional overrides) are shown as \uXXXX, then everything is HTML-encoded. With <paramref name="multiline"/>,
    /// line breaks are kept as line breaks (notes and explanations); otherwise they are shown as \n. A tab becomes a space.
    /// </summary>
    public static string Text(string? text, bool multiline = false)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var c in text.Replace("\r\n", "\n"))
        {
            if (c == '\n') sb.Append(multiline ? "\n" : "\\n");
            else if (c == '\t') sb.Append(' '); // a tab (a note pasted from a spreadsheet) hides nothing: show it as a space
            else if (char.IsControl(c) || c is '\u2028' or '\u2029' || c is >= '\u202A' and <= '\u202E' || c is >= '\u2066' and <= '\u2069' ||
                     c is '\u200E' or '\u200F' or '\u061C')
                sb.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
            else sb.Append(c);
        }
        var encoded = WebUtility.HtmlEncode(sb.ToString());
        return multiline ? encoded.Replace("\n", "<br>") : encoded;
    }

    private const string Css = """

        :root { color-scheme: light; --ink:#1b1f24; --muted:#59626e; --line:#d6dbe1; --bad:#b3261e; --bad-bg:#fdecea; --warn:#8a5a00;
                --warn-bg:#fff4dc; --good:#1e6b3a; --good-bg:#e7f4ec; --head:#f3f5f7; }
        * { box-sizing: border-box; }
        body { font: 14px/1.45 "Segoe UI", system-ui, -apple-system, Arial, sans-serif; color: var(--ink); margin: 0 auto; max-width: 1100px; padding: 24px 28px 40px; }
        header { border-bottom: 2px solid var(--ink); padding-bottom: 10px; margin-bottom: 18px; }
        .kicker { text-transform: uppercase; letter-spacing: .08em; font-size: 12px; color: var(--muted); margin: 0; }
        h1 { font-size: 26px; margin: 2px 0 4px; overflow-wrap: anywhere; }
        h2 { font-size: 18px; margin: 26px 0 8px; padding-bottom: 4px; border-bottom: 1px solid var(--line); }
        h3 { font-size: 15px; margin: 16px 0 6px; }
        p { margin: 6px 0; }
        .meta { color: var(--muted); }
        .hint { color: var(--muted); font-size: 12px; }
        .banner { background: var(--warn-bg); border-left: 4px solid var(--warn); padding: 8px 10px; }
        .ok { color: var(--good); }
        .glance { display: flex; flex-wrap: wrap; gap: 10px; }
        .tile { flex: 1 1 150px; border: 1px solid var(--line); border-radius: 8px; padding: 10px 12px; }
        .tile .n { display: block; font-size: 24px; font-weight: 600; }
        .tile .l { color: var(--muted); }
        .tile.bad { border-color: var(--bad); background: var(--bad-bg); } .tile.bad .n { color: var(--bad); }
        .tile.warn { border-color: var(--warn); background: var(--warn-bg); } .tile.warn .n { color: var(--warn); }
        .tile.good .n { color: var(--good); }
        .flag { border: 2px solid var(--bad); border-radius: 8px; padding: 2px 14px 12px; margin-top: 22px; }
        .flag h2 { color: var(--bad); border-bottom-color: var(--bad); }
        table { width: 100%; border-collapse: collapse; margin: 6px 0 4px; font-size: 13px; }
        th, td { text-align: left; vertical-align: top; padding: 5px 8px; border-bottom: 1px solid var(--line); overflow-wrap: break-word; }
        td:last-child { overflow-wrap: anywhere; }
        th { background: var(--head); font-weight: 600; overflow-wrap: normal; }
        td.sev.problem, td.res.failed { color: var(--bad); font-weight: 600; }
        td.sev.warning, td.res.blocked { color: var(--warn); font-weight: 600; }
        td.res.ok { color: var(--good); }
        .note { border-left: 3px solid var(--line); padding: 2px 10px; margin: 8px 0; }
        .note .about { font-weight: 600; margin-bottom: 2px; }
        dl { display: grid; grid-template-columns: max-content 1fr; gap: 4px 16px; } dt { color: var(--muted); } dd { margin: 0; }
        ul { padding-left: 20px; } li { margin: 4px 0; }
        footer { margin-top: 30px; color: var(--muted); font-size: 12px; border-top: 1px solid var(--line); padding-top: 8px; }
        @page { margin: 14mm 12mm; }
        @media print {
          body { max-width: none; padding: 0; font-size: 11pt; }
          .screen-only { display: none; }
          thead { display: table-header-group; }
          tr, .tile, .note { break-inside: avoid; }
          h2, h3 { break-after: avoid; }
          .tile, .banner, th { -webkit-print-color-adjust: exact; print-color-adjust: exact; }
        }

        """;
}
