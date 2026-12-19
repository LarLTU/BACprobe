# BACprobe

A free, open-source BACnet explorer for Windows, built for building-automation technicians.
New techs get guided setup and plain-English diagnostics; experienced techs get fast discovery,
raw properties and packet-level detail.

**Status:** Phase 1 (BACnet/IP) feature-complete, **tested against simulated devices only**.
It has not yet been run against real controllers. Expect rough edges, and please report what you find.

## What it does today
- **Connect wizard with pre-flight checks** - adapter up, valid IPv4 (not 169.254), UDP 47808 free, names the program
  holding the port, warns about virtual adapters and two adapters on one subnet. Every problem comes with a likely cause and a next step.
- **Discovery** - Who-Is (optionally an instance range), then reads name, vendor, model and firmware for each device.
- **Network check** - after every scan, flags two devices using the same device number, a device that was never given one (4194303), two MS/TP devices with the same MAC, and a gateway answering as several devices. Open a saved job first and the scan also reports what is missing, new, moved or changed since. Each finding says the likely cause and what to do.
- **Network map and routers** - which devices are on which BACnet network, and which router serves each one, so a missing MS/TP trunk shows up as "router announces network 1001 but no devices answered" with the usual causes (wiring, baud rate, max-master) instead of just silence. Also flags two routers announcing one network number and devices on a network no router announced. `bacprobe routers` lists them.
- **Check this device** - one click on the device card (or right-click a device) answers "is it there, how fast, and if not, why?" without a rescan: it pings the device (or its router), sends a Who-Is for exactly that number to its address and as a broadcast, then times a few small reads. The verdict comes in plain English with a likely cause and next step: answers ping but not BACnet (port, firewall, muted), answers reads but not Who-Is (broadcasts or BBMD), answers Who-Is but its reads time out (busy, router path), slow for its medium, a duplicate number, a moved device. Reads only, so it works in read-only mode, and it sends less over MS/TP. `bacprobe check --device <n>` does the same.
- **MS/TP trunk** - the MS/TP... button opens one window that only listens through a USB-RS485 adapter: every master, the token going round, damaged frames pinned on a node, and findings with a likely cause and next step; save the capture or export it for Wireshark. Demo shows a made-up trunk, clearly labelled, so you can learn it with no adapter. After 15 s of a clean live listen it offers to join the trunk as a master (a free MAC, a sensible Max_Master), and only when you type JOIN does BACprobe transmit; then every other feature works through the trunk. `bacprobe mstp-monitor` and `mstp-discover` do the same from the command line.
- **Write explainer** - when a write is refused, or the device says yes but the point does not change, BACprobe reads the point back and tells you why in plain English: value outside the allowed range, wrong kind of value, point not commandable, priority 6 reserved, write-protected, or a higher priority (named) holding the point. Every explanation ends with a likely cause and a next step. Try it with `bacprobe simulate --stuck --protected`.
- **Find a point** (Ctrl+F) - type words and see every matching point on every device: `zone temp`, `"supply fan"`, `damper is:overridden`. All words must match the name, description, type, units, value or device name, with name matches first. Double-click a result to jump to it. Works from a saved job offline too.
- **Object browser** - object list with names, values and units; every property of an object. Vendor-specific
  properties and object types are shown as "vendor-specific" with raw values, never hidden.
- **Several points at once** - Ctrl+click, Shift+click or Ctrl+A in the point list, then add them to the watch list (or take them off), chart up to 8 together,
  export just those points, or copy them: as a table that pastes into Excel as columns, or their names, values, object IDs or one Wireshark filter.
  Overrides, Out of service and settings still change one point at a time: with several selected there is no write form at all.
- **Live values** - switch on "Live values" and the point list keeps itself up to date, so you can watch a damper move, see a write take effect, or catch someone else's override appear. It asks the device to push changes (COV) and polls only the points or devices that refuse; changed values flash teal. Subscriptions are renewed automatically, and a slow safety poll catches anything missed.
- **Override indicator** - points held at manual-operator priority (8) or higher show in violet with the priority, whoever set the override.
- **One colour per meaning, in every window** - red = fault, amber = alarm or warning, magenta = out of service, violet = overridden,
  green = OK, blue = information, teal = just changed (or different, in Compare). The words say it too (a value that just changed is also bold), so nothing depends on
  telling colours apart, and every colour is checked for contrast in the light and dark themes, selected rows included.
