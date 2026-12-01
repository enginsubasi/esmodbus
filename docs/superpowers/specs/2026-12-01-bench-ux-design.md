# esmodbus — Design: Bench usability

Date: 2026-12-01
Status: draft, awaiting approval for planning
Depends on: Phase 2 write path (`WritePolicy`, `ChannelWorker` write queue,
read-back, `CsvAuditLog`), `WorkspaceStore`, `MainViewModel`

## 1. Purpose

The application was first used for real on 2026-12-01, driving two ESMOD
esmodR0001 boards on one RS-485 bus at a bench (`esmodR0001-bench` workspace,
COM14, 19200 8E1, slaves 1 and 3). Everything worked, and four things made the
work slower than it should be. This design removes them.

The user is the developer testing boards on a bench, not a field technician.
That changes one deliberate Phase 2 decision (§3) and nothing else about the
safety model.

## 2. What went wrong on the bench

1. **Switching a digital output took four actions.** Double-click the Value
   cell, type `1`, press Enter, press Write in the confirmation dialog. For an
   output that is toggled dozens of times in a test session this is the main
   friction.
2. **Every configuration write reported "sent but not confirmed".** Fifteen of
   fifteen writes to registers the device persists to flash
   (`analogFullScale1..4`, `slaveAddress`) timed out on read-back; four of four
   writes to registers it does not persist (coil DO1, holding `digitalOutputs`)
   were confirmed. The device programs flash on the first quiet bus after
   answering, stalls for tens of milliseconds, and drops the read-back request
   that arrives during the stall (its `frameErrors` counter rose by exactly one
   per persisted write). The value was always written correctly; the next poll
   read it back fine. The read-back is attempted once and never retried.
3. **Changing a slave address took three separate procedures.** Write the
   address register, edit the workspace's Slave id in the Workspaces window,
   then Stop, Open and Start in the main window. The read-back after the write
   is sent to the old address and therefore always fails.
4. **Saving a workspace does not affect the running engine.** The editor
   writes the file; the main window keeps polling the old configuration until
   the user reopens it by hand.
5. **The Live Values grid is one flat list.** Two devices with a 52-tag profile
   give 104 rows. Selecting a device in the tree does not narrow the grid, and
   there is no way to search.

## 3. Decisions

### 3.1 Bool tags get a one-click toggle, with no confirmation dialog

