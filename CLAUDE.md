# BACprobe — project guide for Claude

BACprobe is a free, open-source (MIT) Windows BACnet explorer for building-automation technicians.
It must be easy for a brand-new BMS tech and fast for an experienced one.
Full research and plan: https://claude.ai/code/artifact/9a36dbdb-bbd9-4b84-9254-080340b72c75

## Decisions (settled — don't relitigate)
- Community tool, MIT license, published at https://github.com/LarLTU/BACprobe. No BTL listing.
- Windows only. C# on .NET 10, WPF UI (Fluent theme via `ThemeMode`; suppress WPF0001 if needed).
- Solo developer (Larry, a BAS/BACnet field tech). Keep each phase small and shippable.
- Standard BACnet objects only. Proprietary objects/properties show as "vendor-specific" with raw values.
- Schedules and calendars are deliberately NOT planned: Larry's field experience is that a BACnet troubleshooting tool does not need them. Parked on the back burner; do not propose them again unless asked.
- Field sites mostly run MS/TP at 38.4k or 76.8k, so active MS/TP master over an FTDI USB-RS485 adapter is in scope (Phase 3). Warn at 19.2k and below.

## Solution layout
- `src/BACprobe.Core` (net10.0): networking pre-flight, BACnet session/discovery. No UI code.
- `src/BACprobe.Cli` (net10.0 exe): test harness, e.g. `bacprobe adapters`, `bacprobe preflight`, `bacprobe discover`.
- `src/BACprobe.App` (net10.0-windows, WPF, CommunityToolkit.Mvvm).
- `tests/BACprobe.Core.Tests` (xunit): pure logic only (subnet math, pre-flight rules).
- Central package versions in `Directory.Packages.props`; shared settings in `Directory.Build.props`.

## BACnet library notes (NuGet `BACnet` 4.0.0, namespace `System.IO.BACnet`)
- Source: https://github.com/ela-compil/BACnet (tag v4.0.0). Check signatures there before guessing.
- Transport: `new BacnetIpUdpProtocolTransport(port, useExclusivePort: false, localEndpointIp: "<nic ip>")`.
  Always pass the selected NIC's IP; with several NICs and no IP, `Start()` throws.
  Non-exclusive mode binds 0.0.0.0:47808 with ReuseAddress (shared, for broadcasts) plus an ephemeral
  unicast port on the NIC, so it can coexist with other BACnet tools on the same PC.
  With a NIC IP set, Who-Is goes to that subnet's directed broadcast.
- Client: `new BacnetClient(transport, timeoutMs, retries)`, then `Start()`. `Dispose()` when done.
- Discovery: `client.OnIam += (sender, adr, deviceId, maxApdu, segmentation, vendorId) => ...`; `client.WhoIs(low, high)` (-1 = no limit).
- Reads: `ReadPropertyAsync(adr, BacnetObjectId, BacnetPropertyIds, ...)` returns `IList<BacnetValue>`.
  `ReadPropertyMultipleAsync(adr, BacnetObjectId, IList<BacnetPropertyReference>, ...)` returns `IList<BacnetReadAccessResult>`
  (fields `objectIdentifier`, `values`; each `BacnetPropertyValue` has `property`, `value`).
  A per-property error comes back as a `BacnetValue` with tag `BACNET_APPLICATION_TAG_ERROR`.
- Errors and timeouts are thrown as plain `System.Exception` ("Error from device: …", "Wait Timeout"); `TimeoutException` after retries on async calls,
  EXCEPT `ReadPropertyAsync` and the params-array `ReadPropertyMultipleAsync`, which throw a plain `Exception` "Failed to read property ..." /
  "Failed to read multiple properties ..." (no "timeout" in it). Always classify with `BacnetFailure.IsTimeout` (or `IsTimeoutMessage`), never by
  searching the message for "timeout": a device's own "Error from device: ... ERROR_CODE_TIMEOUT" or "Abort ... TSM_TIMEOUT" is an answer, not silence.
- Writes: `WritePropertyAsync(adr, objectId, propertyId, values, priority: …)`.
- MS/TP: `SerialTransport.Mstp(...)` from the separate `BACnet.Serial` package (Phase 2/3).

## Phase 1 scope (current): BACnet/IP explorer MVP
1. Connect wizard with pre-flight checks: adapter up, valid IPv4 (not 169.254), UDP 47808 bindable,
   name the process holding 47808 (Windows `GetExtendedUdpTable`), warn on virtual adapters and duplicate subnets,
   and warn when Windows Firewall would drop incoming UDP 47808 (`FirewallInspector` + `PreflightRules.CheckFirewall`; never a Fail).
2. Discovery: Who-Is (optional instance range), collect I-Am, then enrich each device
   (object-name, vendor-name, model-name, firmware) with ReadPropertyMultiple, falling back to ReadProperty.
3. Device tree, object list, property read; writes with a plain-English priority picker and a write log.
4. Foreign-device registration to a BBMD; CSV/Excel/EDE export; job files (SQLite).
Gate: a new tech finds and safely overrides a point with no help.

## Guardrails (product rules)
- Never write to a device without a confirmation that names the priority in plain English (8 = Manual Operator).
- Log every write; before disconnecting, list overrides this session left in place and offer to release them.
  A write log file that cannot be written never blocks or fails a write: `WriteLog.FileFailed` fires once per failure streak
  (`WriteLogErrors.Explain`: read-only/permissions, locked by another program, disk full, folder gone). The app adds a "!!" line to the
  write-log drawer, sets the status bar and shows `Prompts.ForWriteLogProblem` (posted, so the write flow never waits on it; `ShowWriteLogProblem`
  puts it in front of the active tool window and skips it once the main window has closed, e.g. a release on the way out); the CLI prints
  a WARNING on stderr at once and "NOT logged to ..." instead of "Logged to ...", keeping the exit code (it describes the device).
- Every error shown to the user gets a likely cause and a next step.
- Fully local: no cloud calls, no telemetry.

