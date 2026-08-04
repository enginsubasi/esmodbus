# esmodbus — Design: Phase 1, Foundation and Monitoring

Date: 2026-08-04
Status: approved for planning
Scope: Phase 1 in full. Phases 2–4 sketched as direction only.

## 1. Purpose

esmodbus is a Windows application for monitoring, controlling, automating and
diagnosing Modbus RTU devices.

Three user groups drive every decision below:

- **Field commissioning technicians** — configure a device on site, run a
  checkout, save exportable proof.
- **Operators** — leave the app running on a panel PC for continuous
  monitoring, alarms and trending.
- **Anyone working with third-party devices** — the register map is not known
  in advance and must be defined, imported or discovered.

Bench engineering is explicitly *not* a target user group. Where a choice
trades raw flexibility against field robustness, field robustness wins.

esmodbus is greenfield. The existing `esmodpoll` WinForms application remains a
separate tool; no code is carried over. Its address convention is retained
because it is the convention its users already know.

## 2. Phase decomposition

The full product is four subsystems. Each gets its own design, plan and
implementation cycle. This document specifies Phase 1 only.

| Phase | Delivers | Complete when |
|---|---|---|
| **P1 Foundation + Monitoring** | Transport, multi-port poll engine, profile model, profile editor, CSV import, live values / trend / channel health / log views, CSV logging, workspace persistence, autostart | A technician defines or imports a device, sees live values updating, closes the app, reopens it, and everything returns |
| **P2 Control** | Manual writes, per-tag write policy, confirm dialog, role lock, audit log | An operator changes a setpoint safely and the record proves who did it |
| **P3 Automation** | Rule engine, sequence runner, scheduler | Rules fire unattended; a commissioning sequence produces a pass/fail report |
| **P4 Diagnosis** | Bus health statistics, slave and register scanner, shipped profile library, reports | A technician can explain why a bus is unreliable without reaching for an oscilloscope |

P2–P4 are summarised in §11. They are named here only so Phase 1 puts its
seams in the right places.

## 3. Architecture

All logic lives in a UI-agnostic core library. The UI is a thin shell.

```
esmodbus/
  EsModbus.sln
  src/
    EsModbus.Core/          net8.0, zero UI references
      Transport/            ISerialTransport, SerialPortTransport
      Protocol/             ModbusCrc, RtuFramer, ModbusRtuClient,
                            FunctionCode, ModbusExceptionCode
      Profiles/             DeviceProfile, TagDefinition, ProfileStore,
                            CsvProfileImporter
      Engine/               ChannelWorker, PollScheduler, PollGroupBuilder,
                            TagCache
      Historian/            IHistorian, CsvHistorian, TrendBuffer
      Workspace/            Workspace, ChannelConfig, DeviceInstance,
                            WorkspaceStore
      Diagnostics/          ChannelStats
    EsModbus.App/           WPF, MVVM
  tests/
    EsModbus.Core.Tests/    xUnit, no hardware required
```

Two invariants hold the design together:

- `EsModbus.Core` references no WPF type and opens no real serial port during
  tests. `ISerialTransport` is the seam that makes this possible.
- The UI reads state and issues commands. It contains no protocol knowledge,
  no scheduling and no error-recovery policy.

Because the core is UI-agnostic, the choice of WPF is reversible. WPF was
chosen over WinForms because Phase 1 is dominated by live-updating tables,
configuration grids and charts, which data binding and templating express
directly instead of through hand-written update code. Avalonia was rejected:
its cross-platform benefit is unused while the target is Windows panel PCs and
field laptops.

**Dependencies**, all permissively licensed: `System.IO.Ports`,
`CommunityToolkit.Mvvm`, `ScottPlot.WPF`.

**Target framework**: `net8.0` for the core and tests, `net8.0-windows` for the
WPF application.

## 4. Domain model

Three concepts are kept deliberately distinct.

### 4.1 DeviceProfile — what a device type is

Vendor-supplied knowledge, reusable across sites and installations.

| Field | Purpose |
|---|---|
| `Id`, `Name`, `Vendor`, `Version` | Identity |
| `MaxRegistersPerRequest` | Many devices choke well below the protocol limit of 125 |
| `PollGroups` | Named groups, each with a default poll interval in milliseconds |
| `Tags` | List of `TagDefinition` |

A profile always defines at least one poll group. A `DeviceInstance` may
override any group's interval, because the same device type is polled at
different rates at different sites.

`TagDefinition`:

| Field | Purpose |
|---|---|
| `Name`, `Description`, `Unit` | Display |
| `FunctionCode` | Coil, DiscreteInput, Holding or Input |
| `Address` | PDU offset, zero-based. 40001 is entered as `0`, 40010 as `9` |
| `DataType` | Bool, Int16, UInt16, Int32, UInt32, Float32, string |
| `WordOrder` | 32-bit word order varies by vendor and must be per-tag |
| `BitIndex` | Selects one bit from a packed status word |
| `Scale`, `Offset` | Raw 1234 becomes 12.34 °C |
| `Access` | ReadOnly, ReadWrite or WriteOnly |
| `Min`, `Max`, `EnumMap` | Write policy inputs |
| `PollGroup` | Which poll set the tag belongs to |

`Access`, `Min`, `Max` and `EnumMap` are **defined and persisted in Phase 1 but
not enforced**, because Phase 1 performs no writes. Phase 2 enforces them. They
are specified now so profiles authored during Phase 1 remain valid later.

### 4.2 Workspace — what is wired up at this site

`Workspace` contains `ChannelConfig` entries. Each `ChannelConfig` holds one
COM port with its serial parameters — baud rate, parity, data bits, stop bits,
response timeout, retry count, inter-frame delay — and a list of
`DeviceInstance`.

`DeviceInstance` holds a slave ID, a display name, a reference to a
`DeviceProfile`, an enabled flag, and optional per-group poll interval
overrides.

The separation is load-bearing: one profile serves many instances. Twelve
identical meters on a bus are one profile and twelve instances, so the vendor
CSV is imported once.

### 4.3 Persistence

JSON under `%AppData%\EsModbus\`:

```
profiles\*.json
workspaces\*.json
logs\<workspace>\
```

Every file carries a `schemaVersion` integer. Files are human-readable and
diff-friendly, so profiles can be shared by email or committed to a repository.
A corrupt or unreadable file fails loudly, naming the path, without preventing
application startup.

## 5. Poll engine

**One `ChannelWorker` per COM port, on its own dedicated thread.** RS-485 is
half-duplex: two concurrent transactions on one bus produce a collision, not a
race that locking can resolve. The worker therefore owns its port exclusively
and runs exactly one transaction at a time. Workers share no state, so N ports
run as N independent workers.

A single poll cycle:

```
PollScheduler selects a due poll group
  -> PollGroupBuilder has pre-merged its tags into contiguous register reads
  -> ModbusRtuClient builds the PDU; RtuFramer prepends slave id, appends CRC
  -> ISerialTransport writes, then awaits a response under timeout
  -> CRC verified, exception code checked
  -> registers decoded per TagDefinition: word order, bit index, scale, offset
  -> TagCache updated with value, quality and timestamp
  -> change events published to:
       TrendBuffer    in-memory ring, default 60 minutes
       CsvHistorian   append
       UI             coalesced, flushed at 10 Hz