- **Trend logs** - select a trend log and open it to see its recorded history as a chart (with hover read-out) and a table, for the latest 100, 500, 2000 or all records. Shows what the log records, how often, and whether it is switched off or has overwritten old data. Save the records to Excel (real dates and numbers, so Excel can chart them) or CSV.
- **Safe writes** - a confirmation in plain English that names the priority (8 = Manual Operator is the default),
  a write log, and a prompt before you disconnect that lists the overrides you left in place and offers to release them.
- **Keyboard shortcuts** - F5 scan, Ctrl+O / Ctrl+S jobs, Ctrl+E export, Ctrl+F find, Ctrl+Shift+A alarms, Ctrl+Shift+D watch list,
  Ctrl+D watch this point, Ctrl+L live values, Ctrl+K check device, Ctrl+Shift+F the filter box, Ctrl+1/2/3 or F6 to move between the panes, F2 to the override value, Ctrl+C / Ctrl+Shift+C
  to copy a point's name / value (every selected point's, one per line), Ctrl+A to select every point, Ctrl+Shift+R read-only on, F1 lessons, Esc or Ctrl+W to close a tool window. Help > Keyboard shortcuts
  lists them all. No shortcut writes: Ctrl+Enter in the override box only opens the confirmation, which starts with Cancel focused.
- **BBMD foreign-device registration** - reach devices on other subnets; renews automatically and explains refusals and timeouts.
- **Export** - CSV, Excel (.xlsx) and EDE point lists. Text that came from devices is neutralised so a point named `=...` cannot run as a spreadsheet formula.
- **Job files** (`.bacprobe`, SQLite) - save a site visit (devices, points, notes, write history) and reopen it later, offline.
- **Simulator** - fake devices and a fake BBMD, so you can try everything with no hardware.

Fully local: no cloud calls, no telemetry.

## Not yet
- Testing on a real MS/TP trunk: the listen-only monitor and joining a trunk as a master are built, but have only run against
  synthetic data and an in-memory loopback, never a real adapter or trunk. Try them on a bench trunk first, not a customer's.
- Trend Log Multiple and event logs. (Schedules and calendars are intentionally left out: this is a troubleshooting tool.)
- EDE state-text, limit and COV columns (left empty); the EDE layout has not been checked against a real EDE consumer

