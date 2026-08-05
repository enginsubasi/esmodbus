# esmodbus

Windows application for monitoring, controlling, automating and diagnosing
Modbus RTU devices.

Phase 1, implemented here, covers foundation and monitoring: multi-port RTU
polling, device profiles, live values, trending, bus health, CSV logging and
startup restore. Control, automation and diagnosis follow in later phases.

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
| `settings.json` | Application settings |

Profiles and workspaces are human-readable and diff-friendly, so they can be
shared by email or committed to a repository.