```

`PollGroupBuilder` merges tags sharing a function code into contiguous register
reads, splitting whenever a run would exceed the profile's
`MaxRegistersPerRequest`.

Two behaviours are essential in the field:

- **Inter-frame silence.** RTU requires 3.5 character times of silence between
  frames. The worker enforces this after every transaction. Omitting it
  produces intermittent, unreproducible corruption on busy buses.
- **UI coalescing.** Two hundred tags at 115200 baud will saturate the WPF
  render thread if every change raises an event. Changes are batched and
  flushed at 10 Hz.

The transaction queue is priority-ordered so that Phase 2 writes can preempt
scheduled polls, subject to a cap that prevents a burst of writes from starving
monitoring. Phase 1 enqueues only polls; the ordering exists so Phase 2 does
not require reworking the worker.

## 6. Error handling

Field hardware fails routinely, and no failure may terminate the application.
Every fault becomes observable state; no exception crosses into the UI.

| Fault | Response |
|---|---|
| Response timeout | Retry up to the channel's retry count, default 3, then mark the group's tags `Bad`, increment the counter, continue polling |
| CRC error | Count and retry. Usually cabling or termination noise, and usually recovers |
| Modbus exception response | Mark `Bad`, then apply exponential back-off **to that group alone**, capped. Repeatedly requesting an address the device will never serve is pure bus noise |
| Port disappears, e.g. USB-485 adapter unplugged | Channel enters `Disconnected` and an auto-reconnect loop with backoff begins. This occurs regularly in the field |
| Corrupt profile or workspace JSON | Load fails loudly with the file path; the application still starts |

Tag quality is first-class: `Good`, `Bad`, `Stale`, `Uncertain`. The live grid
greys stale values rather than presenting a confident number that is ten
minutes old. A blank display is safer than a lying one.

`ChannelStats` counts transmissions, receptions, timeouts, CRC errors and
exception responses per channel and per device from the first release. This
costs almost nothing in Phase 1 and is the complete data source for Phase 4.

## 7. Historian and trending

The archive format is CSV. This was chosen deliberately over an embedded
database, accepting a known consequence: CSV supports no fast time-range
queries, so charts cannot be driven from the archive.

The design accommodates this by splitting the two needs:

- **Live trending** reads `TrendBuffer`, an in-memory ring buffer per tag,
  default 60 minutes, configurable. Nothing survives a restart.
- **Archive** is `CsvHistorian`, appending to
  `%AppData%\EsModbus\logs\<workspace>\`, one file per day, in narrow form:
  timestamp, device, tag, value, quality. Narrow form tolerates a tag set that
  changes between sessions, which wide form does not.
- **Export** produces a wide CSV — timestamp plus one column per tag — of the
  current live table on demand, for Excel.

Change-only logging with a configurable deadband, default zero meaning any
change, keeps files small. A heartbeat record is written at a configurable
interval regardless, default 5 minutes, so a reader can distinguish "still
running, nothing changed" from "stopped".

Both are behind `IHistorian`. Substituting SQLite later requires no UI change.

## 8. User interface

A tree on the left: Workspace, Channels, Devices. Tabbed content on the right:

- **Live Values** — grid grouped by device, coloured by tag quality.
- **Trend** — ScottPlot chart backed by `TrendBuffer`.
- **Channel Health** — `ChannelStats` per channel and device.
- **Log** — application and protocol events.

Dialogs: Profile Editor with a tag grid; CSV Import wizard with a
column-mapping step; Channel settings; Application settings.

MVVM via `CommunityToolkit.Mvvm` for observable properties and commands. No
heavier framework.

**Autostart** is a registry `Run` key toggle in settings, together with a
`--workspace <name>` command-line argument. On launch the application restores
the last workspace, connects, and begins polling. This satisfies unattended
operation on an auto-login panel PC. A Windows service was rejected for
Phase 1: it roughly doubles the work and complicates installation and
debugging, for a benefit that matters only if the operator closes the window.

## 9. Profile creation

Four routes, of which Phase 1 delivers the first two:

1. **In-app profile editor** — a tag grid writing versioned JSON. *Phase 1.*
2. **CSV import** — a column-mapping wizard, because vendors ship register maps
   as spreadsheets. *Phase 1.*
3. **Bus and register scanner** — probes slave IDs and sweeps address ranges to
   produce a draft profile. *Phase 4*, as it is diagnostic in nature and can
   disturb live devices.
4. **Shipped profile library** — ready-made profiles for known devices,
   nominally *Phase 4*. These are ordinary JSON files requiring no code, so
   profiles may be contributed at any point after the editor exists; only the
   bundling and discovery mechanism waits for Phase 4.

## 10. Testing

The core is free of both UI and hardware, so it is genuinely unit-testable.

- **Protocol** — table-driven encode and decode against known-good frames:
  every supported function code, exception responses, CRC vectors, and the
  word-order and scaling permutations.
- **`FakeSerialTransport`** — replays scripted byte sequences including
  timeouts, truncated frames and corrupt CRC. This is how §6 error handling is
  verified without touching hardware.
- **`PollScheduler`** — driven by a virtual clock, so no test waits in real
  time.
- **`PollGroupBuilder`** — contiguity merging and `MaxRegistersPerRequest`
  splitting.
- **CSV import** — fixture files, including a deliberately malformed one.
- **Hardware suite** — a virtual COM pair such as com0com, or a real device.
  Run manually and excluded from CI.

## 11. Later phases, as direction only

**P2 Control.** Manual writes with four guardrails: per-tag write policy from
the profile, enforcing `Access`, `Min`, `Max` and `EnumMap` before a write
reaches the wire; a confirmation dialog showing device, tag, old value and new
value; a role lock across view, operate and engineer, password-gated; and an
append-only audit log recording who, when, which device and tag, old value, new
value and result. The priority transaction queue from §5 carries these writes.

**P3 Automation.** Three mechanisms, no scripting host. A rule engine
evaluating declarative conditions against `TagCache` and acting by writing,
alarming or logging. A sequence runner executing ordered write, wait, read,
assert and branch steps to produce a pass/fail commissioning report. A
scheduler triggering read sets or sequences by interval or time of day.

**P4 Diagnosis.** Surfacing the `ChannelStats` already collected as bus health
views; the slave and register scanner from §9; a shipped profile library; and
exportable reports.

## 12. Explicitly out of scope

- Modbus TCP and RTU-over-TCP. The transport seam permits adding them; nothing
  in Phase 1 anticipates them further.
- Embedded scripting for automation.
- Any non-Windows target.
- Sharing code with, or migrating anything from, `esmodpoll`.