## Download
Get the latest `BACprobe-<version>-win-x64.zip` from [Releases](https://github.com/LarLTU/BACprobe/releases), unzip it anywhere
(a USB stick works), and run `BACprobe.App.exe`. Nothing to install: .NET is included. The command line is `cli\bacprobe.exe`.

- Windows SmartScreen may say "Windows protected your PC", because the download is not code-signed. Choose **More info**, then **Run anyway**.
- The first scan makes Windows Firewall ask about BACprobe. Allow it on **Private** networks, or the devices' answers are dropped
  (the pre-flight check warns about this).
- To check the download: `Get-FileHash BACprobe-<version>-win-x64.zip -Algorithm SHA256` should match the `.sha256` file next to it.

## Quick start (from source)
Requires Windows and the .NET 10 SDK.

```
dotnet build BACprobe.slnx
dotnet test

# desktop app
dotnet run --project src/BACprobe.App

# no hardware? start fake devices in one terminal...
dotnet run --project src/BACprobe.Cli -- simulate --devices 3 --bbmd
# ...then scan from the app, or from another terminal:
dotnet run --project src/BACprobe.Cli -- discover
```

## Command line
`bacprobe` (from `src/BACprobe.Cli`) is also a test harness and a scripting tool.

| Command | Purpose |
|---|---|
| `adapters` / `preflight` | List network adapters; run the pre-flight checks |
| `discover [--low n --high n] [--bbmd <ip>] [--job <file>]` | Find devices, then run the network check (duplicates, device health, changes since a saved job) |
| `objects --device <n> [--tree]` | List a device's objects with values (`--tree`: in the device's own folders) |
| `read --device <n> --object ai:1 [--property present-value]` | Read all (or one) property of a point |
| `write` / `release --device <n> --object ao:1 --value 25 [--priority 8]` | Override a point / give it back (asks to confirm) |
| `write --device <n> --object ai:1 --property high-limit --value 80` | Change a setting (no priority, nothing to release; warns about settings with side effects) |
| `watch --device <n> [--object ai:1] [--poll]` | Print a line whenever a value or override changes (COV where supported) |
| `trend --device <n> --object tl:1 [--last 50 \| --all] [--out file.xlsx]` | Show a trend log and save its records |
| `find <words> [--device <n> \| --job <file>]` | Search every device (or a saved job) for points; `is:fault`, `is:overridden`... |
| `who-has ("<point name>" \| ai:1)` | Ask the network which device has a point |
| `check --device <n> [--address <ip[:port]>] [--count 5]` | Is one device reachable, how fast does it answer, and if not, why (ping, Who-Is to it and broadcast, timed reads). Exit 5 = problems found |
| `routers` | List routers and the networks they announce (`discover` also prints the network map) |
| `bbmd <ip[:port]>` | Read a BBMD's broadcast and foreign device tables and flag what looks wrong (read-only) |
| `compare --device <a> --with <b> [--object av:1]` | Show what differs between two devices, point by point |
| `alarms [--device <n>]` | List active and unacknowledged alarms, worst first |
| `alarms --device <n> --ack ai:1` | Acknowledge one point's alarm (asks to confirm; logged like a write) |
| `alarms --listen [--minutes 10]` | Add BACprobe to the alarm recipient lists, print alarms as they happen, then take it off again |
| `export (--device <n> \| --all \| --job <file>) [--format csv\|xlsx\|ede]` | Save a point list |
| `job save --out site.bacprobe --all` / `job show site.bacprobe` / `job note` | Save and browse a site visit; add notes to it |
| `report --job site.bacprobe [--out report.html]` | A handover report from a saved job: one HTML page for the next tech or the customer (the app makes a live one: File > Handover report) |
| `clock --device <n> [--utc]` | Set a device's clock to this PC's time, then read it back |
| `restart --device <n> (--warm \| --cold) [--confirm-device <n>]` | Restart a device. You type its number to confirm; scripts pass `--confirm-device <n>`, which must match (`--yes` does not skip it) |
| `mute --device <n> [--minutes 10] [--initiation] [--confirm-device <n>]` | Stop a device talking for 1-60 minutes. Needs the device number, like `restart` |
| `unmute --device <n> [--address <ip[:port]>]` | Undo a mute (a muted device does not answer Who-Is, so give the address `mute` printed) |
| `mstp-monitor --port COM3 [--baud 38400\|auto]` | Listen to an MS/TP trunk without transmitting: masters, token loop, damaged frames, findings; `--pcap` for Wireshark |
| `mstp-discover --port COM3 [--baud auto] [--mac n]` | Join an MS/TP trunk as a master (transmits; listens first and refuses when unsafe) and list its devices |
| `lesson [<name>]` | Short plain-English lessons (BBMDs, the MS/TP token, priorities...) |
| `simulate [--devices n] [--first 5001] [--faults] [--bbmd] ...` | Run fake devices (and a fake BBMD) to try everything without hardware |

`objects`, `read`, `write`, `release`, `watch`, `trend`, `compare`, `routers`, `export` and `check` also take `--mstp COM3 [--baud ..] [--mac ..]` to work
through an MS/TP trunk instead of BACnet/IP. Commands that change a device ask you to confirm; `--yes` answers that for scripts, except `restart` and `mute`, which need `--confirm-device <n>`.

Run `bacprobe --help` for every option. Write history is also appended to `%LOCALAPPDATA%\BACprobe\write-log.txt`.

## Building
Requires Windows, the .NET 10 SDK, and Visual Studio 2026 (".NET desktop development" workload) or VS Code.

`pwsh build/publish.ps1 -Version 0.1.0` builds the same zip a release attaches (self-contained single-file exes, in `artifacts/`).
Every push to `main` and every pull request is built and tested by GitHub Actions, which also keeps that zip for 14 days as a
download on the run's page. To publish a release, push a tag: `git tag v0.2.0 && git push origin v0.2.0` (a tag with a suffix,
such as `v0.2.0-beta.1`, becomes a pre-release).

## Contributing
Real-device reports are the most useful thing right now: which controller, what happened, and (if you can) a Wireshark capture.
Do not include real site data in issues; `.bacprobe` job files and captures are git-ignored for that reason.

## License
MIT. BACprobe uses these MIT-licensed libraries: [BACnet](https://github.com/ela-compil/BACnet) for .NET,
[ClosedXML](https://github.com/ClosedXML/ClosedXML), [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) and
[CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet).
"BACnet" is a registered trademark of ASHRAE; this project is not affiliated with ASHRAE or BACnet International.
