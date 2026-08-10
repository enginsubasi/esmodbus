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
