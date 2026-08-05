# esmodbus — Design: Phase 2, Control

Date: 2026-08-05
Status: approved for planning
Depends on: Phase 1 (merged, `main` at 31e3c46, 207 tests)

## 1. Purpose

Phase 2 lets a technician change a value on a live Modbus RTU device, guarded
so a mistake cannot reach the wire, verified so a silent clamp cannot go
unnoticed, and recorded so the change can be accounted for afterwards.

Phase 1 monitored. Phase 2 acts.

## 2. Scope

In scope: manual writes triggered from the Live Values grid, per-tag write
policy, a confirmation step, mandatory read-back verification, and an
append-only audit trail.

**Out of scope, decided deliberately:**

- **No role lock.** The Phase 1 spec proposed password-gated view / operate /
  engineer roles. Dropped: a password stored locally in a desktop application
  is weak protection, and it would record a role rather than a person. Anyone
  at the machine can write, and every write is recorded against the logged-in
  Windows account. The audit trail is the control, not a gate.
- **No batch or scripted writes.** Those belong to Phase 3's sequence runner.
- **No write replay after a lost connection.** See §6.

## 3. What Phase 1 left ready

Three seams exist for this work and are used as intended:

| Seam | Phase 1 state | Phase 2 use |
|---|---|---|
| `TagAccess`, `Min`, `Max`, `EnumMap` | Persisted on every tag, round-tripped, deliberately unenforced | Become the write policy's rule inputs |
| `ChannelWorker.RunOnce` | Documented as the extension point; no queue, because Phase 1 had one producer and nothing to prioritise | Gains a write queue drained ahead of polling |
| `ModbusRtuClient` | Write function codes present in the enum, no write transactions | Gains `WriteSingleRegister` and `WriteSingleCoil` |

Profiles authored during Phase 1 stay valid — nothing in the tag model changes.

## 4. Architecture

### 4.1 Validation moves to Core first

The first task of Phase 2 moves `ProfileEditorViewModel.Validate` and
`WorkspaceEditorViewModel.Validate` into `EsModbus.Core.Validation` as
`ProfileValidator` and `WorkspaceValidator`, behaviour unchanged, with tests.

This is not tidying. Those methods held five of the fourteen findings in
Phase 1's final review, they are pure WPF-free C#, and they have no automated
coverage today because `EsModbus.App` has no test project. Write policy — the
guardrail between an operator and a live device — must not land in an untested
place. Moving first means the enforcement code arrives somewhere that already
has coverage.

### 4.2 Component layout

```
EsModbus.Core/
  Validation/
    ProfileValidator.cs      moved from the WPF view model, unchanged behaviour
    WorkspaceValidator.cs    moved likewise
    WritePolicy.cs           new — Access, Min, Max, EnumMap; one rule set
  Protocol/
    ModbusRtuClient.cs       + WriteSingleRegister (FC 06), WriteSingleCoil (FC 05)
  Engine/
    WriteRequest.cs          new — device id, tag, value, correlation id
    ChannelWorker.cs         + a capped write queue drained before TakeDue()
  Audit/
    IAuditLog.cs             new — the seam
    CsvAuditLog.cs           new — own daily file, never mixed with readings
```

### 4.3 One policy, two callers

`WritePolicy` is called twice per write: once by the view model, to reject
early and explain why, and once by `ChannelWorker`, immediately before the
frame is built.

The duplication is the design. Phase 1's final review found that nearly every
serious defect was a check present on one side of a component boundary and
absent on the other — the App layer accepting what Core would silently not
honour. Two callers sharing one implementation cannot drift. Two
implementations will.

## 5. The write path

```
operator edits a value in the Live Values grid
  -> WritePolicy.Check(tag, value)          UI side; reject early, show the reason
  -> confirmation dialog: device, tag, old value -> new value
  -> EngineHost.Write(...) enqueues a WriteRequest on that channel's worker
  -> ChannelWorker.RunOnce drains the write queue BEFORE TakeDue()
       -> WritePolicy.Check(tag, value)     engine side; the last gate
       -> ModbusRtuClient.WriteSingleRegister / WriteSingleCoil
       -> read the tag back as a separate transaction
       -> CsvAuditLog.Record(sent, readBack, result)
       -> TagCache.Update with the READ-BACK value, not the sent value
```

Three properties this path must hold:

**The write queue is capped.** The worker drains at most `MaxWritesPerTick`
writes per tick, default **4**, then polls. Without the cap an operator holding a key down
stops the bus reading anything, which is the failure the Phase 1 spec's
"bounded, so a burst of writes cannot starve monitoring" clause anticipated.

**Read-back is a separate transaction and gets its own inter-frame gap.**
Phase 1's final review found the 3.5-character silence was skipped on failure
paths and moved `sleep(interFrameDelay)` into a `finally`. Both the write and
its read-back go through that same guarantee. The write path must not
reintroduce the gap it was just fixed for.

**The cache is updated from the read-back, not the sent value.** Showing the
operator what they typed rather than what the device holds would hide the
exact case read-back exists to catch.

## 6. Error handling

Phase 1's rule holds: faults become observable state; nothing throws into the UI.

| Fault | Response |
|---|---|
| Policy rejects | Never reaches the wire. Dialog shows the reason. Logged `Rejected` |
| Modbus exception response | Logged `Failed` with the exception code. **Not retried** — the slave rejected the request itself, so repeating it is bus noise |
| Timeout or CRC error | Retried per the channel's existing `RetryCount`, then `Failed` |
| Port lost mid-write | The existing port-loss path runs. Logged `Failed`. The write is **not** replayed on reconnect |
| Read-back fails | Logged `Written` with an empty read-back column and a reason. **Not** logged as a failure. The tag's cache entry is marked `Uncertain` — the write went out, but what the device now holds is unknown, which is exactly what that quality level exists for |

Two of these are deliberate and worth stating explicitly.

**No replay after a lost connection.** Silently re-sending a setpoint minutes
later, to a device whose situation may have changed, is more dangerous than
not writing at all. The operator sees `Failed` and decides.

**A write that succeeded but could not be confirmed is not a failed write.**
Recording it as one would mislead whoever reads the log later. The distinction
is carried in the data rather than collapsed.

## 7. The audit trail

`%AppData%\EsModbus\audit\<yyyyMMdd>.csv`, one file per day, mirroring the
historian's shape but never mixed with readings — a technician handing over
proof of what was changed should not be handing over a million rows of
telemetry.

One row per attempt:

```
timestamp,user,device,tag,oldValue,sentValue,readBackValue,result,reason
```

- `user` is `Environment.UserName`. Free, and it makes the record mean
  something without a password to manage.
- `result` is `Written`, `Rejected` or `Failed`.
- **Rejected writes are logged.** An operator repeatedly pushing a value past
  its limit is precisely what an audit trail should reveal.
- `readBackValue` differing from `sentValue` is the interesting row: the device
  accepted the frame and then clamped the value. That pair is the reason
  read-back is unconditional.

The file is append-only in use. `CsvAuditLog` sits behind `IAuditLog` so the
storage can change later without touching the engine, exactly as `IHistorian`
does in Phase 1.

## 8. Testing

`WritePolicy` is pure and gets table-driven coverage: every `TagAccess` value,
boundaries at exactly `Min` and `Max` (not merely inside them), `EnumMap`
membership and non-membership, and a tag with no limits set.

The write path is testable end to end with `FakeSerialTransport`: enqueue a
write, run `RunOnce`, assert the frame on the wire, script the response,
script the read-back, assert the resulting audit row and cache value.

The queue cap gets a test that enqueues more writes than the cap and asserts
polling still occurs in the same tick — the property, not the mechanism.

The moved validators bring their existing behaviour into the Core suite, which
is the point of moving them. Their tests are written against current behaviour
before `WritePolicy` is added, so the move is provably behaviour-preserving.

## 9. Acceptance

Phase 2 is complete when:

1. `dotnet test` passes with no hardware attached, including write-path tests.
2. A technician can change a writable tag from the grid, see the confirmation,
   and watch the value update from the device's own read-back.
3. A value outside `Min`/`Max`, or on a `ReadOnly` tag, is refused with a
   reason and never reaches the wire.
4. A device that clamps a written value produces an audit row where
   `sentValue` and `readBackValue` differ.
5. Writes do not starve polling: with a burst of queued writes, monitoring
   continues in the same tick.
6. `audit/<date>.csv` accounts for every attempt, including rejections.

## 10. Out of scope, restated

- Role lock and password gating (dropped, see §2)
- Batch, scheduled or scripted writes (Phase 3)
- Write replay after reconnect (see §6)
- Modbus TCP (unchanged from Phase 1)
