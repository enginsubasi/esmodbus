# esmodbus Device Finder â€” Review Fixes

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [x]`) syntax for tracking.

**Goal:** Close three findings from the review of the device finder implementation
(`a63c5e3..b6a39a0`). One is a behavioural defect; two are latent traps that cost
nothing to fix now and are expensive to find later.

**Spec:** `docs/superpowers/specs/2026-08-13-esmodbus-device-finder-design.md`
**Implementation plan:** `docs/superpowers/plans/2026-08-13-esmodbus-device-finder.md`

**Baseline:** `dotnet test` passes 416 tests at `b6a39a0`. It must still pass, with
the new tests added, when this plan is done.

## Global Constraints

The Global Constraints section of the device finder implementation plan applies
here unchanged. The two that matter most for this work:

- Test-driven throughout: failing test first, confirm it fails for the *right*
  reason, implement, confirm it passes.
- `dotnet build` stays at zero warnings.

## The common theme

All three findings survived a 416-test suite for the same reason: **the test
doubles cannot reach the paths involved.** `FakeModbusBus` answers only its own
address, returns every byte in a single `Read`, and produces no unsolicited
traffic; `DeviceFinderTests.Narrow()` disables passive listening.

Fixing the production code without extending the doubles leaves all three
regressions free to come back. Each task below therefore extends the double
first.

---

## Task 1 â€” `StopOnFirstHit` stops on something that is not a hit

**Severity:** the one real defect. Off by default, wrong when switched on.

### The defect

`src/EsModbus.Core/Discovery/DeviceFinder.cs:262`

```csharp
if (options.StopOnFirstHit && candidates.Count > 0)
{
    return;
}
```

The condition asks whether anything has been recorded, not whether *this probe*
hit. It misfires two ways:

- **Passive listening.** The same `candidates` dictionary is filled by
  `ListenPassively` (line 73) and then passed to `SweepActively` (line 88). When
  the passive stage heard anything, the dictionary is non-empty before the sweep
  starts, so the sweep returns after exactly one probe â€” hit or miss.
  `PassiveListenFirst` defaults to **true**, so this is the normal configuration.
- **Foreign addresses.** A `ForeignAddress` observation is recorded at line 247
  and counts toward `candidates.Count`, even though `ProbeStrategy.IsHit`
  (`ProbeStrategy.cs:40`) deliberately excludes that kind. The sweep stops
  because another master was overheard, while the address actually being probed
  never answered.

### Intended semantics, so it is not guessed

**The sweep stops only when the address currently being probed answers.** A
passive observation and a foreign-address observation never trigger the stop.
Both are recorded and reported as before; neither is "the device you asked me to
find".

### Steps

- [x] Extend `FakeModbusBus` so the paths are reachable. Either mechanism is
      enough for the passive case; the foreign-address case needs the second:
      - a way to enqueue unsolicited bytes onto a transport, so
        `PassiveListener.Listen` has something to parse
      - a `FakeSlave` option that answers with an address other than its own
- [x] Failing test: with `PassiveListenFirst = true`, `StopOnFirstHit = true` and
      passive traffic present, a device at a later address is still found. Confirm
      it fails because the sweep stopped after one probe, not for some other reason.
- [x] Failing test: a foreign-address observation does not end the sweep.
- [x] Fix `DeviceFinder.cs:262` to test the current probe's `IsHit`, not the size
      of the dictionary.
- [x] Keep `StopOnFirstHitEndsTheSweepWhenAskedTo` passing unchanged.

---

## Task 2 â€” `Narrow()` silently substitutes defaults

**Severity:** latent. No current caller is affected.

### The problem

`src/EsModbus.Core/Discovery/DeviceFinder.cs:121-128`

`Narrow` builds a fresh `FinderOptions` carrying only `PortName`, `BaudRates`,
`Formats`, `FirstAddress` and `LastAddress`. Everything else â€”
`MinProbeTimeoutMs`, `ProbeTimeoutMarginMs`, `PassiveListenMs`,
`ConfirmRepetitions`, `ConfirmTimeoutMs`, `StopOnFirstHit`, `ProfileId` â€” silently
reverts to its default.

Harmless today, because the result feeds only `FinderOrdering.LineSettings`, which
reads `BaudRates` and `Formats`. It is a trap for the next change: anything that
later passes the narrowed options somewhere that reads a timeout gets a default
instead of the user's value, with no warning and no failing test.

### Steps

- [x] Change `Narrow` to return the two axes it actually narrows rather than a
      whole options object:
      `private static (List<int> BaudRates, List<CharacterFormat> Formats) Narrow(...)`
- [x] Change `FinderOrdering.LineSettings` to take those two lists instead of
      `FinderOptions`. Update `FinderOrderingTests` accordingly.
- [x] Keep the intersection rule and its reason intact: a profile hint narrows the
      user's selection and never widens it, and an intersection that empties an
      axis falls back to the user's selection rather than scanning nothing.
- [x] `AProfileNarrowsTheSweptLineSettings` must still pass.

---

## Task 3 â€” `ReadUpTo` has no overall deadline

**Severity:** latent. Bounded in practice, unbounded on paper.

### The problem

`src/EsModbus.Core/Discovery/ProbeStrategy.cs:198`

Every `transport.Read` inside the loop is given the full `timeout`. The
`ISerialTransport` contract allows each call to consume all of it ("fewer than
requested when `timeout` elapses first"), so one probe's worst case is
*number of read calls Ã— timeout*, not one timeout.

A line that goes quiet returns 0 and breaks the loop, which is why this is not
visible in normal operation. A line trickling bytes at just under the timeout
interval is the bad case: a body of up to 251 bytes can stretch a single probe
into seconds, and a scan that appears to hang is exactly what a technician cannot
diagnose.

`FakeModbusBus.Read` returns everything pending in one call, so no existing test
can observe this.

### Steps

- [x] Add a transport mode to the test double that returns **one byte per `Read`
      call**, so the loop's call count is observable.
- [x] Failing test: with that transport, one probe's elapsed time stays within a
      single `timeout`. Confirm it fails against the current implementation.
- [x] Compute a deadline once at the start of `Probe` and pass the remaining time
      to each `Read`; stop when it is exhausted. `ReadUpTo` needs the `IClock` that
      `Probe` already receives.
- [x] Check the existing `SteppingClock` advances suitably for this assertion, and
      adjust the test's clock rather than adding real waiting. No test in this
      solution waits in real time.

---

## Out of scope

Two smaller observations from the review, deliberately not fixed here. Raise them
if they ever bite:

- `FinderProgress` totals (`DeviceFinder.cs:62`) exclude stage-3 probes, so the
  bar sits below 100% until it is forced at the end. Cosmetic.
- `PortLease.Dispose` guards re-entry with a plain `bool`. Correct for the
  single-threaded use it has; not safe if it ever gains a concurrent caller.

## Done when

- [x] `dotnet test` passes, with more tests than the 416 at baseline
- [x] `dotnet build` reports zero warnings
- [x] Each new test has been seen to fail against the unfixed code, for the reason
      the finding describes
