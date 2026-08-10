# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Language

Chat with the user in **Turkish**. Everything else stays in **English**: code,
identifiers, code comments, commit messages, documentation, specs, plans, test
names, log messages and any string that ships in the product.

The split is deliberate. Conversation is between the user and the assistant;
everything else has an audience that may not read Turkish — future
contributors, reviewers, and the field technicians reading a log line.

```powershell
dotnet build                              # build everything
dotnet test                               # run the whole suite
dotnet test --filter ChannelWorkerTests   # one test class
dotnet run --project src/EsModbus.App     # launch the WPF application
```

No hardware is required for any test. `ISerialTransport` is the seam; every
test replays scripted transport behaviour through `FakeSerialTransport`
instead of opening a real port, so there is no separate hardware-only test
category to invoke deliberately.

`EsModbus.App` has no test project. Its view models and windows are verified
by driving the running application through Windows UI Automation at the end of
each UI task, not by automated tests — a real gap, not an oversight, since the
App layer is thin and WPF-coupled. `EsModbus.Core.Tests` (305 tests as of
Phase 2) is where logic is expected to be tested.

**Drive the real app before calling a UI task done.** Phase 1 shipped nineteen
tasks and 192 passing tests while the application could not start at all. Phase
2's final task found three more defects that way — a queued write that would
replay on reconnect, audit rows stuck in a buffer, and an audit file no one
could read while the app ran — none of which any test in the suite could have
failed for.

## Architecture

`EsModbus.Core` (`net8.0`) holds all logic. `EsModbus.App` (`net8.0-windows`,
WPF) is a thin shell that binds to it. Two invariants:

- **`EsModbus.Core` references no WPF type, and no test opens a real COM port.**
  `ISerialTransport` is the seam; `FakeSerialTransport` in the test project
  replays scripted byte sequences, including timeouts, truncated frames and
  corrupt CRC.
- **The UI holds no protocol knowledge, no scheduling and no error-recovery
  policy.** Logic that belongs in Core must not migrate into a view model.

The layering, bottom up: `ModbusCrc` and `RtuFramer` build and validate frames;
`ModbusRtuClient` runs one transaction with no retries; `ChannelWorker` owns one
COM port on one thread and adds retry, back-off and reconnect; `EngineHost`
owns every worker plus the shared `TagCache`, `CsvHistorian` and `TrendBuffer`.

Where cross-thread state needs a lock — `PollScheduler`, `EngineHost`,
`TagCache`, `TrendBuffer`, `ChannelStats`, `CsvHistorian`, `LogSink` — it is
guarded by a plain `private readonly object gate = new();`, never
`System.Threading.Lock`. That type is a .NET 9 runtime feature; this solution
targets `net8.0` throughout, so it is unavailable.

### Why one thread per port

RS-485 is half-duplex. Two concurrent transactions on one bus are a collision,
not a race that locking could resolve. `ChannelWorker` therefore owns its port
exclusively and runs exactly one transaction at a time. Workers share no state,
so N ports run as N independent workers. Do not introduce concurrency inside a
worker.

### Error handling policy

Field hardware fails constantly and no failure may terminate the application.
Faults become observable state, never exceptions crossing into the UI.

- Timeouts, CRC errors and framing errors are retried up to `RetryCount`.
- An **exception response is never retried**. The slave has rejected the request
  itself; repeating it is pure bus noise. The affected poll group backs off
  exponentially on its own, without slowing the rest of the device.
- An `IOException` means the port vanished, which happens weekly in the field.
  The worker closes it, marks every tag on the channel `Bad`, and reconnects
  with a backoff doubling from one second to thirty.

Tag quality is first-class: `Good`, `Bad`, `Stale`, `Uncertain`. The grid greys
stale values rather than showing a confident number that is ten minutes old.

`PollScheduler` validates its own inputs rather than trusting callers: the
constructor throws if `maxBackoff` is not positive or exceeds one day, and
`Register` throws on a non-positive interval. A misconfigured poll group
(e.g. an interval of `0`) is caught and skipped by `ChannelWorker` when it
builds the schedule, so one bad poll group does not take down the channel.

### Two deliberate constraints

- **Addresses are zero-based PDU offsets** everywhere, including the UI. 40001
  is `0`.
- **`String` tags are not writable.** Nothing rejects them at the profile level;
  they simply are not offered for editing, and `WritePolicy` denies them.

## Writes (Phase 2)

`TagAccess`, `Min`, `Max` and `EnumMap` are now enforced, by `WritePolicy` in
`EsModbus.Core.Validation`. It is called **twice** per write — once by
`MainViewModel` to reject early and explain why, once by `ChannelWorker`
immediately before the frame is built. The duplication is the design: nearly
every serious Phase 1 defect was a check present on one side of a component
boundary and absent on the other. Two callers sharing one implementation cannot
drift; two implementations will. Do not add a second rule set.

