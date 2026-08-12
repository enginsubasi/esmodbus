# esmodbus

Windows application for monitoring, controlling, automating and diagnosing
Modbus RTU devices.

Implemented so far: multi-port RTU polling, device profiles, live values,
trending, bus health, CSV logging and startup restore (Phase 1), plus manual
writes from the live grid — per-tag write policy, a confirmation showing the
raw register value, mandatory read-back verification and an append-only audit
trail (Phase 2).

Automation (rule engine, sequence runner, scheduler) and diagnosis follow in
later phases.

## Requirements

- .NET 8 SDK or later (built with 9.0.200 targeting `net8.0`)
- Windows 10 or later

## Build and test

```powershell
dotnet build
dotnet test
```

No hardware is required for any test.

Run a single test class:

```powershell
dotnet test --filter PollGroupBuilderTests
```

## Run

```powershell
dotnet run --project src/EsModbus.App
dotnet run --project src/EsModbus.App -- --workspace demo
```

`--workspace <name>` opens that workspace on launch instead of the last one
used. The name must match an existing workspace file; an unknown name is
silently ignored and the app starts with no workspace open.

## Concepts

A **device profile** describes a device type: its tags, their addresses, data
types, scaling and poll groups. Profiles are reusable across sites and are
created in the profile editor or imported from a vendor CSV.

A **workspace** describes what is wired up at one site: COM ports, their serial
settings, and which slave ids sit on them bound to which profiles. One profile
serves many device instances.

Addresses are zero-based PDU offsets. Enter `0` for 40001 and `9` for 40010.

## Storage

Everything lives under `%AppData%\EsModbus\`:

| Path | Contents |
|---|---|
| `profiles\*.json` | Device profiles |
| `workspaces\*.json` | Site configurations |
| `logs\<workspace>\<yyyyMMdd>.csv` | Narrow archive: timestamp, device, tag, value, quality |
| `audit\<yyyyMMdd>.csv` | Every write attempt, including refused ones |
| `settings.json` | Application settings |
| `finder.json` | Device Finder axes and timings |

Profiles and workspaces are human-readable and diff-friendly, so they can be
shared by email or committed to a repository.

The audit file is kept apart from the readings on purpose: proof of what was
changed should not arrive buried in a million rows of telemetry. It is flushed
per row and opened so it can be read while the application runs, and it is
never pruned or rotated beyond the daily boundary.

## Writing a value

Writable tags are editable in the Live Values grid; a read-only tag's cell will
not enter edit mode. Type a value and press Enter, and a confirmation appears
showing the device, the tag, the old and new engineering values, and **the raw
register value that will actually go out** — so an operator entering 23.75 on a
tag scaled by 0.1 can see that 238 is what gets sent. There is no way to
suppress the confirmation.

After the write the value is read back from the device and the grid shows what
the device actually holds, not what was typed. A device that silently clamps a
value is visible immediately, and in the audit row, where the sent and read-back
columns differ.

## Finding devices

A Modbus RTU slave is reachable only when the master already knows its baud
rate, its character format and its address. Get one wrong and the device is
silent, and silence looks identical to a dead device, a cut cable and a wrong
address.

**Find Devices…** sweeps the combinations and reports what answered. It is
read-only: it issues only function code `0x03` to probe and `0x11` to identify,
never a write and never a broadcast.

It works in three stages. It listens first, because a bus that is already being
polled reveals everything with nothing sent. It then sweeps the configured baud
rates, character formats and addresses, most likely combination first —
19200/8E1 is tried before 115200/8N2, and address 1 before address 200. Every
candidate is finally re-probed with a longer timeout, and one that does not
answer consistently is reported *unconfirmed* rather than dropped: an
intermittent responder is a finding worth showing.

An exception response counts as a find. A device answering "illegal data
address" has proved its presence, its address and its line settings exactly as
firmly as one that returns data.

8N1 is swept but flagged non-standard. It is a 10-bit character the
specification does not allow, common enough in shipped devices that leaving it
out would make the finder fail on real hardware — and worth seeing in the result,
because it explains why a device may be flaky.

Narrowing any axis is the main lever on how long a scan takes. Picking a product
profile narrows them automatically and puts that product's factory defaults
first. Scanning a port stops any channel using it for the duration and restarts
it afterwards. Results are session state and are not saved; the axes are, in
`finder.json`.
