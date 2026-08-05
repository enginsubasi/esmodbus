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
| `ModbusRtuClient` | Write function codes present in the enum, no write transactions | Gains `WriteSingleCoil`, `WriteSingleRegister` and `WriteMultipleRegisters` |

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
    ModbusRtuClient.cs       + WriteSingleCoil (FC 05), WriteSingleRegister (FC 06),
                               WriteMultipleRegisters (FC 16)
  Values/
    TagValueEncoder.cs       new — the inverse of TagValueDecoder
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
  -> confirmation dialog: device, tag, old value -> new value, plus the raw
     register value that will actually be sent. Shown on EVERY write; there is
     no "do not ask again" — a write to a live device always costs one
     deliberate second action
  -> EngineHost.Write(...) enqueues a WriteRequest on that channel's worker
  -> ChannelWorker.RunOnce drains the write queue BEFORE TakeDue()
       -> WritePolicy.Check(tag, value)     engine side; the last gate
       -> TagValueEncoder picks the function code and encodes the value (see 5.1)
       -> ModbusRtuClient writes via FC 05, FC 06 or FC 16
       -> read the tag back as a separate transaction, unless WriteOnly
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

### 5.1 Which function code, and how the value is encoded

`TagValueEncoder` is the inverse of Phase 1's `TagValueDecoder` and picks the
function code from the tag:

| Tag shape | Function code |
|---|---|
| Coil or discrete, `Bool` | FC 05, `WriteSingleCoil` |
| One register (`Int16`, `UInt16`) | FC 06, `WriteSingleRegister` |
| Two registers (`Int32`, `UInt32`, `Float32`) | FC 16, `WriteMultipleRegisters` |

FC 16 is used **only** where a tag genuinely spans two registers. Some older
devices implement FC 06 but not FC 16, so single-register writes must not be
gratuitously widened.

Encoding reverses the decode chain: apply `(value − Offset) ÷ Scale`, then
**round to nearest** to reach an integer register value, then apply `WordOrder`
for 32-bit types. The confirmation dialog shows the **raw value that will
actually be sent** alongside the engineering value, so an operator entering
23.75 at `Scale = 0.1` sees that 238 goes out, not 237.5. Rounding is never
silent.

`String` tags are not writable in Phase 2. Nothing rejects them at the profile
level — they simply are not offered for editing in the grid.

### 5.2 Bit writes are read-modify-write

A tag with `BitIndex` addresses one bit of a packed register, so writing it
means reading that register, flipping the bit, and writing the whole register
back.

This is safe from interference by another master: Modbus RTU is single-master
and this application is the master, so nothing else initiates traffic on the
bus between the read and the write. `ChannelWorker` performs the pair as an
uninterrupted sequence on its own thread with no poll interleaved, so no
transaction from this application can land between them either.

The residual hazard is the **device itself** changing another bit of that
register in the window — a status flag it sets on its own. That write would be
lost. The window is one transaction wide and the risk is accepted; a technician
toggling a control bit is not usually racing a device's own status updates.
The audit row records the whole register value before and after, so a clobbered
bit is at least visible after the fact.

## 6. Error handling

Phase 1's rule holds: faults become observable state; nothing throws into the UI.

| Fault | Response |
|---|---|
| Policy rejects | Never reaches the wire. Dialog shows the reason. Logged `Rejected` |
| Modbus exception response | Logged `Failed` with the exception code. **Not retried** — the slave rejected the request itself, so repeating it is bus noise |
| Timeout or CRC error | Retried per the channel's existing `RetryCount`, then `Failed` |
| Port lost mid-write | The existing port-loss path runs. Logged `Failed`. The write is **not** replayed on reconnect |
| Read-back fails | Logged `Written` with an empty read-back column and a reason. **Not** logged as a failure. The tag's cache entry is marked `Uncertain` — the write went out, but what the device now holds is unknown, which is exactly what that quality level exists for |
| Tag is `WriteOnly` | Read-back is **skipped**, not attempted. Same outcome as a failed read-back: logged `Written`, empty read-back column, reason `"WriteOnly tag, not verifiable"`, cache marked `Uncertain`. A `WriteOnly` tag cannot be verified by definition, and pretending otherwise would be worse than saying so |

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

**Audit files are never deleted.** No retention setting, no rotation beyond the
daily file boundary. Writes are rare, so the files stay small, and an audit
trail that removes its own evidence is worth less as proof than one that does
not.

For a `BitIndex` tag, `oldValue` and `readBackValue` record the **whole
register**, not just the selected bit, so a bit clobbered by the
read-modify-write in §5.2 is visible afterwards.

## 8. Testing

`WritePolicy` and `TagValueEncoder` are pure and get table-driven coverage.
Policy: every `TagAccess` value,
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