Decided by the user on 2026-12-01, reversing Phase 2 §5 ("shown on EVERY write;
there is no 'do not ask again'") **for Bool tags only**.

- A tag whose `DataType` is `Bool` and which is writable (`IsWritable`) shows a
  toggle button in its Value cell, labelled `ON` / `OFF`.
- A click writes the opposite of the **displayed** value — the device's last
  read value, never a value the operator typed. Two clicks before the first
  write lands therefore queue the same target twice, which is harmless because
  FC 05 and FC 06 are idempotent.
- No confirmation dialog. `EngineHost.CheckWrite` still runs first and a
  refusal still goes to the status bar and the log, exactly as today. The
  engine-side `WritePolicy` check, read-back, audit row and `WriteCompleted`
  report are unchanged.
- The button is disabled while the tag's quality is `Bad` or its value is
  unknown (`—`), because "the opposite of unknown" has no meaning.
- The button shows the device's value, updated from read-back and polling. A
  device that refuses or clamps the write leaves the button where the device
  is, not where the operator clicked.
- A Bool tag's Value cell no longer enters text-edit mode.
- A read-only Bool tag (a discrete input, a status bit) shows a filled or empty
  dot plus `1` / `0`, read-only.
- Every non-Bool write keeps the confirmation dialog unchanged. The reason for
  the split: toggling an output is harmless and undone by the next click; a
  mistyped full-scale value or slave address is persisted by the device and
  can drop it off the bus.

**Why not a global "confirm writes" setting:** a typo in a numeric field would
go straight to the device. **Why not a per-tag "persistent" flag in the
profile:** it adds a profile field for a distinction the data type already
makes well enough on the bench.

### 3.2 Read-back is retried, and the protocol gap is honoured

- The read-back after a write is retried on timeout, CRC error and framing
  error up to the channel's `RetryCount`, with `InterFrameDelay` before each
  attempt — the same rule the write itself already follows. An exception
  response to the read-back is not retried, consistent with the engine-wide
  policy.
- Each failed attempt is counted in `ChannelStats` like any other fault. Channel
  Health will therefore show one timeout per persisted write; that is the
  truth about the bus and is not hidden.
- `ChannelWorker` today sends the read-back immediately after the write
  response, and the write immediately after the read of a read-modify-write,
  without the 3.5-character silence Modbus_over_serial_line_V1_02 requires
  between frames. It works on the bench only because the USB adapter's latency
  exceeds 2 ms. Insert `InterFrameDelay` at both points.
- Only when every read-back attempt fails is the write reported "sent but not
  confirmed", unchanged from today.

**Why not fix it in the device:** the flash stall is inherent to a
single-bank part; deferring the save only moves the window in which a frame is
lost. Devices that persist a setting on write are common in the field, so the
master-side retry helps far beyond ESMOD.

### 3.3 A tag can be marked as the device's slave address

- `TagDefinition` gains an optional `Role`, an enum serialised as a string.
  Values: `None` (default, and what every existing profile means by omission)
  and `SlaveAddress`. Profile `SchemaVersion` stays `1`: the field is additive
  and optional, as `Discovery` was.
- `ProfileValidator` rejects a profile with more than one `SlaveAddress` tag,
  and a `SlaveAddress` tag that is not a writable unsigned integer register
  tag.
- **Before the write**, a check in Core rejects a target address that is
  outside 1..247 or already used by another device on the same channel. It is
  called from both `EngineHost.CheckWrite` and the engine-side gate, matching
  the "one implementation, two callers" rule of the write path.
- **The confirmation dialog** for such a tag says what will happen, for
  example: "Board 2 will move from address 3 to 4. The workspace will be
  updated to follow it."
- **On the worker**, a write to a `SlaveAddress` tag skips the read-back,
  because the device has already left the address the read-back would be sent
  to. A write that was acknowledged is audited `Written` with the reason
  "slave address changed; confirmed by the next poll at the new address", and
  `WriteCompleted` reports it with that reason.
- **On the App side**, on that `WriteCompleted` the main window:
  1. updates the device's `SlaveId` in the current workspace and saves it
     through `WorkspaceStore`,
  2. reloads the workspace as in §3.4,
  3. reports in the status bar whether the device answers at the new address
     after its first poll ("Board 2 now answers at address 4" or "Board 2 does
     not answer at address 4 — use Find Devices").
- **If the write itself fails** (no acknowledgement after all retries), the
  workspace is not changed. The message says the device may or may not have
  moved and points to Find Devices, because a lost acknowledgement looks the
  same as a write that never arrived.

Changing baud rate or parity this way is **not** in scope: it affects every
device on the channel and the channel's own serial settings.

### 3.4 Saving the running workspace reloads it

- When the Workspaces window closes and it saved the workspace that is
  currently open in the main window, the main window reloads it: `Stop`,
  `OpenWorkspace`, and `Start` again if it was running before. The status bar
  says "Reloaded '<name>'."
- No prompt: on the bench a save is always meant to take effect.
- Saving a different workspace changes nothing in the main window, as today.
- The same reload routine is used by §3.3.

### 3.5 The Live Values grid follows the tree and can be searched

- Selecting a channel in the tree shows that channel's devices' tags. Selecting
  a device shows only that device's tags. Nothing selected shows everything.
- A search box above the grid narrows rows to tags whose name contains the
  text, `OrdinalIgnoreCase` per the repository's name-comparison rule.
- Both filters combine. Filtering is a view over the existing `Tags`
  collection; rows are never rebuilt and polling updates are unaffected.
- No grouping: WPF grouping disables row virtualisation, and the filter makes
  it unnecessary at this size.

## 4. Non-goals

- Enum display (`baudRate` showing `19200` rather than `1`), port descriptions
  in the Device Finder, adding finder results to a workspace. Noted on
  2026-12-01, not chosen for this round.
- Any change to the esmod firmware.
- A product-specific screen. Everything here is driven by profile data
  (`DataType`, `Access`, `Role`) and works for any device.
- Removing the confirmation dialog for anything other than Bool tags.

## 5. Constraints

- `EsModbus.Core` stays free of WPF; the UI keeps no protocol knowledge. The
  address-change rule (§3.3), the read-back retry (§3.2) and the address
  collision check live in Core and are tested there with `FakeSerialTransport`.
- The App has no test project. Each App-side item is verified by driving the
  running application with UI Automation, per the repository's CLAUDE.md. A
  bench with two esmodR0001 boards on COM14 is available for a final check.
- Repository CLAUDE.md is updated where this design changes a stated rule:
  the "shown on every write" confirmation (§3.1) and the read-back retry
  (§3.2).

## 6. Left to the builder

- The visual design of the toggle and the indicator, within the DataGrid
  template-column pattern already used for the Value column.
- How the Workspaces window tells the main window which workspace it saved.
- How the status bar learns that the moved device answered (polling quality,
  a one-shot subscription, or similar), and how long it waits before saying it
  did not.
- Test names and the split of Core tests across existing test classes.