`RunOnce` drains a write queue before `PollScheduler.TakeDue()`, capped at
`MaxWritesPerTick` (4), so an operator holding a key down cannot stop the bus
reading anything. Writes are still one-at-a-time on the worker's own thread.

Three rules that look like details and are not:

- **Read-back is mandatory and the cache is updated from it, never from the
  sent value.** A device that accepts a frame and then clamps the value is
  exactly what read-back exists to catch; showing the operator what they typed
  would hide it. A `WriteOnly` tag or a failed read-back yields `Uncertain`,
  not `Good` and not `Bad`.
- **A write that succeeded but could not be confirmed is not a failed write.**
  It is audited `Written` with an empty read-back column and a reason. Collapsing
  the two would mislead whoever reads the log later.
- **No write survives a disconnected channel.** Queued writes are abandoned and
  audited `Failed` the moment the channel is found disconnected. Holding them
  would deliver a setpoint minutes late to a device whose situation may have
  changed — more dangerous than not writing at all. Do not add replay.

Write faults follow the read policy exactly: a timeout, CRC or framing error is
retried up to `RetryCount`, an exception response never is. Retrying is safe
because FC 05, 06 and 16 are idempotent — the same frame twice leaves the same
register value. Each fault increments its own counter; do not collapse them into
one, because Channel Health is what a technician reads to tell a cabling fault
from a device refusing a request.

`ChannelWorker.WriteCompleted` reports every outcome, raised outside all locks
and swallowing subscriber exceptions, under the same contract as `StateChanged`.
`EngineHost` re-exposes it and `MainViewModel` puts it in the status bar and the
log. Without it the operator is told "queued" and never told anything else, and
a write that never landed looks exactly like one that did.

Every attempt — including rejections — is appended to
`%AppData%\EsModbus\audit\<yyyyMMdd>.csv`, flushed per row (writes are rare, and
a record whose purpose is proof must survive the process being killed) and opened
`FileShare.ReadWrite` so a technician can read it while the app runs. Audit files
are never deleted.

### Poll group merging

`PollGroupBuilder` merges a group's tags into the fewest transactions, but only
across touching or overlapping spans. It never bridges a gap: reading unmapped
registers between two islands makes many devices answer with an illegal-address
exception. It also splits at the profile's `MaxRegistersPerRequest`, which is
per profile because many devices choke well below the protocol's limit of 125.

### The CSV historian choice

The archive is CSV, chosen over an embedded database with a known cost: no fast
time-range queries. Trend charts therefore read `TrendBuffer`, an in-memory ring,
not the archive. Both sit behind `IHistorian`, so substituting SQLite later
requires no UI change. Do not add chart features that assume queryable history.

### Name comparison: always `OrdinalIgnoreCase`

Any code that compares profile ids, tag names, or poll-group names for
equality must use `StringComparer.OrdinalIgnoreCase` /
`StringComparison.OrdinalIgnoreCase`, never the default comparer and never
`==`. This is a rule, not a style preference: it was established after two
separate defects shipped from two code paths disagreeing on name equality for
the same names. The profile editor's duplicate-tag check was
`OrdinalIgnoreCase` while its poll-group-exists check was ordinal, so a tag
naming poll group `"Default"` against a group actually named `"default"` was
rejected as nonexistent. Later, the CSV import wizard's own duplicate-name
check was ordinal while the save-time validator it feeds was
`OrdinalIgnoreCase`, so importing `voltage_l1` into a profile already holding
`Voltage_L1` reported a clean "0 duplicates" and then had Save refuse it —
success reported, next step guaranteed to fail. Match this convention in any
new code that compares one of these three kinds of name.

## Persistence

JSON under `%AppData%\EsModbus\`. Every file carries an integer `SchemaVersion`,
currently `1`. Enums serialize as strings. `JsonStore.Write` writes to a sibling
`.tmp` and moves it into place, so a crash mid-write cannot destroy a good file.

A corrupt file must never prevent startup: `ProfileStore.LoadAll` skips it and
records the path in `LastErrors`, and `AppSettingsStore.Load` falls back to
defaults. `ProfileStore.Load` of a named profile does throw, because the caller
asked for that specific one.

## Dependencies

`System.IO.Ports` (pinned to `8.0.0`, not a floating version), `CommunityToolkit.Mvvm`,
`ScottPlot.WPF`, plus xUnit in the test project. Adding another dependency is a
decision to raise, not a detail.

`Directory.Build.props` sets only `LangVersion`, `Nullable` and
`ImplicitUsings` solution-wide. Do not add
`<InvariantGlobalization>true</InvariantGlobalization>` there: it was tried
and reverted because it crashes WPF's culture resolution
(`XmlLanguage.GetSpecificCulture()`) before any window can render, and nothing
in either project needs it — the historian already pins
`CultureInfo.InvariantCulture` explicitly where formatting matters.

## Specs and plans

Design documents live in `docs/superpowers/specs/`, implementation plans in
`docs/superpowers/plans/`. The Phase 1 spec defines phases 2 through 4 as
direction; consult it before extending the engine so seams land where those
phases expect them.