## Working agreements
- Build with `dotnet build BACprobe.slnx`; run tests with `dotnet test`.
- Keep Core free of WPF references so it stays testable.
- Commit messages: short imperative subject line.
- CI: `.github/workflows/ci.yml` builds, tests and publishes on every push to main and every PR (zip kept 14 days as a run artifact).
  Releases: push a `vX.Y.Z` tag (`-suffix` = pre-release) and `release.yml` attaches the zip and its `.sha256`. Both use
  `build/publish.ps1` (self-contained single-file win-x64, compressed, native libs inside; app at the zip root, CLI in `cli\`; no trimming,
  WPF is not trim-safe). The download is not code-signed (SmartScreen warns). Do not run a freshly published `BACprobe.App.exe` casually:
  pre-flight binds UDP 47808, so a new exe path makes Windows Firewall prompt and add a rule.

## Phase 1 status (all 4 scope items built; only the gate test remains)
Everything below was verified against `bacprobe simulate` (fake devices + fake BBMD) only. No real device has been tried yet.
The gate ("a new tech finds and safely overrides a point with no help") is described in `docs/gate-test-plan.md`.

Core layout (`src/BACprobe.Core`): `Networking` (adapters, pre-flight rules, port owner), `Discovery` (Who-Is, enrich),
`Browsing` (object list, properties, `BacnetNames` formatting), `Writing` (confirmation text, write log, override tracker),
`Bbmd` (foreign-device registration), `Export` (CSV/xlsx/EDE), `Jobs` (SQLite `.bacprobe`), `Simulation`.
CLI commands: adapters, preflight, discover, objects, read, write, release, export, job (save|show), simulate.

Phase 2 started: live values. `Live/LiveWatcher` keeps a device current with COV (`CovSession`: unconfirmed subscriptions, renewed at half the lifetime, cancelled on exit; `CloseAsync` cancels and awaits a renewal in flight BEFORE sending the cancellations, so a late renewal cannot re-subscribe a point, and a subscribe that was on the wire when its caller gave up is cancelled too) and polls points the device refuses (`DeviceBrowser.RefreshValuesAsync`), plus a 30 s safety poll (notifications can be lost, devices forget subscriptions on restart, and COV does not carry priority arrays). App toggle + `bacprobe watch`. The simulator supports COV (`--no-cov` makes the last device refuse, `--cov-limit n` caps subscriptions) and drifts analog inputs (`--still` stops that). Subscription process ids come from one process-wide counter: the device keys on (subscriber, id, object).

Trend logs: `Trends/` (`TrendLogReader` reads settings + pages through records by position with ReadRange and returns a `TrendHistory` (records + `Lost`, with `Problem` text); `TrendRecordDecoder` splits a page into records by their tags first (`LogRecordFraming`, pure) and decodes each alone, so a record the library cannot decode is listed with its raw bytes as `TrendRecordKind.Other` and bytes that cannot be split are counted as lost, the read position still moving past them (`TrendPage.Account`); `TrendStats`; `TrendExporter`). App: "View trend..." opens `TrendWindow` (custom `TrendChart` control, no chart library). NaN and infinity (many controllers log NaN for a failed sensor) are gaps: `TrendStats.Runs`/`DrawableRuns` split the line there, `Summarize` and `MultiTrend.RangeOf` leave them out, `LiveTrend.Series` gives NaN for a value that is not a number (a missed reading is still left out), and `TrendExporter` writes them to Excel as text (ClosedXML throws on a NaN number). The simulator has two trend logs (a record every 10 s, 300/120 records of history) and answers ReadRange in small pages to force paging.

Network check: `DiscoveryService` keeps EVERY I-Am (`Heard`), not just the first per device number, because a duplicate would otherwise be invisible; devices, `Heard` and `Routers` are per scan (each `WhoIsAsync` starts a fresh set: an MS/TP trunk stays joined between scans, so a cumulative list showed devices that had gone); `NetworkCheck.Analyze` finds conflicts and `NetworkCheck.Compare` diffs against a saved job (IP only: a changed port is not a move). Simulator: `--dup`, `--unassigned`.

Point search: `Search/PointSearch` (pure; all words must match, name hits rank first, `is:overridden`). App: `FindWindow` over the same index as Export all (`_pointCache`); `GoToPointAsync(DeviceKey, id)` (from Find, Who-Has answers and Alarms) selects exactly the device the row came from (number AND address, `Discovery/DeviceKey`, `DeviceLookup.Find`), waits for THAT device's object list (`_objectsDevice`/`_objectsLoad`, never whatever list is showing), gives up quietly if the tech picks another device meanwhile or a newer Go to point starts, and switches the Show filter to All points when it hides the point. CLI: `bacprobe find`.

Routers / network map: `AddressInfo` (the library reports a device behind a router as the ROUTER's address (net 0) plus `RoutedSource` holding the real network and MAC; always go through `AddressInfo`, never `adr.net`); an I-Am-Router-To-Network body is big-endian uint16 network numbers; `DiscoveryService.AskForRouters` sends Who-Is-Router; `NetworkMapBuilder` is pure. `SimulatedRouter` (`--router "1001:3,1002:0;1001:1"`) makes routed devices that are discoverable but NOT readable. Job files (schema 7) store a routed device's own network and MAC (`devices.routed_network`, `routed_mac`) and `SavedDevice.ToDiscovered` rebuilds the address with `AddressInfo.Restore`; files from schema 6 and earlier load without them (router address only).

Write explainer: `DeviceWriter.ExecuteAsync` returns `WriteOutcome.Explanation` (a `PromptContent`). After an accepted write it re-reads the point for up to 3 s (`PointProber`) and `WriteExplainer.ExplainIneffective` names why nothing changed; after a refusal it probes once and `ExplainFailure` explains. Pure logic in `WriteExplainer`; simulator can misbehave via `--stuck` (bv:1 held at priority 5) and `--protected` (av:1 refuses); the damper (ao:1) enforces 0-100. Unverified against real hardware.

State text: `Browsing/StateText` (pure) labels multi-state values with State_Text ("Standby (3)") and binary values with Inactive/Active_Text ("Open (Active)"). `ObjectSummary.StateNames` holds the names (binary as [inactive, active]); `PresentValue` stays raw so live updates and COV compare as before, and `DisplayValue`/`ValueText`/`PriorityArrayText` add the names. Read with the summaries; saved in job files (schema 3, `objects.state_texts`). App: one state dropdown for binary and named multi-state points; CLI `write --value Standby`. Simulator sample devices have MSV/MSO/MSI points.

Live trend (temporary): `Trends/LiveTrend` keeps one point's samples in memory (PC clock, capped at a day of 1 s samples, "no answer" gaps recorded); `LiveTrendSampler` reads through its own copy of the point via `RefreshValuesAsync`, so it never touches the main window's summaries. App: "Trend live..." next to the properties heading opens `LiveTrendWindow` (one point per window, interval 1-60 s, pause, clear, export with `pcClock: true`). Polling only, no COV. Closing the window stops the requests and discards the samples.

Problem points: `Browsing/PointHealth` (pure) decodes Status_Flags (`BacnetBitString.ConvertToInt()` gives `BacnetStatusFlags`) and Reliability, and words each problem with a likely cause and next step. Summaries and live polls read Status_Flags (COV notifications carry it too); Reliability is read only for points in fault (`FillReliabilityAsync`; 0 = asked, no reason given). `ObjectSummary.HasProblem`/`ProblemText`/`ProblemTooltip`. Find filters `is:fault|alarm|oos|problem|overridden` (combinable, plurals accepted). App: Status column, Show filter above the object list, footer counts problems. The filter uses WPF live filtering on `ObjectRow.HasProblem`/`IsOverridden` (a row moves in or out alone, no `Refresh()`, so selection and scroll stay); `ObjectRow.Refresh` returns whether `PointFlags` (pure snapshot of those two) changed, and a live update recounts only then or for the selected point. A new filter test must only use what those two properties show. The filter box above the list (see "Filter boxes") is applied together with it (`PointsFilter.SetAlso`), and its "n of m" replaces the old `PointFilterStatus`. Export: Status column. Job files schema 4 (`status_flags`, `reliability`). Simulator `--faults`: AI 2 open loop at -40, AI 1 in alarm, BV 1 out of service.

BBMD check: `Bbmd/BvlcTables` encodes Read-BDT/Read-FDT and decodes the acks by hand (10-byte entries; NAK = BVLC-Result 0x0020/0x0040); `BbmdTableReader` uses its own UDP socket on the adapter (port 0), so no scan or BACnet connection is needed; `BbmdCheck` (pure) judges: no answer, refused (not a BBMD), empty / only itself, not listing itself, duplicates, one-hop masks, two BBMDs on this PC's subnet, and each peer's own table (one-way = Problem, differing lists, silent or refusing peers). App: "Check BBMD..." next to the BBMD box; CLI `bacprobe bbmd <ip[:port]>`. Simulator: its BBMD answers both reads; `--bbmd-peer` adds a mismatched second BBMD on the next port.

Read-only mode, quick-copy, Out_Of_Service (checklist items 22, 24, 2): "Read-only" toggle in the toolbar (ON by default; remembered in `%LOCALAPPDATA%\BACprobe\settings.json`, and an unreadable setting means read-only; the title bar says READ-ONLY), hides the override and Out_Of_Service panels and makes `DoWriteAsync` refuse, and the same switch is enforced where the write happens: `DeviceWriter.ReadOnly` refuses new writes and Out_Of_Service on (logged as blocked, with likely cause and next step) but still allows releases and putting a point back in service, since giving control back is cleanup. The app follows the same rule: with Read-only on, a point this session overrode shows a "Release my override" box (released at the priority this session wrote) and an out-of-service point still offers "Put back in service". The CLI has no read-only mode. Right-click a device or point to copy address, object ID, name, value or a Wireshark filter (`Browsing/QuickCopy`, pure; the filter field names `bacapp.objectType` / `bacapp.instance_number` are from memory, unverified). Out_Of_Service: `DeviceWriter.SetOutOfServiceAsync` with `OutOfServiceRequest` and the same confirmation dialog and write log; turning it on is tracked as a `TrackedOverride` with priority 0 (`OutOfServicePriority`) so leaving offers to put the point back, and priority 0 prints as no priority in the log. It only toggles the flag; writing Present_Value of an input while out of service is not built (the simulator still refuses it). No CLI command yet.

MS/TP passive monitor (Phase 2, first item of the MS/TP diagnostics list): `Mstp/MstpFrames` (frame record, `MstpCrc` per Annex G, `MstpFrameParser` stream parser that resyncs after noise and skips a data-CRC-damaged frame by its vouched length), `Mstp/MstpBusAnalyzer` (pure: per-MAC stats, token pass taken/not taken, token loop time, utilisation, highest polled MAC; `Findings()` with likely cause and next step: silence, wrong baud, CRC error rate, node never taking the token, the highest master's Max_Master, no token passing (only slaves), busy trunk, slow loop), `Mstp/MstpSampleCapture` (made-up bus: dead MAC 7, the highest master 5 polling up to 8 and wrapping, noise). CLI `bacprobe mstp-monitor --port COMn --baud 38400 [--frames] [--record f]`, `--replay f` (a raw recording has no clock, so `TimingKnown=false` drops load and loop findings), `--list`, `--make-sample f`. Receive-only: it never transmits. Verified only against synthetic bytes and the CRC residuals (0x55 / 0xF0B8), NOT against a real adapter or trunk. `Mstp/MstpAdapterChecks`: `MstpBaudDetector` (pure; `--baud auto` listens 3 s at 9600/19200/38400/57600/76800/115200 and picks the clear winner, or explains why not) and `FtdiLatency` (reads the driver's LatencyTimer from `HKLM\...\Enum\FTDIBUS`, flags over 2 ms; shown by `--list` and before a live listen; detect only, the fix is manual in Device Manager because writing HKLM needs admin). A baud of 19200 or less gets an Info finding. Both are untested against real hardware (registry layout is from memory). WPF window: `MstpWindow` (`MstpViewModel`, also the way to join: see "MS/TP in the app"): port and baud pickers (Auto-detect = `MstpPortCapture.DetectBaud`), Start/Stop, nodes table (double-click filters the frame list to that MAC), findings, live frame list (MAC filter, hide token/polls, pause), FTDI latency banner, Open/Save capture (live runs record to `%LOCALAPPDATA%\BACprobe\mstp\capture-*.bin`, never cleaned up yet), Demo (the made-up trunk, so it works with no adapter; labelled DEMO in the title, strip and summary). `Mstp/MstpMonitor` is the thread-safe session (parser + analyzer + 2000-line log + `Snapshot()`); `MstpMonitor.FromRecording` replays a capture. The serial path in the window is untested on real hardware; Demo and recordings were checked by eye in the running app. Follow-ups: per-node "pickup" time (how long a node takes to start transmitting after being passed the token; avg 15 ms or more is flagged, the standard skips a master after 20 ms; skipped for recordings), and "turn errors": damaged frames arriving straight after a node was given its turn (token or poll), counted once per burst. A node with 20% or more of its turns damaged gets "MAC n's transmissions arrive damaged" (Problem at 50%), whose causes are a duplicate MAC, a bad drop or missing bias/termination, or A/B swapped, and whose next step is to unplug that node and listen again. This is the evidence-tied wiring hint, and also the only duplicate-MAC signal (there is no direct duplicate detection: two devices on one MAC are only visible as collisions). The generic "often misses the token" finding is suppressed when damage explains it. pcap export: `MstpPcap` writes link type 165 (BACNET_MS_TP) with the full wire frame including the 0x55 0xFF preamble, rebuilt from decoded frames (damaged frames are not included); `MstpMonitor.ExportPcap` (last 300000 frames), the window's "Export for Wireshark..." button, and CLI `--pcap`. VERIFIED with Wireshark 4.x `tshark` on the sample capture: every frame decodes as BACnet MS/TP (polls, tokens, ReadProperty APDUs), header and data CRCs show "correct / Checksum Good", and nothing is malformed. That also confirms our CRC code and frame encoding against an independent implementation. The CLI `mstp-monitor` is now a thin console layer over `MstpMonitor`/`MstpPortCapture` (no duplicate serial loop). Still not built: a real adapter/trunk test. Wireshark's MS/TP view is the cross-check once an adapter is available.
Pre-bench fixes (Dec 2026 review; unit tests and synthetic bytes only, bench checklist in `docs/bench-test-plan.md` Part 4b):
- In use = transmitted or was passed the token (`MstpNodeStats.IsInUse`; a master only passes the token to an address that answered its poll). An address that was only POLLED is empty (masters poll every free address for newcomers), so `Nodes`/the snapshot no longer list it and it never blocks a MAC.
- Max_Master finding: polls go up one address at a time, and a master polls only the gap up to its next station, so "a master above the highest poll" is a normal ring, not a low Max_Master (the old finding fired on every ring whose highest master's polls had not been seen yet). Now `MaxMasterSeen`: when a master's polls go above itself and then wrap to a lower address, the last one above is its Max_Master; below 127 it is an Info "Max Master on MAC n is m: devices above MAC m are never found". Only the highest master wraps, so only its setting decides what is ever found.
- Pickup time is measured from the token to the START of the taker's frame (stamps are the last byte, so the frame's own wire time is taken off; a 200-byte answer at 38400 used to look like 52 ms), a damaged frame in between discards the sample, and pickup findings are dropped when the listening adapter's own latency timer is over 2 ms (`ListenerLatencyMs`, passed by the window and CLI from `FtdiLatency`). Bus load is judged only after `MinLoadSeconds` (5 s) and timed from the first frame's first byte (a capture of a moment used to read "100% busy"); the summary says "measuring bus load" until then. BACprobe never transmits while monitoring, so there are no own frames to exclude there.
- Parser: types 32-127 (135-2016 extended frames: COBS data with a 32-bit CRC) are kept as sent and skipped by length without the 16-bit data CRC check, so they are no longer "damaged"; they are NOT decoded (no independent decoder was available to check one against: Wireshark is not installed here now). Their Length field is two less than what follows the header (from memory of the addendum), allowed up to 2047; `MstpFrame.WireImage()` keeps them exact in the pcap. One 0xFF pad octet after a frame is allowed (clause 9.3) and counted in `PadBytes`, not as stray bytes. T_frame_abort: a half-received frame is given up as `MstpErrorKind.Truncated` when the line was quiet for 60 bit times (at least 5 ms, `AbortTicksFor`) AND the next bytes start with a valid header, so a slow PC read never splits a good frame; disabled for recordings. Before, a frame cut off after a good header swallowed the frames after it.

Device health (checklist item 3): `Discovery/DeviceHealth.Check` (pure) adds to the network check, in the app and in `discover`: slow answer (1 s or more), devices that cannot receive segmented requests (one Info line), tiny Max_APDU (under 206), clock off by 5 min or more, duplicate device names. An unspecified Local_Date or Local_Time means "clock unknown" (no skew): the library decodes a fully unspecified time as `DateTime.MaxValue` and an unspecified year alone as 2155; a time with only some fields unspecified comes back with them as 0 and cannot be detected. `EnrichOneAsync` times its first ReadPropertyMultiple (`DiscoveredDevice.ResponseTime`, which includes retries and 8-way parallel load, so it overstates a lone device) and reads Local_Date/Local_Time in the same call (`ClockSkew` = device clock minus PC clock, both local time; a device in another time zone shows hours of skew and the wording says so). Device grid has Response, Max APDU, Segments and Clock columns. Simulator: `--skew <minutes>` on the first device. Job files do not store these yet.

Session notes (checklist item 20): `Jobs/SessionNotes` (pure; a note per device or per point, trimmed, capped at 4000 chars, empty deletes it). Job files are schema 5 (`notes` table; device note stored under object type -1; older files load with none); `JobSnapshot.Notes`/`AllNotes`. App: a Note box under the properties for the selected point, or the device when no point is selected, saved with Save job and restored by Open job (notes are local, never sent to a device, and work in read-only mode). CLI: `job note <file> --device n [--object ai:1] --text "..."` (empty text removes), `job show` lists notes, re-saving a job with `job save --force` keeps them. Notes are not in exports or Find yet.

Compare (checklist item 4): `Browsing/Comparison` (pure) lines two devices' points up by object type and instance (the two Device objects are matched as "the device"), flags different values, points only on one side, and renamed points; live inputs (AI/BI/MSI/pulse/accumulator) are marked and set aside by default because they differ by nature. `CompareProperties` does one object's properties by name. CLI `bacprobe compare --device a --with b [--object av:1] [--all] [--inputs]` (exit 5 = differences found). App: main window "Compare..." opens `CompareWindow` (A/B pickers, Differences only, Set aside live inputs; selecting a row compares that point's properties on both; only while connected, a saved job compares its saved points). Simulator `--differ` changes the second device's Zone Setpoint to 68 and adds AV 900. Values are compared as the full-precision text (`FullValueText`), so 72.125 vs 72.13 is a difference even though both lists show 72.13.

Built-in lessons (checklist item 25): `Learning/Lessons` (pure) holds 15 short lessons (device numbers, duplicate MAC/IP, BBMD, foreign device, routers, slow device, clock, device names, saved job, MS/TP token, MS/TP wiring, baud and FTDI latency, priority array, out of service, a device that stops answering) and `ForFinding` matches a `NetworkFinding` to one by ordered regex rules on its TITLE (first match wins, specific before general). A new finding title needs a rule added there and a case in `LessonsTests`, or it simply has no lesson. App: the shared `FindingRow` template shows a "Learn more: ..." button that opens `LessonWindow` (one reused window, list plus text); main window "Lessons..." opens it on the first lesson. CLI: `bacprobe lesson` lists them, `bacprobe lesson <id>` prints one, and findings print "Lesson: bacprobe lesson <id>". Errors that are not findings (write explainer, point health text, CLI read errors) are NOT linked yet. The lesson text was written from general BACnet knowledge, not checked against the standard line by line; Larry should read it for anything a field tech would disagree with. The window was built but not looked at in the running app.

Watch lists (checklist item 23): `Live/WatchList` (pure; ordered, a point once, capped at 200, kept with the job as schema 6 `watch` table with the point's label so a saved job can show it offline), `Live/WatchSession` (reads every entry once, in parallel across devices, then runs one `LiveWatcher` per device: COV where supported, polling for the rest; per-device status and failure text). App: "Watch" button next to the properties heading adds or removes the selected point; main window "Watch list (n)..." opens `WatchWindow` (device, object, name, value, status, last updated, per-device live status; Remove, Clear all, Refresh). Offline (a saved job) it shows the saved list with saved values. Reads only. `job show` lists the watch list. Verified live against the simulator (3 points on 2 devices by COV); `WatchSession` itself has no automated test because the existing tests do not use real UDP. No CLI command to edit the list.

Alarms (checklist item 10): `Alarms/AlarmReader` asks each device with GetEventInformation, sent and decoded by BACprobe itself (`RawConfirmedRequest` + `EventWire.TryDecodeEventInformation`, following moreEvents page by page); on any refusal or an undecodable answer it falls back to points whose Status_Flags say in alarm or fault and reads their Event_State / Acked_Transitions / Event_Time_Stamps, which cannot see an alarm that cleared unacknowledged (said in an Info finding). Then reads each alarmed point's name, value and (limit alarms) High/Low_Limit and Deadband. Always reads fresh, never from a saved point list. `Alarms/ActiveEvent` + `EventText` (pure): state names, worst-first sort, explanations with likely cause and next step (fault wording reuses `PointHealth`), and `AckTargets`: one acknowledgement per waiting transition (a cleared alarm has two), each echoing the device's time stamp exactly: as its own BYTES (`WireTimeStamp`, `ActiveEvent.StampBytes`, `AckTarget.WireStamp`), never decoded and re-encoded, because the library recomputes the weekday octet and turns any date with an unspecified field into 1/1/1 (sent back as X'FF FF FF FF' or 1901-01-01); time-only stamps, sequence numbers, hundredths and partially unspecified times did survive. The fallback reads Event_Time_Stamps raw too (`RawEncodedDecodedPropertyConfirmedAsync`; if that extra read fails, timeouts included, the decoded stamps are used), a Null where a stamp should be is acked as `EventText.Never` (echoing a Null would make the ack malformed), and the ack itself is encoded by hand (`EventWire.AcknowledgeAlarmRequest`, process id 57 as before) and sent with `RawConfirmedRequest` (sends nothing once its token is cancelled), which takes its invoke id from the library's private `_invokeId` counter via `[UnsafeAccessor]` (so ids never collide with the library's; a library upgrade that renames the field fails the alarm tests) and marks the NPDU expecting-reply (the library's own ack did not); the state sent for "to alarm" is the current alarm state, or OFFNORMAL once it has cleared (unverified how strict real devices are about that). `EventText.Never` is the all-unspecified date+time: the library encoder writes NOTHING for a DATETIME stamp of 1/1/1 unless `PartialTime = BacnetTime.Any` is set. Acknowledging: `DeviceWriter.AcknowledgeAsync(AlarmAckRequest)` (refused in read-only mode, every transition logged in the write log with no priority; ack source "BACprobe (<Windows user>)"), `AckErrors` explains INVALID_TIME_STAMP and friends. No live alarm notifications: receiving them needs BACprobe added to a Notification Class recipient list, which is a device config change; the list is refreshed by hand. CLI `bacprobe alarms [--device n]` (exit 5 = alarms found), `alarms --device n --ack ai:1 [--yes]`. App: main window "Alarms..." opens `AlarmsWindow` (live only, closed on reconnect; Acknowledge and Live are disabled with a hint while read-only, and follow the toolbar toggle while the window is open via `MainViewModel.ReadOnlyModeChanged` -> `AlarmsViewModel.ReadOnlyChanged`; double-click goes to the point). Simulator: `SimulatedDeviceModel` has intrinsic limit alarms with deadband, fault from Reliability, ack checking (wrong time stamp = INVALID_TIME_STAMP); `--faults` now gives AI 1 a high-limit alarm, AI 2 a fault alarm and MSI 1 a cleared, unacknowledged alarm; `--no-events` makes the first device refuse GetEventInformation; GetEventInformation answers 2 events per page. Verified against the simulator over UDP (CLI and the app driven by UI Automation), never against a real controller.

Active MS/TP master (Phase 3; CLI, and now the WPF app, see "MS/TP in the app" below): joins a live trunk as a master using the library's own state machine (`BACnet.Serial` 4.0.0: `SerialTransport.Mstp(port, baud, mac, maxMaster, maxInfoFrames)` returns a `BacnetMstpProtocolTransport`; its timings are fixed constants, T_USAGE_TIMEOUT 95 ms, T_NO_TOKEN 500 ms, Read timeout is `-ETIMEDOUT` (110)). `DiscoveryService.ForTransport(IBacnetTransport)` runs everything (discovery, reads, writes, live, trends, compare, watch) over any transport; BBMD registration throws on MS/TP. It TRANSMITS on a building trunk, so `Mstp/MstpActive.SurveyAsync` always listens first (default 15 s) and `Mstp/MstpJoinPlanner` (pure, unit tested) REFUSES unless: 20+ good frames and at least one master heard, under 5% damaged frames, adapter latency timer not over 2 ms, and a free master MAC (0-127; in use = transmitted or was passed the token, never just polled; auto picks the lowest free from 1 up to the highest address the masters poll; an explicit `--mac` that is in use, 128 or more, is refused and one above the polled range is warned about). A latency timer that cannot be read (port not listed under FTDIBUS: another make of adapter, or our unverified registry path is wrong) is a Warning, NOT a refusal: refusing would turn a bug in the lookup into a hard stop for every adapter, non-FTDI adapters have nothing to read, and a master that answers late is skipped by the others while it is connected (the ring slows, then recovers when BACprobe leaves).
Max_Master (decided by Larry 2026-12-17): `MstpJoinPlanner.MaxMasterFor(mac, highestMasterHeard)` = the highest master heard TRANSMITTING (never below BACprobe's own MAC) + `MaxMasterMargin` (4), capped at 127. Not 127: on its first token the library polls every address after its own up to Max_Master (`PollForMaster`, 95 ms each), so with 127 a BACprobe at MAC 4 next to masters 1-3 held the token for about 124 polls, 12 s, while the ring waited. Not "the highest address polled" either: a wrapping master with Max_Master 127 polls every free address over time, which puts the rule back at 127, and polls are only a lower bound of the masters' settings. The cost: a master above the margin that stayed silent during the listen is not looked for while BACprobe is on. The plan's Info says which value and why, with the first-turn poll count and time (`FirstTurnPolls`) and what 127 would have cost. The loopback test went from about 15 s to 2 s with this.
A listen is trusted for 2 minutes (`MstpJoinPlan.SurveyedAt`, `ValidFor`, `ExpiredText`); `MstpActive.Join` refuses an old or negative plan with `MstpJoinRefusedException` (message has cause and next step) before touching the port. A survey cut short by an unplugged adapter throws instead of judging what it heard.
`Mstp/MstpSerialGuard` (an `IBacnetSerialTransport` between the library and `BacnetSerialPortTransport`; `Join(port, baud, plan, linkLost, echoNoticed)`): the library's serial wrapper turns every port exception into -1, after which its `Idle` loop retries forever without writing (measured on the loopback wire: 26 million reads in 0.5 s) or, in any state that writes, the write throws and the MS/TP thread dies silently (7 of 8 runs); either way requests just time out. The guard counts 3 failed reads in a row (or one failed write) as lost, raises `Lost` once with cause and next step, and throws `MstpLinkLostException` into the library's thread so it stops; a deliberate Close never counts. It also removes an adapter's echo: frames written are queued (the library can send a frame and the token before reading again) and an exact copy arriving first, in order, is dropped; the first differing byte releases everything held and stops expecting echoes. Without it, an echoing adapter never forms a ring (the library takes its own echoed token as "the next station took it", and its own echoed poll or request as an unexpected frame). CLI: the link-lost text, exit code 6, and "Note: This adapter echoes..." once. CLI asks the user to type JOIN (or `--yes`); `bacprobe mstp-discover --port COMn --baud 38400|auto [--mac n]`, and `--mstp COMn` works on objects, read, write, release, watch, trend, compare, routers, export. Known limits: joining and leaving makes the ring pause briefly; BACprobe never leaves cleanly beyond disposing. TESTED ONLY with `LoopbackSerial` (an in-memory wire, `MstpLoopbackTests` and `MstpSerialGuardTests`, about 2 s each since Max_Master is no longer 127; `Pair(echoOnA: true)` makes an echoing adapter): two library masters, one as a stand-in device answering Who-Is and ReadProperty, and BACprobe discovering it and reading its name, also through an echoing wire and through a wire that is unplugged after the ring formed. NEVER tried on a real adapter or trunk; the only serial ports on the dev PC are Bluetooth. First real use must be on a bench trunk, not a customer's.

Code layout (cleanup round 2): `MainViewModel` is split into partial files by job: `MainViewModel.cs` (state, adapter, scan, selection, network check), `.Browse` (structure tree, object list, live values, properties), `.Writes` (overrides, Out_Of_Service, property editor, device actions), `.Tools` (Find, trends, quick-copy, BBMD check, watch, compare, alarms, MS/TP), `.Files` (export, jobs). Row types live in `Rows.cs`; the Note box is `NoteViewModel` (`vm.Note`, bound as `Note.Text` etc.); the alarm window's link to the connection is `AlarmLiveSession`. A device with no name: `DiscoveredDevice.DisplayName` ("device 1001", for sentences) or `ExportName` ("Device 1001", exports and jobs); `DeviceRow.Name` keeps "-" for the grid only. CLI shared bits are in `Program.Helpers.cs`: `NoWhoIsAnswer` and `AskToGoAhead`/`ConfirmOrExit` (--yes skips, redirected input refuses). App Save/Open dialogs go through `FileDialogs` (Save always adds the extension and prompts before overwrite). Still left for later: `MstpMonitor` formats every frame's text under its lock and keeps decoded frames for pcap export (a ring buffer of raw wire bytes would be cheaper); `JobSnapshot` keeps nullable `Notes`/`Watch` with `All*` wrappers because a collection expression cannot be an optional-parameter default.

Learned the hard way:
- `BacnetClient.MaxSegments` defaults to MAX_SEG0 ("send me nothing bigger than one packet"): big object lists and PROP_ALL
  then abort. `DiscoveryService` sets MAX_SEG65. Never ask the device object for PROP_ALL either (it drags in Object_List); `DeviceBrowser` names its properties.
- After 3 timeouts in a row (`BacnetFailure.MaxTimeoutsInARow`) a device counts as not answering: reads, COV subscribe/renew stop
  instead of waiting out every request. Summary batches fit the device's max APDU when it cannot segment; an abort halves the batch.
- Windows Firewall: read it BEFORE anything binds 47808. Binding makes Windows show "allow this app?" and add a temporary
  block rule for the exe while it waits, which looks exactly like a refusal. Rules are per exe path, so every build folder
  gets its own. Read via late-bound `HNetCfg.FwPolicy2` (indexed properties take ONE profile bit, not the combined mask).
- Network category: `NetworkListManager` late-bound, but `GetAdapterId` returns a GUID that late binding cannot carry;
  cast to the `[ComImport]` `INetworkConnection` in `FirewallInspector`. An unidentified network counts as Public.
- Simulator test aids: `--objects n` (big controller, needs segmentation), `--outage after,seconds` (silent, then back with COV
  subscriptions forgotten, like a restart; its port stays the same, unlike restarting `simulate`).
- BBMD registration is confirmed via `transport.Bvlc.MessageReceived` (BVLC-Result); the client method alone gives no feedback. Registrations must be renewed (done at TTL/2).
  Closing a connection (`DiscoveryService.Dispose`, so app rescan/open job/exit and every CLI command) first sends Delete-Foreign-Device-Table-Entry
  (`BvlcTables.DeleteFdtEntryRequest`, Annex J.2.7: 81 08 000A + the entry's IPv4 and port) for the socket's own address, from that socket, and
  waits up to 0.5 s (`ForeignDeviceRegistration.Unregister`, never throws; a NAK 0x0050 or silence is fine, the entry expires by TTL). Only after a
  registration succeeded. The wait is synchronous (Dispose cannot await), so with a silent BBMD a rescan pauses the app for that 0.5 s. Registering the
  same connection with a different BBMD deletes the entry at the old one first. Before this, every connection left an FDT entry behind (each socket has a new port). Behind NAT the BBMD lists another
  address, so the delete is refused and the entry just expires. The simulator BBMD removes the entry or NAKs. Checked against it with the CLI.
- `BacnetClient.WritePropertyAsync` takes `byte?` priority.
- ClosedXML's `SaveAs(path)` rejects non-.xlsx extensions; save to a stream (the exporter writes a temp file first).
- SQLite: use `Pooling=False`, or the job file stays locked after Dispose.
- Text from devices is untrusted: parameterised SQL always, neutralise leading `= + - @` in CSV, and write log lines escape control characters,
  line/paragraph separators and bidi overrides, and the line's own separators `|` `"` `\` (`LogText.OneLine`, applied in `WriteLogEntry.Text`), so a name cannot forge a log line or a field.
- WPF projects do not implicitly import `System.IO`.
- `Services.DecodeLogRecord` decodes ONE record per call and returns the bytes it used: loop on it. BACnet log timestamps have 1/100 s precision and no time zone.
  It throws `NotImplementedException` for an "any value" record ([10]), returns 0 for an unknown datum type, and skips one byte too many
  after a null record ([7]), breaking everything after it; `EncodeLogRecord` writes no datum at all for a null and throws for "any". Hence `LogRecordFraming`.
- Values are kept at full precision (`NumberText.Full`: shortest round-trip text) in summaries, priority slots, live values, job files, exports and
  compare; only lists and sentences round (`NumberText.ForDisplay`: 2 decimals, 3 significant digits below 1). `ObjectSummary.DisplayValue`/`ValueText`/`SlotText`
  are rounded, `PresentValue`/`FullValue`/`FullValueText`/`PriorityArrayText` and the properties panel are full. Never format a REAL with "0.##" where it is stored.
- A plain number (`NumberText.IsPlainNumber`: optional minus, digits, decimal point, exponent) passes the CSV formula guard unchanged, so -40 stays a number.
- Some controllers list an object twice in Object_List: `DeviceBrowser.ReadObjectListAsync` drops repeats (`DuplicatesRemoved`, `DuplicatesNote`), because
  summaries, live refresh and COV all key points by object id.
- Tests can play a device without UDP with `tests/.../FakeTransport` (an in-memory `IBacnetTransport`: records what the client sends, delivers I-Am,
  SimpleAck, ReadProperty answers, hand-written complex acks and Error PDUs). `BacnetTags` (pure) walks encoded bytes tag by tag (measure, skip, copy).
- `ReadRangeAsync` returns only bytes + item count (no MORE_ITEMS flag): page by position using the log's Record_Count. Never ask a log object for PROP_ALL (it can drag in Log_Buffer); name the properties.
- Log_Interval is in hundredths of a second (0 = logs on change).
- Do not `BasedOn="{StaticResource {x:Type ...}}"` a WPF control style here: it resolved to the light classic theme. Use element styles/converters instead.
- EDE layout was written from memory of the common format and is unverified against a real consumer.

UI redesign, phase A (main window + shared look; three-pane explorer chosen by Larry, must fit 1366×768):
main window = menu (File: jobs, export, exit; Tools: Compare, Check BBMD, MS/TP trunk, Leave MS/TP trunk, Network check, re-check adapter; View: theme, write log; Help: lessons, log folder),
a one-line toolbar for everyday actions (adapter + pre-flight label, Scan (F5), Scan options drop-down with instance range/BBMD/TTL, Find, Alarms, Watch list, Read-only toggle, Job drop-down),
a network-check label that opens a drop-down (never expands into the layout), then three resizable panes: devices (a ListBox grouped by network via the default view in
`MainWindow.xaml.cs`; a grouped DataGrid ignores its column widths), points (filter + live controls in its header; before the first scan it shows the start steps and the full
pre-flight list instead), and the detail pane (device card when no point is selected, or the point: big value, override/status, actions, override form, properties, note in an
Expander). Status bar + write-log drawer at the bottom. No page ScrollViewer and no MinHeight sum any more. Drop-downs are Buttons that set a Popup's IsOpen (`OnOpenPopup`,
popup named in the Tag): a checked ToggleButton turns accent-coloured and buries the coloured status text. Colours: `Themes/Light.xaml` / `Themes/Dark.xaml` hold the meaning
colours (see "Meaning colours" below; plus PanelBorderBrush, PaneHeaderBrush and the banner backgrounds) plus overrides of Fluent's own keys
(`DataGridRowSelected*ThemeBrush`, `ListBoxItemSelected*ThemeBrush`: the stock selection was pale lavender under white text); always use them with DynamicResource (or
`app:MeaningColour.Of`), never a named colour. `ThemeManager` sets `ThemeMode` and merges the matching dictionary LAST (after Fluent's) so our keys win; View > Theme (System/Light/Dark), System follows
`AppsUseLightTheme` live. Settings: `Core/Settings/UserSettings` (`settings.json`: ReadOnly, Theme, RecentJobs; migrates the old `read-write.flag`; damaged file = defaults = read-only),
`App/AppSettings` saves on every change. `WindowFit.Apply(this)` after InitializeComponent in every window clamps the size to 95% of the work area and keeps the title bar on
screen (window sizes in XAML are DIPs for 100% scaling). The work area is ONE monitor's (`MonitorFromWindow` + `GetMonitorInfo`): the owner's,
else wherever Windows put the window; Apply guesses from the active window (the owner is not set yet in the constructor) and Loaded checks again.
The arithmetic is `Core/Display/ScreenFit` (pure, tested). Only tested on a single monitor. Fluent style keys used: AccentButtonStyle, SubtitleTextBlockStyle, BodyStrongTextBlockStyle, CaptionTextBlockStyle,
SolidBackgroundFillColorTertiaryBrush, SurfaceStrokeColorFlyoutBrush, TextFillColorSecondaryBrush. Checked by driving the app with UI Automation at 1366×728 DIP in light and
dark against the simulator. Phase B (tool-window polish) is done except the MS/TP window, which does not follow "Tool window layout" yet (a follow-up: at 1038x547 its lists are already tight).

Meaning colours (Dec 2026; checked in the app against `simulate --first 7651 --devices 3 --faults --stuck --differ --dup --skew 30` with a
scratch startup hook at 1093x580 and 1366x728 DIP (tool windows 1038x547), light and dark; not on real hardware): one meaning per colour, in
every window. `Core/Display/Meaning` (enum + `Meanings`: `BrushKey` = "<Meaning>Brush", `ForProblem(PointProblemKind?)`, `ForPoint` = the worst
problem first, else the override); `PointHealth.Worst` / `ObjectSummary.WorstProblem` = fault, then alarm, then out of service.

| Meaning | Key | Light | Dark | Used for |
|---|---|---|---|---|
| Fault | FaultBrush | #B91C1C | #FFA28C | point in fault, Problem findings, pre-flight Fail, damaged MS/TP frames, a watch read that failed, life-safety alarms, prompt danger box |
| Alarm / warning | AlarmBrush | #8F5300 | #FFB940 | point in alarm, Warning findings and pre-flight, alarm state, life-safety priority numbers and their ⚠, offline banner border |
| Out of service | OutOfServiceBrush | #A8107A | #FF9CD5 | Status column and detail when out of service is the worst problem |
| Override | OverrideBrush | #6A35C9 | #C4B5FF | overridden name/value/Override column (point list and Find), priority panel ▶ and "you", release box, Watch status of an overridden point with no problem |
| OK | OkBrush | #0E700E | #80D66D | pre-flight pass, result banner |
| Info | InfoBrush | #005FB8 | #7CC5FF | Info findings, Compare "only on A/B", device check marks, MS/TP connection label |
| Changed | ChangedBrush | #006B61 | #40D8C8 | live value just changed, Compare "different" (was alarm orange) |

Selected rows: grids light #CCE4F7 (Fluent-era value, kept), lists light #BBDAF2 (a list sits on #F2F2F2, darker than a grid), both dark #244C76 (was #2D5B8C: darker so every meaning colour reads on it,
and the dark meaning colours were lightened to match; the meaning colour stays the cell's text colour on a selected row). A selected row must
also stand out from the items around it, each against its own control's background: at least 1.25:1 (grid light 1.27 / dark 1.55, list light
1.30 / dark 1.59; a first try at #1E3E60 was 1.28 and hard to spot, and #CCE4F7 in a list is only 1.17, which is why the test exists). List
hover/pressed while selected: light #AFD3F0 / #A3CCEC, dark #2B5784 / #1F4268; lists show plain text only, so those are checked against the item
text, not the meaning colours. Status-like text takes its colour from the row: `app:MeaningColour.Of="{Binding StatusMeaning}"`
(`App/MeaningColour`, an attached property that calls `SetResourceReference`, so a theme switch repaints it): `ObjectRow`/`FindRow.StatusMeaning`
(worst problem), `WatchRow.StatusMeaning` (failed read = Fault, else `ForPoint`; `Status` names the problems, then the override, so a narrow column
cuts the override off rather than the problem that decides the colour, and the whole text is the cell's tooltip), `StructureNode.Meaning`,
`MainViewModel.SelectionProblemMeaning` (worst among the selected points). `PointFlags` carries each problem kind (fault, alarm, out of service) too, so alarm -> fault, or a
second problem on a faulted point, recounts the multi-point card (the Show filter still tests only HasProblem/IsOverridden); the card's problem line says which ("3 with a problem: 1 in fault, 2 in alarm"). Colour is never the only signal: status columns say the state in
words, findings and pre-flight start with ✖ ⚠ ℹ ✔, the folder tree now adds "overridden" and the problem ("Fault: open loop") to each point
(also in `objects --tree`; tree nodes now notify, and `MainViewModel.RefreshTreeNodes` refreshes every node showing a point after a live update or
a write's read-back), damaged MS/TP frames say "Damaged frame", life-safety slots in the priority panel get a ⚠ (5 and 6 are not named "life
safety"); the Value column's brief "just changed" colour is also bold (an overridden value is bold in the override colour instead, and the
Override column says so in words).
Contrast rule: `Core/Display/ColourContrast` (pure: `Rgba.Parse` for #RGB/#ARGB/#RRGGBB/#AARRGGBB, `Over` alpha blend, WCAG `Luminance`/`Ratio`,
CIEDE2000 `DeltaE2000`, checked against Sharma's published pairs) and `ThemeColourTests` read both theme XAML files (no WPF): same keys in both,
every `Meaning` has a brush, every brush is named somewhere in the app outside comments, or is a meaning `Meanings.ForPoint` can give to `app:MeaningColour.Of` (that is
how BannerBrush/BannerTextBrush, never used, were found and removed),
every meaning colour reaches 4.5:1 on every surface (Fluent's window/grid/list/tooltip/hover/button colours, the button ones because the
pre-flight and network-check labels are buttons, pinned in the test as read from Microsoft.WindowsDesktop.App 10.0.16 (a TreeView is transparent,
so its item hover sits on the window), plus our pane header, banners and selected row), selected-row and list text 4.5:1, a selection 1.25:1 against the items around it, plain text on our
banners 4.5:1, and every pair of meaning colours at least 18 apart (CIEDE2000; closest now 19.7 light / 18.7 dark, both out of service vs override). A new colour or surface goes in
the theme files AND the test; if Fluent's own colours change in a .NET update, re-read them and update the test's table. The chart line colours
(`TrendChart`, `MultiTrendChart`) are series colours, not meanings, and are outside this rule.

125% scaling (Dec 2026): field laptops are 1366×768 or 1920×1080 at 125%, i.e. about 1093×576 and 1536×824 DIP of work area. The main window is now checked at
1093×580, 1366×728 and 1536×824 DIP, and every tool window and prompt at 1038×547 (what `WindowFit` gives them on the small screen), light and dark, read-only on/off,
long point and job names, live values on. How it fits: the toolbar is a DockPanel whose right group (Read-only, Job) is laid out FIRST, and the rest is an `OverflowPanel`
(shrinks the `Shrink` child, the adapter box, to its MinWidth, then hides children by `HidePriority`: MS/TP 4, Watch 3, Alarms 2, Find 1, and shows the `IsMoreButton`
"More ▾" drop-down listing only the hidden ones (`OverflowedToVisibilityConverter` on each twin's Visibility); width freed by hiding goes back to the adapter box;
`OnClosePopup` closes a drop-down when a button inside it is clicked, and More's drop-down closes when More itself is hidden). The points header is a WrapPanel of two groups. Pane
columns are proportional (2* : 5* : 3.5*, MinWidth 160/340/320). Object-list fixed columns have MinWidth = Width (a DataGrid otherwise squeezes pixel-width columns to
a few pixels when short of room) and the list scrolls sideways. The point detail is one ScrollViewer whose Grid height is `FillHeightConverter` = max(viewport,
top part + 262: 240 for the properties plus the margins ActualHeight leaves out), so the properties fill the rest when there is room and the whole pane scrolls
when not. A newly picked point starts at the top of the pane, and `OnPointScrollWheel` lets the wheel scroll the properties list until its end, then the pane
(a DataGrid otherwise swallows every wheel turn). The priority array is a panel under the value (see "Priority panel" below;
`ObjectRow.OverrideTooltip` is still the value's tooltip). Prompts scroll their text above fixed buttons. Learned: a top-level Fluent `MenuItem` is 48+ DIPs tall whatever its Padding/Height (setting
Height collapses its header to 0), so a toolbar drop-down is a Button + Popup, not a Menu; a ComboBox with an explicit Width is clipped, not shrunk, when a panel gives it
less (use MaxWidth/MinWidth); never put an implicit `Style TargetType="Button"` in local resources, it drops the Fluent look. Checking without a monitor: this PC's session is
often a disconnected RDP session where WPF renders nothing (RenderTargetBitmap returns blank, CopyFromScreen fails) and the screen is only 1124 px wide, so the checks used a
DOTNET_STARTUP_HOOKS assembly (scratch only, not in the repo) that sets the content size past the screen and draws the live visual tree with GDI+. Not yet seen at a real
125% screen by eye.

Recent jobs (Dec 2026): `Jobs/RecentJobs` (pure) keeps the last 10 job files opened or saved, most recent first, each once (compared
case-insensitively after `Path.GetFullPath`), stored as `UserSettings.RecentJobs`. A settings file without the list loads it empty; a damaged list
(wrong type, odd entries) costs only the list (`LenientStringList`), while a damaged file still means the defaults, read-only included. Nothing
checks whether the files exist until one is opened, so an offline network drive never empties the list. App: File > Open recent (built in
`MainWindow.BuildRecentMenu`, numbered, short folder on the right, full path in the tooltip, then Clear recent list), a Recent jobs list in the
Job drop-down, and the first 4 on the start page (`StartPageRecentJobs`). `OpenRecentJobCommand` goes through the same `OpenJobFileAsync` as
Open job (writes finish first, overrides are offered for release, connection-bound tool windows close); while the file is read (`_openingJob`,
status "Opening ...") Scan, Save job, exports, MS/TP join/leave and a second open are disabled, since opening replaces the connection. A recent file is
read and, if missing, explained in ONE background step (`ReadJob`), so an offline share costs one timeout, not three.
A file that is gone or will not open gets `RecentJobs.ExplainMissing` (drive or share not connected / folder gone / file gone) or
`ExplainUnreadable` (the job file's own message), shown as a prompt that offers to remove it (Keep is Escape and has the focus: the file may be
fine). `File.Exists`/`Directory.Exists` are also false on access denied, so "missing" wording names that too. `JobFile.Load` now also turns
bad column data (including a NULL: `InvalidOperationException`) and IO/permission errors into a `JobFileException` (it wrapped only SqliteException).
settings.json is written to a uniquely named temp file and swapped in. `AppSettings.Update` applies each change on
top of what settings.json says now (`UserSettingsStore.LoadExisting`; null = keep this window's copy, never the defaults), so two BACprobe
windows do not overwrite each other's recent list, theme or read-only choice. Checked by UI Automation at 1093x580 and 1366x728 DIP, light and dark, against job files saved from the simulator.

YABE-style batch (all checked against the simulator over UDP, and in the app by UI Automation; none against a real controller):
- Settings writes: `Writing/PropertyEdit` (pure: which properties can be edited — never Present Value/Out Of Service, which have their own controls, nor
  reports like Status_Flags; only single values of REAL/DOUBLE/UNSIGNED/SIGNED/BOOLEAN/ENUMERATED/CHARACTER_STRING, typed from the device's own tag, kept on
  `PropertyRow.ValueTag/ValueCount`), `PropertyWriteRequest` (confirmation with old and new value; `PropertyEdit.WarningFor` adds a warning for settings with side effects:
  renaming, Relinquish_Default (what the point does when every priority is released), Polarity, Units (relabel only), Device Max_Master /
  Max_Info_Frames / APDU_Timeout / APDU_Segment_Timeout / retries (devices can drop off an MS/TP trunk), a trend or event log's Enable switched off, Device UTC_Offset / Daylight_Savings_Status, Loop Action, Min/Max_Pres_Value, Notification_Class, Notify_Type, alarm or fault checking
  switched off (Event_Detection_Enable false, Event_Algorithm_Inhibit or Reliability_Evaluation_Inhibit true; not tracked like Out_Of_Service),
  and anything on a Network Port object except its Description), `DeviceWriter.WritePropertyAsync`
  (no priority, read-only blocked, read back, logged "set X: old -> new"). CLI `write --property high-limit --value 80`; app: a Change box under the
  properties. Simulator `ConfigWritable` set (names, limits, deadband, COV increment, units, min/max...) and analog points now have COV_Increment.
- Who-Has: `Discovery/WhoHas` (`IHaveCodec`: the library sends I-Have but cannot decode it; `DiscoveryService.WhoHasAsync` listens on the raw unconfirmed
  hook). Local subnet and routed networks only, not through a BBMD (the library has only a remote Who-Is). CLI `who-has "Zone Temp" | ai:1`;
  Find window "Ask the network".
- Device actions: `Writing/DeviceActions` (`DeviceActionRequest`: clock (local or UTC), warm/cold start, mute = DeviceCommunicationControl disable or
  disable-initiation, un-mute). Restart and mute need the device number typed (`PromptContent.TypeToConfirm`, `AskPassword`; `PromptWindow.Show(..., out password)`).
  A mute always has 1-60 minutes (never "forever") and is tracked as `TrackedOverride.MutedPriority` (-1) so leaving offers to un-mute; un-mute is allowed
  in read-only mode. Clock sync is unconfirmed, so the writer reads the device clock back. A muted device does not answer Who-Is: CLI `unmute --address`. CLI restart and mute need the device number like the app:
  typed at the prompt, or `--confirm-device n` matching the device reached (`Writing/DeviceNumberConfirmation`, pure and tested; `ConfirmDeviceNumber` in `Program.Helpers.cs` does the prompt); `--yes` alone is refused.
  CLI `clock`, `restart --warm|--cold`, `mute [--minutes] [--initiation]`, `unmute`; app: Device actions on the device card. Simulator `--password`.
- Live alarms: `Alarms/AlarmRecipient` encodes/decodes BACnetDestination by hand (BACprobe by address: its unicast socket `LocalEndPoint`, process id
  0x42500001, unconfirmed, all days and transitions); sent as `TAG_CONTEXT_SPECIFIC_ENCODED` bytes via AddListElement/RemoveListElement on each
  Notification Class's Recipient_List. `AlarmListenRequest`, `DeviceWriter.ListenForAlarmsAsync`, tracked as `AlarmRecipientPriority` (-2) for removal
  before leaving. `DiscoveryService.AlarmNotified`: unconfirmed notifications are read from the raw hook so an event type the library cannot decode still
  gives device and point (`AlarmNotification.FromHeader`); confirmed ones are acknowledged. BACnet/IP only. The library cannot ENCODE CHANGE_OF_RELIABILITY
  (it can decode it), so the simulator reports faults as OUT_OF_RANGE / CHANGE_OF_STATE. CLI `alarms --listen [--minutes]`; Alarms window "Live...".
  Simulator: Notification Class 1, points report through it, `SimulatedIpTransport` drops the library's duplicate "unrecognized service" reject after
  the simulator answered AddListElement/RemoveListElement itself (otherwise the client sees a random refusal).
- Structured View: `Browsing/StructuredView` (`StructureTree.ParseSubordinates`: a device id in front of an entry means "on another device";
  `Build` nests views, cuts loops, adds "Not in any view"), `DeviceBrowser.ReadStructuredViewsAsync`. CLI `objects --tree`; app: Folders toggle in the
  points header (only for devices with views). Simulator views use context tags like real devices.
- Multi-point chart: `Trends/MultiTrend` (`ChartSeries` per point on `LiveTrend`; shared axis when units match, else each line across its own range;
  CSV with a column per point). App: Watch list "Chart..." (selected rows, else the whole list, up to 8) opens `MultiTrendWindow`, which samples the watch
  rows (no extra traffic) on a timer. Flat lines with mixed units all sit at 50 % and can overlap; the legend and hover still give each value.

Check this device (Dec 2026; checked against the simulator over UDP with the CLI for each case below, and the window by UI Automation at
1038x547 DIP in light and dark; never against a real controller): `Discovery/DeviceCheck.cs` (pure records: `DeviceCheckTarget` (number +
optional address; `TryParseAddress`: IPv4[:port] with four dotted parts, or an MS/TP MAC 0-254), `DeviceCheckOptions.For(sharedMedium)` (IP: 5
reads, 3 pings, 3 s directed / 3 s broadcast wait (an I-Am later than the directed wait counts under the broadcast: an I-Am does not say which Who-Is it answers); MS/TP: 3 reads, no ping, 3 s / 4 s; each Who-Is stops 1-1.5 s after its first I-Am so a
duplicate can still answer), `PingFacts`, `WhoIsFacts`, `ReadTry` (`Failed` sorts silence from a refusal with `BacnetFailure.IsTimeout`), `ReadTimings`
(min/avg/max over answers and refusals, timeouts left out), `DeviceCheckFacts`, `DeviceCheckResult` (`Healthy` = nothing worse than Info, `Summary`,
`ToText` in the CLI's finding layout), `DeviceCheckText` (step words shared by window, CLI and copied text)), `Discovery/DeviceCheckVerdict.Judge`
(pure; titles say "Device n", never the device's name, so a name cannot match a lesson rule; the findings: duplicate number (same title as the network check; one answer direct and one through a router is the Warning "answers from 2 places" instead), moved (not when the typed address is the router the I-Am came through),
nothing at all / ping but no BACnet / its router answers ping, reads but no Who-Is, directed but no broadcast, broadcast but not directed (Info),
Who-Is but reads time out (router wording when routed), missed k of n reads, "not device n" (UNKNOWN_OBJECT: another device at that address;
then nothing else is claimed about device n), reads rejected as unknown service (the router wording when routed: what the simulated router
does), refused, slow (`DeviceHealth.SlowResponse` 1 s; IP only: Info at 250 ms average; Info when only the max is 1 s+), System_Status not
operational, no ping reply with BACnet working (Info), else "is answering normally" (no lesson); `ReadTarget` reads the expected address
unless the device answered only elsewhere). `Discovery/DeviceChecker` (`DiscoveryService.CreateDeviceChecker()`, one per check: takes the BBMD
registration as it is): when the I-Am shows a typed address was the router's, the check marks the device routed and the ping as the router's; with no address known the broadcast goes first so ping can use the address that answered; ping via
`System.Net.NetworkInformation.Ping` (no elevation needed; for a routed device the router's IP, nothing on MS/TP); the directed Who-Is is encoded
by hand with the address's RoutedSource/RoutedDestination in the NPDU (the library's `WhoIs(receiver)` puts no DNET in front, so it would reach
only the router); the broadcast also goes through the BBMD when registered; I-Ams are caught on `OnIam` for that number only (they also land in
the current scan's set, harmlessly); reads are ReadProperty(Object_Name) one at a time, stopping after `MaxTimeoutsInARow`, then one
System_Status read. New lesson `device-not-answering` plus rules for every title (`LessonsTests`). CLI `bacprobe check --device n [--address
ip[:port] | MAC] [--count 5]` (works with `--mstp` and `--bbmd`; exit 0 healthy, 5 problems; with `--mstp` it first asks Who-Is until any
device answers, up to `--wait 30` s, because a fresh join sends nothing until the first token and the check's 3-4 s waits would run out first;
the app's join already waits for devices). Routed is decided by where the reads go (cleared too when a once-routed device now answers
directly); the "does not answer ping" note only when the IP pinged is the one BACnet answered from or through; a router's own IP typed for a
device behind it gives no "did not answer a Who-Is sent to its address" note (real routers answer an un-routed Who-Is only for themselves). App: "Check device..." on the device card (only
while connected; shown in read-only mode) and in the device list's right-click menu opens `DeviceCheckWindow` (`DeviceCheckViewModel`: number
and address boxes prefilled from the picked device, whose exact address is used while the box is unchanged, so routed devices work; steps fill in
live; `FindingRow`s; Run again; Copy as text; closes on `ConnectionReset`, cancels on close). Simulator: `--slow <ms>` makes the first device hold
every message (`SimulatedIpTransport.Delay`), and every simulated Device object now has System_Status (operational). The MS/TP path ran only in
`MstpLoopbackTests`. Not reproducible with the simulator: reads timing out while Who-Is works (its router rejects instead), and a muted device
(use the app's Mute on a simulated device to see "answers ping but not BACnet"). Testing tip: other worktrees' simulators may be running with
the usual numbers (5001...), so pick unused ones (73xx), and run simulators from a copy of the CLI's bin folder or they lock the build output.

Big sites: the segmentation note (`DeviceHealth`) lists only devices that cannot SEND answers in pieces (segmentation none or receive-only), which is
what forces small batches (`BatchSizeFor` agrees); "send only" devices read at full speed because BACprobe's requests are small. Reading every device
(app Export all and Find's Read all devices via `CollectAllAsync`; CLI `export --all` / `job save --all`) goes through `Discovery/ReadLanes`: each
device on the IP network is its own lane, devices behind the same router network share one lane (read one after another, to spare the MS/TP trunk),
everything is one lane over an MS/TP connection (`DiscoveryService.IsSharedMedium`); up to 4 lanes at once, results in device order, one failure
does not stop the rest. Measured against the simulator (6 devices x 111 points): 40 s -> 21 s, identical rows. Testing tip: give a test simulator
its own device numbers (`--first 5001`) if another simulator may be running, or both answer and reads go to the wrong one.

MS/TP in the app (one front door, Dec 2026): toolbar "MS/TP..." (its More twin "MS/TP trunk...", and Tools > MS/TP trunk (listen, then join)...) opens the ONE MS/TP window, `MstpWindow` (`MstpViewModel`, single-instance `ToolKind.Mstp`, not connection-bound: it follows the join instead of closing). It always opens listen-only; there is no shortcut and `ShortcutAction` has no join member. The old modal `MstpConnectWindow` and its own 15 s survey are gone: the join uses the window's own live listen. A mode strip under the toolbar says what the window shows, in words and colour (existing brushes only): Listening only (SuccessBackground), DEMO – made-up data (WarningBackground + AlarmBrush border, title and summary say DEMO too), Saved capture (PaneHeader), Joining / Joined: BACprobe is transmitting (Danger), Adapter lost (Danger + FaultBrush border); the strip's state word uses `app:MeaningColour.Of`. The join bar at the bottom (verdict, My MAC Auto or 0-127, "Join the trunk..." or, while joined, "Leave the trunk" = `LeaveMstpCommand`) is fed every second by `Mstp/MstpJoinOffer` (pure, `MstpJoinOfferTests`): `MstpListenState` (Live/Demo/Recording/None, port, baud, started/stopped, Spent, Interrupted) and `Evaluate`, which offers a join only for a LIVE listen of at least `MinListen` (15 s, the whole listen counts), not spent by an earlier join, not cut short by the adapter, with a valid MAC, whose LAST 15 s also sound like a working trunk (`MstpRecentTraffic`, fed from the snapshot totals while the port is open: at least `MinFramesHeard` good frames and under `RefuseErrorRate` damaged, so a long clean listen whose cable then came off, or that turned noisy, is not offered on its totals; a gap of more than `MaxGap` (3 s) between samples, e.g. a sleeping laptop, starts the window again), on the port and baud the boxes still show (changing either forgets a stopped listen), when `MstpJoinPlanner.Plan` (unchanged) says it is safe and the plan is fresh (`surveyedAt` = now while listening, else when it stopped, so a stopped listen expires after 2 minutes as before). Demo and recordings never offer it. The plan's notes are listed under the findings as "If you join" (`FindingRow`s, Learn more works). Join: `MstpViewModel.PrepareJoin` (host busy, scan range, offer, MAC) -> the same typed-JOIN `PromptWindow` as before (Go back is IsCancel; the type box has the focus; the listen carries on under it) -> `HandOverAsync`, which never throws: the listen must be unchanged, then it STOPS the capture (`MstpPortCapture.Dispose` closes the port), marks the listen spent, re-reads the latency timer, plans again from the final snapshot and `MstpJoinOffer.ConfirmHandover` refuses if the agreed plan expired (worded as "the JOIN prompt was open that long", since the listen may have run all along), the last 15 s went quiet or noisy, the final plan cannot join, or its MAC or Max_Master differ from what the tech confirmed ("the trunk changed while you were confirming"); only then `IMstpJoinHost.JoinAsync` = `MainViewModel.JoinMstpAsync` (re-checks, expiry, override questions, `BeginNewConnection`, `MstpActive.Join` off the UI thread). Every failure says nothing was sent and the port was let go, with a next step, in the window and the status bar. `MstpActive.Join` goes through `JoinOver(IBacnetSerialTransport, ...)` (a test seam): it refuses an old or negative plan before touching the port, and closes and disposes the serial transport when start fails (`MstpJoinPlannerTests`, `BusyPort`). Start listening, Open capture and Demo are disabled while joined (the window keeps showing the last listen). A capture failure is recorded on the reader's thread (`_failedCapture`, then posted, never Invoke), so a stop for a join that races it still marks the listen interrupted and the hand-over refuses. A baud detection stopped or closed during its last trial opens nothing. The JOIN prompt focuses its type box (as every typed confirmation does); its Join button stays disabled until JOIN is typed. `MainViewModel` implements `IMstpJoinHost` (IsJoined, JoinedText, LostText, WhyCannotJoinNow, JoinAsync, LeaveCommand, JoinStateChanged = `MstpStateChanged`). Esc and the title bar's close: ignored during the hand-over; Esc asks while listening or detecting, else closes (a join stays on; the status bar shows it). After joining, `MainViewModel.Mstp.cs` asks Who-Is repeatedly for up to 30 s (the ring needs time to hand over a token) and shows the devices through the shared `ShowFoundDevicesAsync`; everything else (points, live, writes, export, watch, compare, alarms) runs over the same `_svc`. While joined, Scan (F5) re-asks the same trunk (no IP adapter or pre-flight needed), the status bar shows "MS/TP COMn - baud - BACprobe is MAC n", and Leave (window or Tools > Leave MS/TP trunk) offers to release overrides first, then drops off. Opening a job or leaving clears the MS/TP state (`SetMstp(null)`). Adapter lost while joined: `OnMstpLinkLost` (only for the current join, `_mstpLink`) stops live values, shows the guard's text (in the window's strip too, plus how many overrides are still on the devices: the tracker keeps them, so the next leave offers to release them), disables Leave, and `DropLostMstpAsync` waits for any scan, export or write on the dead link to fail on its own before `BeginNewConnection()`; the discovery loop stops early. The status bar adds "adapter echo removed" when the guard saw an echo. Read-only mode still applies to writes (joining the token ring is not a write, but it does transmit, hence the confirmation). Checked in the app (Dec 2026, light and dark, window 1038x547 DIP, main 1093x580) with a scratch startup hook: Demo, one window on a second press, a faked live listen (frames fed into the window's `MstpMonitor` under a port name that does not exist) through "join offered after 15 s", the JOIN prompt, Go back, and JOIN typed -> the listen stopped and the REAL `MstpActive.Join` failed on the fake port with the "nothing was sent, port let go" text; the joined and adapter-lost strips were shown by setting `MainViewModel`'s state by reflection (screenshots only). The real hand-over, join, discovery, leave and adapter-lost paths have NOT been run (no adapter or trunk here; the only serial ports are Bluetooth, and none were listed in that session). First real use: bench trunk (`docs/bench-test-plan.md` Part 4c). Testing tip: in this session PrintWindow returned blank captures; a `RenderTargetBitmap` of a `VisualBrush` over the window's content (offset by its margin) worked.

Write safety (review round, Dec 2026; checked in the app against the simulator by UI Automation, not on real hardware):
- Release my override always uses the priority this session wrote (never the picker); other occupied slots are a separate
  "Release another priority" action (`WriteRequest.NotMine`: own headline, warning, Cancel focused). Every release says what the point
  goes back to (`ObjectSummary.ReleaseOutcome`, uses the Relinquish Default row of the properties panel).
- `DeviceWriter.ReadOnly` defaults to true and `CreateWriter(log, tracker, readOnly)` makes every caller choose (CLI passes false).
  In read-only mode only what the tracker holds can be given back (release, back in service, un-mute).
- `Writing/LeftInPlaceStore`: the tracker is saved to `%LOCALAPPDATA%\BACprobe\left-in-place.json` on every change (`OverrideTracker.Changed`);
  never the mute password. Next start says what an earlier session left; the next scan matches device number + IP (port ignored, as in
  `NetworkCheck.HostOf`) and offers to release. Global handlers in `App.xaml.cs` write `crash-*.txt` next to the write log and keep running.
- `DeviceWriter.IsBusy`/`WhenIdleAsync`/`BusyChanged`: writes waiting for their device block Scan, Open job, Join/Leave MS/TP, and leaving waits.
- Recipient entries: `TrackedOverride.Recipient` is the exact entry added; adds are all-or-nothing (`UndoAddsAsync`); LIST_ELEMENT_NOT_FOUND
  on removal counts as removed; routed devices are skipped; leaving always removes them without asking. `ReleaseAsync` never throws.
- "Release my override" and "Put back in service" match this session's tracked overrides on number AND address (`DeviceKey`): a scan lists
  one device per number (`scan.Devices` is keyed by number; job files too), but with two devices on one number a rescan may list the other one.
- Priority picker hides 1, 2, 5, 6 unless "Show life-safety priorities" is ticked; priority 6 has its own warning.
- Test-transport quirk: a write through an unstarted `BacnetMstpProtocolTransport` blocks the calling thread until it times out (about a minute
  with probes), so busy-state tests use read-only refusals instead.

App window fixes (Dec 2026 review; checked in the app against `simulate --first 5001 --dup --faults` by UI Automation, not on real hardware):
- Tool windows built on the connection close when it is replaced (`ConnectionReset`: scan, Open job, MS/TP join, rescan, leave, lost):
  Trend, Live trend, Alarms, Watch list, its Chart, Compare, Find, Check device (`ToolWindowRules.UsesConnection`; see "Single-instance tool
  windows"). Closing, not rebinding: each holds devices, rows and sessions of the old connection; the watch list is kept.
  Compare's closing was not driven by UI Automation (it is only on the Tools menu, which UIA could not open in that session).
- Every export command catches any exception (`Core/Export/ExportFailure.Explain`: likely cause and next step by kind; `App/ExportErrors` adds a
  `crash-*.txt` details file when it is not a file problem). MS/TP capture/pcap saves still catch IO errors only.
- Rescan crash files (also on main before this): every closed connection left a `crash-*.txt` "background task" entry, SocketException 995.
  Cause (repro on .NET 10): the library listens with `UdpClient.BeginReceive`; closing aborts that receive, and its callback's `EndReceive`
  throws ObjectDisposedException BEFORE reading the receive task, so the task's error is never observed and the finalizer reports it.
  The socket fields are private, so `App.xaml.cs` skips the crash file when `Core/BackgroundErrors.IsClosedSocketNoise` says every error
  is an aborted socket operation (anything else, or a mix, still gets a file). Six rescans: 6-8 entries before, none after.

Priority panel, handover report, Esc (Dec 2026; checked in the app against `simulate --first 5001 --faults --stuck` by UI Automation, at 125%
scaling on a real console session, not on real hardware):
- Priority panel: `Browsing/PriorityPanel` (pure) builds the 16 slots (`PrioritySlotRow`: plain-English name, full-precision value with state names,
  `InControl` = lowest occupied, `IsMine` from the tracker, `IsLifeSafety` 1/2/5/6) and `Lines(expandEmpty)`: occupied and own slots get a line,
  runs of empty slots fold ("9–15 empty"); nothing when the array is not known (never "all empty"). App: `MainViewModel.RebuildPriorityPanel`
  (called from `RefreshReleaseChoices`, so it follows selection, writes, tracker changes and live values; hidden for types without a priority array
  and when properties loaded without one), `PriorityLineRow`, "All 16" toggle. Per-slot release is `ReleaseSlotCommand` -> `DoWriteAsync(release: true,
  slot: n)`, the SAME path as the existing buttons: a slot this session wrote is "Release my override" (allowed in read-only mode), any other slot gets
  the "Release another priority" warning (`NotMine`, refused in read-only mode). No new write path. "Release..." on other slots shows only when the
  override form does; life-safety slots are always listed (the picker hides them only for writing). Rows are replaced only when they
  change (records compared by value), so a live update never swaps a button out under the mouse. Known vs not read: `PriorityArrayRead`,
  also set by a later answer (`ApplyLive`, `UpdateFrom`); job files save a read-but-empty array as `[]` and an unread one as NULL in
  `objects.priority_slots` (no schema bump; older files kept NULL for both, so their empty points load as "not known").
- Handover report: `Reporting/HandoverReport` (model, `HandoverInput.FromJob`) + `HandoverHtml.Render`: one self-contained HTML page (inline CSS,
  no script, CSP `default-src 'none'; style-src 'unsafe-inline'`, print CSS), every string HTML-encoded with control/bidi characters shown as \uXXXX,
  CSS classes only from a whitelist (`ClassFor`). Sections: header (saved-job banner), at a glance, Still in place (this visit's tracked overrides
  first, then overrides at priority 8 or higher this visit did not write; from a saved job "Overridden points, as saved", since a job has no tracker),
  changes made (this session's write log, blocked/failed shown as such, then the job's earlier entries), points to look at (`PointHealth` wording),
  active alarms (last read in the Alarms window, with its time), network check and device health (last check), devices, notes, connection,
  "Not included, and why" (every gap with a next step). App: File > Handover report... (`MainViewModel.Report.cs`; live: reads every device fresh
  through `CollectAllAsync`; offline: the opened job's saved points; "This session" is the write log since the last job was opened;
  alarms follow acknowledgements and live re-reads; the BBMD is the job's offline and the one the scan used live). CLI: `bacprobe report --job f [--out] [--force]` (saved job only; no live CLI
  report). The app's offline report and the CLI's were identical apart from the time made. Table cells break between words; only the last
  (long text) column may break anywhere.
- Esc: `App/EscapeToClose` (one class handler on every Window, registered in `App.OnStartup`). Esc first closes an open drop-down/popup of the
  window (not tooltips, context menus or ComboBox lists, which handle Esc themselves); otherwise it closes a window that implements `IToolWindow`
  (Find, Watch, Compare, Alarms, Trend, Live trend, Chart, MS/TP, Lessons, BBMD check, Keyboard shortcuts), never the main window, and does
  nothing while the event is handled, a modifier is held, the mouse is captured or a ComboBox list is open (an IME composing sends ImeProcessed, not
  Escape). `IToolWindow.OnEscape()` lets a window with work to lose ask (`EscapeToClose.AskFirst`: the keep button is IsCancel and focused, so a
  second Esc keeps it) or ignore: Live trend and Chart ask before discarding samples, the MS/TP window asks while listening/detecting and ignores Esc during a join hand-over, Alarms ignores Esc
  while busy, and the Watch list asks when a chart
  opened from it has samples (WPF closes owned windows with their owner). Prompts: Esc = the IsCancel button; a prompt with
  none closes with -1, and every caller maps -1 to the safe choice (Go back / Cancel / remind later), never a confirm.

Keyboard shortcuts (Dec 2026; checked in the app against `simulate --first 6001 --faults` by raising key events inside the app, not on real hardware):
- One table: `Core/Shortcuts/ShortcutTable` (pure, `ShortcutTableTests`): action, `KeyChord` (our own `ShortcutKey`/`ShortcutModifiers`, no WPF),
  scope (MainWindow, DeviceList, PointList, ValueBox, ToolWindow, AnyWindow), group, name, detail. Everything else is built from it:
  `MainWindow.Shortcuts.cs` (`BindShortcuts`: main-window keys are window `InputBindings`, so they work from a list, a text box, a drop-down and for
  toolbar buttons hidden in More; scoped keys are bindings on the device list, point grid and tree, the override boxes and the property Change box),
  `{app:Gesture Action}` for menu `InputGestureText`, `{app:Tip Action, Text='...'}` for tooltips (`ShortcutTable.WithKeys` adds "(F5)"),
  `ShortcutsWindow` (Help > Keyboard shortcuts, an `IToolWindow`), and `EscapeToClose` reads Esc and Ctrl+W (`ShortcutKeys.Matches`).
  A key whose command cannot run says why in the status bar (`RunOrSay`) instead of doing nothing.
- The set: F5 scan, Ctrl+O/S jobs, Ctrl+E export device, Ctrl+F Find, Ctrl+Shift+A Alarms, Ctrl+Shift+D Watch list, Ctrl+D watch/unwatch the
  point, Ctrl+L live values, Ctrl+1/2/3 and F6/Shift+F6 panes (`FocusPane`: the selected list item, grid cell or tree item, else the first; the detail pane's
  first control, or the pane itself when it has none; F6 skips the detail pane while it shows nothing), F2 override value box (says why when the form is hidden), Ctrl+Enter in the value/priority
  boxes or the Change box = the Write... / Change... command, Ctrl+C device address (device list) / point name (point list), Ctrl+Shift+C point
  value, Ctrl+Shift+R Read-only ON (never off), F1 Lessons, Esc, Ctrl+W (tool windows only, same `OnEscape` rules, skipping the drop-down step),
  Ctrl+K Check device (reads only), Ctrl+Shift+F the filter box (Ctrl+F stays Find, as shipped): in the main window the network check drop-down's while it is open,
  else the box of the area holding the focus (write log, devices, the detail pane's properties, else the points; never another pane's; with
  none showing the status bar says why; `MainWindow.FocusFilter`), in a tool
  window its one visible box (`FilterBox.RegisterShortcut`, a class handler next to `EscapeToClose`; a window without one ignores the key). A new shortcut: add it to the table (tests forbid duplicate
  gestures per scope, main-window keys on text-box keys (Ctrl+A/C, Enter...), Alt or bare letters, and action names for anything risky).
- No shortcut writes or confirms. `ShortcutAction` has no member for restart, mute, out of service, release of others' slots, acknowledge,
  Read-only off or MS/TP join (tested by name). Every confirmation that sends something to a device (write/release, property change, out of
  service, device actions, acknowledge, alarm listen) opens with Cancel focused (`MainWindow.CancelFocused`); the leave/earlier-session prompts
  keep Release focused (giving control back is the safe answer there). `PromptWindow` ignores Enter and Space on a BUTTON (text boxes in a prompt
  still get them) while a key that was down when it opened is still held, when repeating, or with a modifier: WPF's `IsRepeat` only compares with
  the previous key-down, so holding Ctrl+Enter would otherwise reach a button. A held key is forgotten once it is seen up (on Activated and on each
  key), so it cannot stay blocked after being released elsewhere. This was seen in testing: a posted Enter on a deliberately focused confirm
  button wrote to the simulator.
- Main-window keys must not be text-box keys: `ShortcutTable.TextEditingKeys` (Enter, Esc, Tab, Space, Ctrl+A/C/X/V/Z/Y, Ctrl+Shift+Z, and the
  editing/arrow keys with Shift/Ctrl) is what the tests check against. A toolbar twin in More shows its keys through `WithKeysConverter`
  (a Fluent Button ignores StringFormat/ContentStringFormat on bound Content).
- Testing tip: several agent threads share this desktop (and `%LOCALAPPDATA%\BACprobe`), and Larry may be using it, so never SendInput keys.
  The shortcut checks used a scratch `DOTNET_STARTUP_HOOKS` assembly with a named pipe that raises PreviewKeyDown/KeyDown on a chosen element on
  the UI thread, with modifiers set by `SetKeyboardState` on that thread (KeyGesture reads `GetKeyState`). It needs no foreground window. Keys into an
  open modal prompt were posted to the prompt's HWND from the hook's own thread (`AttachThreadInput` from another process resets the UI thread's
  key state, which made a "held" Enter look released and let it through: a harness artifact, not something a real held key can do). A hook call that opens a modal blocks until it
  closes, so open prompts with a fire-and-forget call. An exception in a hook call reaches the app's handler and writes a `crash-*.txt`: delete it.
- Testing tip: this PC's console session renders WPF normally at 125% (DPI 120), but focus-steal prevention blocks SetForegroundWindow, so keys sent
  with keybd_event go to another window. Post WM_KEYDOWN/WM_KEYUP to the window's HWND after putting focus inside it with UIA `SetFocus()`.
  Owned tool windows and prompts are UIA DESCENDANTS of the main window, not children of the desktop. The Windows 11 file dialog's name box
  ignores UIA ValuePattern and WM_SETTEXT; posted WM_CHAR to its Edit works for Open, and the Save dialog's suggested name can be accepted
  with WM_COMMAND IDOK. Popups with StaysOpen=False close when the next command runs: open and check them in one script.
  Main-window menus DO open by UIA: `ExpandCollapsePattern.Expand()` on "Tools" (or "View", then "Theme"), then Invoke the item.
  The main window's MinHeight (600) is above 580 DIP: to size it like a 1366x768 laptop at 125% on a big monitor, start the app with
  `DOTNET_STARTUP_HOOKS` pointing at a scratch assembly whose `StartupHook.Initialize` registers a `Window.Loaded` class handler that lowers
  MinWidth/MinHeight (what `WindowFit` does on the small screen); PrintWindow(PW_RENDERFULLCONTENT) captures a window even when covered.
  Other threads may run their own simulators and BACprobe.App at the same time: they share `%LOCALAPPDATA%\BACprobe` (settings.json, write-log.txt),
  so restore by removing your own lines, and stop only your own process ids.

Multi-select (Dec 2026; checked in the app against `simulate --first 7301 --devices 3 --faults --objects 40` by UI Automation at 1093x580 DIP
(chart window 1038x547), light and dark, read-only on and off; not on real hardware): the point grid is `SelectionMode="Extended"` (Ctrl/Shift+click,
Shift+arrows, Ctrl+A). Its selection is synced by hand (`MainWindow.OnPointSelectionChanged` -> `MainViewModel.SetPointSelection`, rows in list
order), NOT a SelectedItem binding: with several selected `SelectedObject` is null, and a binding would push that null back and clear the grid.
`SelectedObject` is the row only when exactly one is selected, so one-point behaviour is unchanged. Code that picks a point (Go to point, the folder
tree) calls `SelectPoint(row)`, which raises `PointSelectionRequested`; the window sets the grid's SelectedItem (clears the other rows), so Go to
point always ends on exactly one point. Rows a filter hides (Show box, filter box, live filtering) leave the grid's selection and so the view
model's: an action never applies to a point the tech cannot see. Live updates do not touch the selection. Switching Folders on with several
selected unselects them (the TreeView is single-select; Ctrl+A in the tree says why). With 2+ selected the detail pane shows the multi-point card
(`MainViewModel.Selection.cs`, `MultiCardScroll`): count, device, how many are overridden / have a problem / are watched (recounted on live flag
changes and watch changes), and Watch (`WatchList.PlanBulk`/`ApplyBulk`: add the missing ones, all or nothing under the 200 cap; remove all
when every one is on it; Ctrl+D the same), Chart (live only, points with a present value, at most `MultiTrend.MaxSeries`; reads them through
its own `WatchViewModel`/`WatchSession`, owned and disposed by the `MultiTrendViewModel`), Export (only those rows, `<device>-selected-points`),
and Copy: as a table (`Browsing/PointTable`: tab-separated header + Object, Name, Value at full precision, Units, Override, Status; tabs/line
breaks flattened, formula guard as CSV), names, values, object IDs (`QuickCopy.ObjectIdText`, AV:3) and one Wireshark filter ORing the objects
(`QuickCopy.WiresharkFilterForObjects`). The right-click items and Ctrl+C / Ctrl+Shift+C apply to every selected row. NO bulk writes: no
override form, priority panel, properties, Out of service, Change box or Note with several selected; F2 says why. Not built (an option for
Larry): "Release my overrides on the selected points". Ctrl+A is `ShortcutAction.SelectAllPoints` (PointList scope; never a main-window key).

Filter boxes (Dec 2026; checked in the app against `simulate --first 5001 --devices 12 --faults --dup --differ --objects 120 --router "7101:3,7102:2"`
by UI Automation at 1093x580 and 1366x728 DIP (tool windows 1038x547), light and dark; not on real hardware):
- Matching: `Search/TextFilter` (pure, Core) = Find's word rules (`PointSearch.Tokens`/`Normalize`): every word must appear in one of the row's
  fields, case-insensitive, "-", "_", ":" and line breaks as spaces (so "av:3" finds "AV 3"), a "quoted phrase" inside ONE field; words may match different fields ("ahu 1001"). No scoring,
  no `is:` filters (the Show box does those). `CountText` ("12 of 340"), `NoMatches`, `SameAs` (a typed space does not refilter).
- `App/ListFilter<T>`: one per list, over the list's DEFAULT collection view (so the device grouping and the object list's live filtering stay;
  a grouped view drops empty groups by itself). The filter runs when the text changes or on `Reapply()`, never because a value changed; rows
  added later are checked as they arrive; the count follows the view's AND the source's CollectionChanged (the view raises nothing for a row it filters out; posted at Background, so loading 1000 rows counts once).
  Each list names only text that does not change by itself (never live values), so a live update cannot move a row in or out.
  `App/FilterBox` (UserControl, the one look): placeholder, the count and a clear (x) inside the box (the Fluent TextBox's own delete button,
  shown on focus at the same spot, is collapsed in code from LayoutUpdated, subscribed only while Loaded: two crosses otherwise), "No matches. Clear the filter" (link) under it when the text
  hides every row, `Target` scrolls the selected row back into view after a refilter. Esc in a box with text clears it and goes no further;
  `EscapeToClose` clears a tool window's non-empty filter before closing it (from anywhere in the window), so the second Esc closes.
  The text is never saved; it stays while the app runs (across devices, points and rescans), like the Show box.
- Where: devices pane (number, name, address, vendor, model; re-applied as each device's details arrive during a scan; hidden until there are
  devices), points (object "AV 3", "av:3", type, name, description; not the value; hidden in the Folders view; Folders moved to the live-values
  group so the header stays two lines at 1093), properties (name only: the Present_Value and Priority_Array rows are REPLACED on live updates,
  and a replaced row is re-checked), write-log drawer (the line), network check drop-down (title and detail; outside its scroll area),
  Watch list (device, object, name; Chart with one or no rows selected charts what the filter shows), Alarms (device, point, name, state;
  the list is rebuilt on every read), Compare points (object, both names, both values, result). Skipped: Compare's property grid (one
  point's ~30 properties under a filtered list), Find (it is a search), Lessons (14 items), BBMD check tables, the MS/TP window (has a MAC filter),
  the Alarms "could not check" list.
- Selection: a refilter keeps the selected row while it still matches. The device list binds SelectedItem one way plus
  `OnDeviceSelectionChanged`: a device the filter hides stays selected (its points and card stay), and the list selects it again when the
  filter shows it (`ReselectHiddenDevice`). Because the list's own selection then cannot see that device leave, `Devices.CollectionChanged` drops a selected device that is no longer
  in `Devices` (rescan, Open job). A point or other row the filter hides is unselected. Go to point (Find, Alarms, Who-Has) keeps the device
  filter (a hidden device can be selected), and `RevealPoint` clears the points text, then the Show box, when they hide the point; picking a
  point in the folder tree does the same (before, a point the Show box hid could not be picked there at all). "No matches. Clear the filter" shows
  only when clearing the text would bring rows back; when the Show box hides everything it is "0 of n".

Single-instance tool windows (Dec 2026; checked in the app against `simulate --first 7401 --devices 3 --faults --objects 30` (+ `--first 7461
--bbmd --bbmd-port 47921` for the BBMD check) by UI Automation at 1093x580 DIP, light and dark; not on real hardware): a press of a tool button,
menu item or shortcut for a window that is open brings that window forward instead of opening a second copy (two alarm lists disagreed after an
ack, doubled the traffic, and a second MS/TP monitor could not open the COM port). Core `ToolWindows/`: `ToolKind`, `ToolWindowRules` (scope and
`UsesConnection` per kind), `ToolWindowKey` (factories per scope; they throw on the wrong one), `ToolWindowRegistry<T>` (every open window with its key
until it closes; the newest answers to a shared key, so a window whose key a newer one took (a replaced chart, a retyped check) is still closed
on a reset; `Add` also re-keys; `TakeConnectionBound` forgets at once and returns what to close), `ChartReuse` (Decide +
Question); tested in `ToolWindowTests`. App: `ToolWindows` (static, UI thread: `BringForward` = restore to the state before minimising, Show,
`WindowFit.BringOnScreen` (the window's OWN monitor, never moved over to the owner's; `ScreenFit.BringInside`: a window inside the area,
snapped to half the screen included, is left alone, only one bigger than the whole area shrinks, so not the 95% `Clamp`), Activate, and Topmost on/off when Windows refuses the
activation; `Show(key, window)` lists it and forgets it on Closed; `CloseConnectionBound` on `ConnectionReset`), `IReusedToolWindow.BroughtForward`.
`MainViewModel` asks `BringForward(key)` BEFORE it builds a view model (so a live session is never rebuilt); every `Show*` delegate takes the key.
The rules: one per app = Find (brought forward with its words and results; the query box gets focus with its text selected), Alarms (as it is; no
automatic re-read), Watch list (keeps its session; when points were added or taken off since it read the list, `WatchList.ChangedSince` puts
"press Refresh" in its status, also after a first read that was still running; device names are looked up, not copied, so Refresh
picks up names the scan read later; refused while a scan is running, since a window opened then would hold no devices for good), Compare (keeps its pair and results), Check BBMD (the same BBMD and adapter brings it forward; another one is checked
in the open window, `BbmdCheckViewModel.Retarget`; one asked for during a check runs when that check finishes, unless the window was closed meanwhile), the MS/TP window, Keyboard
shortcuts, Lessons (a "Learn more" still jumps to its lesson; the menu keeps the one being read). One per point (`DeviceKey` + object id): View
trend, Trend live. One per device (`DeviceKey`, plus one for "no device picked"): Check device, not re-run; a run for a retyped number/address
re-keys the window (`DeviceCheckViewModel.TargetChanged` -> `ToolWindows.Rekey`, the address written as a scan writes it,
`AddressInfo.Describe` of the parsed address, so "192.168.1.20" matches "192.168.1.20:47808"), so the device it was opened on gets a fresh window. One per opener: the chart from the
Watch list and the chart from the point list (`MultiTrendViewModel.Points` = device + object; same points in any order bring it forward unless the watch
list was refreshed under the chart (its rows are no longer the watch window's, so it gets no new values: `openIsCurrent: false`), other points
replace it when it has no samples, else `MultiTrendWindow.AskReplace` asks with Keep focused and as Esc, the chart brought forward first so the tech
sees what would go; the point-list chart decides before reading, asks again after the read if the open chart gathered samples meanwhile, does not
overwrite the status when a reset closed the chart during the question, and a second press while it reads says so). Esc and Ctrl+W were NOT driven in this round (posted keys did
not reach a window that was not in the foreground); closing by WM_CLOSE and re-pressing opened a fresh window, and the close path is the same.

Tool window layout (Dec 2026, UI redesign phase B; checked in the app against `simulate --first 7801 --devices 3 --faults --differ --objects 40 --bbmd
--bbmd-port 47941 --bbmd-peer` at 1038x547 DIP, light and dark, read-only on; not on real hardware; the MS/TP window was left
alone while the MS/TP front-door rework rewrote it, and has not been converted yet). Every tool window (Find, Watch list, Compare, Alarms, Trend, Live trend, Chart, Check device,
Check BBMD, Lessons, Keyboard shortcuts) follows the keyboard shortcuts window, which looked best. The rule for a new window:
- Margin 20,16. Header first: a `SubtitleTextBlockStyle` heading, then ONE short line (`ToolDescriptionStyle` in App.xaml: Fluent's
  `TextFillColorSecondaryBrush`, wrapping) saying what the window is and what to do. The heading is the tool's name ("Alarms", "Check device"),
  or for a window about one point or log, that point/log and its device ("Zone Temp (Analog Input 1) on AHU-1 (device 1001)", trimmed, full text
  in the tooltip). The window's own actions sit at the top right of the header (Refresh, Export, Check again); controls that act on a box stay
  next to it (Find's buttons, Compare's A/B pickers).
- Then the controls row (filter box, tick boxes), then the result line in `BodyStrongTextBlockStyle` (Compare, Alarms, trends, Check device;
  collapsed while empty), then the content. Section headings inside (Compare's properties, BBMD tables, Alarms' "Could not check everything")
  are `BodyStrongTextBlockStyle` too.
- Status at the BOTTOM left, plain text colour, wrapping; window-level buttons (Go to point, Copy as text, Close) at the bottom right.
  Buttons Padding 14,4; the window's main action may be `AccentButtonStyle` (Compare, Check device's Run).
- Titles: "Tool" or "Tool - subject", in the words of the menu item that opens it ("Lessons", "Check BBMD - 10.0.0.5").
- Empty lists: a line drawn over the list's empty area (`EmptyListStyle` in App.xaml: centered, secondary colour, hidden while its text is
  empty, not hit-testable, a plain TextBlock so UI Automation reads it), its text from `Core/Display/EmptyListText` (pure, `EmptyListTextTests`):
  why the list is empty and what to do next, with shortcut keys from `ShortcutTable`. It says nothing when the filter box is what hides the rows
  (the box's own "No matches. Clear the filter"), and the status line does not repeat it. A line must never claim more than BACprobe checked.
  Find: before a search / no match / Who-Has with no answer / reading all devices; unread devices are "press Read all devices" when connected but
  "no points saved in this job: Scan" from a saved job (offline, Read all devices can only use what the job saved; `UnreadHint`, also on the status
  line). Watch: no points (an empty window that missed points added since says nothing, its status says press Refresh). Compare: under two
  devices / not compared / reading / failed / no differences ("Untick Differences only") / only live inputs differ (never "the same" while
  Set aside live inputs hides some). Alarms: reading (its own flag: IsBusy also covers Live on/off) / nothing to list / some devices could not be
  asked (never "no device reports") / nothing waiting to be acknowledged (a device without Acked_Transitions counts as acknowledged, so not "all
  acknowledged") / no device could be asked / the read failed. Starting a compare clears the previous pair's points, so a tick box changed during
  the read cannot bring them back.
- Lessons: the list's titles wrap (horizontal scrolling off), so a long title reads in full at 1038 DIP; the lesson title is BodyStrong at 18.
- Fit: a window's row MinHeights must leave room at 1038x547 DIP for the header (a two-line description), the result line and the status: the BBMD
  check's were lowered to 110/80/64 for that. PromptWindow's headline uses `SubtitleTextBlockStyle` (same size and weight as before).

Accessible names (Dec 2026; checked in the app against `simulate --first 7551 --devices 3 --faults --stuck --differ --objects 120 --bbmd --bbmd-peer`
by UI Automation, light theme, read-only on; not with a real screen reader and not on real hardware): every row of every list, grid, tree and items
control has a name in the words a tech would say, most important first. Before, WPF named a row after its item's `ToString()`, so Narrator and UIA
saw "BACprobe.App.ObjectRow" or a record dump ("PropertyRow { PropertyId = 75, ... }").
- How: each row type's `ToString()` returns its name (an `AccessibleName` property where the row changes in place). With no
  `AutomationProperties.Name` on the container, WPF's item peers (ListBoxItem, DataGridRow, TreeViewItem, a plain ItemsControl's items, ComboBox
  items) read `item.ToString()`, so no item container style is needed (none could be added without dropping the Fluent look) and it works in every
  list kind. The name is built when a UIA client asks, so it always has the live value and costs nothing otherwise (FindRow, a snapshot like its
  other text, builds its name once per result). Rows that change in place raise
  PropertyChanged for `AccessibleName` too (`ObjectRow.Refresh`/`DeviceRow.Refresh` raise `string.Empty`; WatchRow, CheckStepRow, LegendItem name
  it), for any binding to it. No UIA name-changed event is raised: a screen reader re-reading the focused row on every live update would be noise.
  The folder tree's visible text (`StructureNode.Text`) used to show an old value after live updates; nodes now notify (see "Meaning colours").
- Words: `Core/Accessibility/AccessibleText` (pure, `AccessibleTextTests`): `Clean` (one line: breaks/tabs to spaces, control characters,
  bidi overrides and zero-width marks dropped, spaces collapsed, capped at 300 with "…"; unlike `LogText.OneLine` nothing is escaped, since a
  name has no fields), `Field` (a device's text for one part: `Clean` at 100 chars, so a long name cannot push the value, override or alarm past
  the 300 cap), `Join` (", " between non-empty parts, "-" skipped), `Point` ("AV 3, Zone Setpoint, 72.5 °F, overridden at priority 8
  (Manual Operator), in alarm, fault: open loop": rounded value with units or state name, `OverrideWords`, `ProblemWords` from `PointHealth`),
  `Device` ("Device 1001, AHU-1, 192.168.1.20:47808, Acme"), `Finding` ("Warning: title. first sentence of the detail"), `Preflight` ("Pass: check.
  message"), `Alarm` (state, point, name, value, device, since, "not acknowledged: to alarm"; nothing when none waits, since the fallback read
  assumes "acknowledged" when a device gives no Acked_Transitions). Core records name themselves in
  Core: PropertyRow ("Present Value, 72 °F"), StructureNode ("Folder VAV Box, 3 items" / point / "on device n"), Point/PropertyCompareRow ("A 72 °F,
  B 68 °F, different", "named X on B"), BdtRow/FdtRow, MstpNodeRow (column order), MstpLogLine (adds "damaged" where only a colour showed it),
  ConfirmFact ("Priority: 8 - Manual Operator"), PriorityChoice, Lesson; `PriorityPanelLine.Description` adds "life-safety slot" for an occupied
  1/2/5/6. App rows: FindRow (point + "device n name"; I-Have + "answered Who-Has"), WatchRow (point + read problem + device), AlarmRow,
  TrendRecordRow, CheckStepRow ("Ping ...: done, 3 of 3 replied"), LegendItem ("Zone Temp, now 72 °F"), ShortcutGroupRow/ShortcutRow, and the
  combo choices (StateChoice, PrioritySlotChoice, PointFilterChoice, RangeChoice) say their label (state and slot labels hold device state
  names, so they are built through `AccessibleText.Line`; the parser text and priority stay raw). A list of plain strings is named by the string
  itself, so one holding device text keeps it on one line: the live alarm log and the watch list's device lines go through `AccessibleText.Line`
  (`Clean` without the length cap, since it is also the text shown), the write log through `LogText.OneLine`; the network map lines and the port
  lists hold no device text. `FirstSentence` ends a sentence only at ". " before a capital letter and outside double quotes, so "Bldg. 2" or a
  quoted device name does not cut a finding short. The results banner's ✕ is named "Dismiss this message"; the multi-point card's Watch button
  is named by what it will do ("Remove 2 from watch list"). Visible device text elsewhere (grid cells, labels) is still shown raw: names only here.
- Cost, measured: 3.5 µs a point name (1000 in 3.5 ms). With 1017 points and live values on, the app used 688 ms of CPU in 30 s with no UIA client
  and 1188 ms while a UIA client read every visible row's name once a second (522 names, about 2 ms of it building names; the rest is WPF's UIA).
  The DataGrid's peers cover only realized rows, so a UIA script must scroll or use the filter box to reach a row far down the list.
- Rule for a new row type: give it `ToString()` returning a name built with `AccessibleText` (device text only through `Clean`/`Join`), put the
  wording in Core with a test when it carries logic, say in words anything the row shows only by colour or icon, and never leave a record's default
  `ToString()` (it dumps every field). An icon-only button needs `AutomationProperties.Name`. An empty DataGrid cell is named by WPF as "Item: <row
  name>, Column Display Index: n"; that is WPF's, left alone.
