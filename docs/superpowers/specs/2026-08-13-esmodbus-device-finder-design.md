# esmodbus — Design: Device Finder

Date: 2026-08-13
Status: draft, awaiting approval for planning
Depends on: Phase 1 and Phase 2 seams (`ISerialTransport`, `RtuFramer`,
`ModbusRtuClient`, `SerialSettings`, `DeviceProfile`)

## 1. Purpose

A Modbus RTU slave is reachable only when the master already knows three things:
the baud rate, the character format and the slave address. Get any one wrong and
the device is silent, and silence looks identical to a dead device, a cut cable
and a wrong address.

The Device Finder removes that dependency. It sweeps the combinations, listens
for anything that answers, and reports what it found and at which settings.

Two situations need it, and they are the same problem:

- **Commissioning.** A device arrives from a supplier at unknown settings, or a
  panel is inherited with no documentation.
- **Recovery.** Someone changed a device's address or baud rate and did not
  write it down. Without a finder, the only remaining route is a programmer and
  physical access to the board.

## 2. Scope

In scope: discovery of Modbus RTU slaves on one serial port, across a
configurable set of baud rates, character formats and slave addresses;
identification of what was found; a result set the user can act on.

**Out of scope, decided deliberately:**

- **The finder never writes.** No function code that modifies device state may
  be issued, including broadcast writes. See §11.
- **No ASCII mode and no Modbus TCP.** RTU only, matching the rest of the
  application.
- **No automatic reconfiguration.** The finder reports; the user decides what to
  do with the result. Adding "and now set it to address 5" would make a
  diagnostic tool into a destructive one.
- **No simultaneous multi-port scanning.** One port at a time. Scanning two
  ports at once is possible later; nothing in this design forbids it, but the
  first version does not do it.

## 3. Why a generic finder, with product profiles on top

The detection mechanism is protocol-level and carries no product knowledge: send
a well-formed request, see whether something answers. Only two things are
product-specific, and both are refinements layered on the generic engine:

| | Generic | With a product profile |
|---|---|---|
| Line settings tried | Every configured combination | Only those the product supports |
| Ordering | General field defaults first | The product's factory defaults first |
| Result | "A device answered" | "An esmodR0001, firmware 0.1" |

The generic path must be the base, and not only because the application is a
general-purpose tool. A product-restricted finder reports *nothing found* when
the address it was told to expect is occupied by a third-party device — which is
very often the actual answer to the user's problem. The generic finder reports
"something is here, and it is not what you were looking for", which is the
sentence the user needs.

Product profiles are therefore data, not code. They extend the existing
`DeviceProfile` concept rather than introducing a parallel one, so adding a
second ESMOD model later requires no change to the finder.

## 4. The detection principle

`Modbus_over_serial_line_V1_02` §2.4.2 requires a slave to answer even when it
rejects the request: *"In case of error, a reply must be sent to the master."* A
slave stays silent in exactly three cases — the frame is addressed elsewhere,
the frame fails its check (wrong line settings), or the frame is a broadcast.

Two consequences drive the whole design:

**An exception response is a successful detection.** A device that answers
`0x02 Illegal Data Address` has proved its presence, its address and its line
settings just as firmly as one that returns data. The finder must therefore
treat `ModbusExceptionResponseException` as a hit. This inverts the engine's
normal policy, where an exception response is a failure that is never retried;
the finder is the one component that wants it.

**Silence is ambiguous and cannot be narrowed.** It means wrong address *or*
wrong line settings, with no way to tell which. There is also no address that
every device must answer: §2.2 reserves address 0 for broadcast and §2.1 states
that broadcasts are necessarily write commands and are never answered. There is
consequently no "ping everything" shortcut, and the full sweep is unavoidable
whenever passive discovery (§7.1) fails.

## 5. Search space

| Axis | Values | Count |
|---|---|---|
| Baud rate | 1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200 | 8 |
| Character format | 8E1, 8O1, 8N2, 8N1 | 4 |
| Slave address | 1 – 247 | 247 |

Worst case 7 904 probes.

`8E1`, `8O1` and `8N2` are the formats the specification allows: §2.5.1 fixes the
RTU character at 11 bits, requires even parity to be supported, and requires two
stop bits when parity is absent. `8N1` is a 10-bit character and therefore not
conformant, but it is common enough in shipped devices that omitting it would
make the finder fail on real hardware. It is included and marked non-standard in
the result.

Addresses 248–255 are reserved by §2.2 and are never probed.

Every axis is user-configurable, and narrowing any of them is the main lever on
scan duration. A product profile narrows them automatically: an esmodR0001
supports five baud rates and three parities, so its space is 15 line settings and
3 705 probes — less than half the generic worst case.

## 6. Probe design

### 6.1 Function code

The primary probe is **`0x03` Read Holding Registers, start address 0, quantity
1**.

The choice is about robustness, not elegance. Since any well-formed request to a
present slave produces either data or an exception, every read function code
works in principle. `0x03` is chosen because it is the most widely implemented
function in Modbus, so a silent port is far more likely to mean *nothing is
there* than *something is there but does not handle this code*. Devices that
violate the specification by ignoring unsupported function codes are common, and
that failure mode is what the choice defends against.

Start address 0 with quantity 1 is the shortest possible read. Whether register 0
exists on the target is irrelevant: if it does not, the device answers exception
`0x02`, which is a hit.

Example probe frames, CRC included:

```text
address 1     01 03 00 00 00 01 84 0A
address 12    0C 03 00 00 00 01 85 17
address 247   F7 03 00 00 00 01 90 9C
```

### 6.2 Rejected alternatives

| Candidate | Why not the primary probe |
|---|---|
| `0x04` Read Input Registers | Same shape, slightly less universally implemented |
| `0x08`/`0x00` Return Query Data | Semantically the cleanest presence test, but `0x08` is optional and frequently absent |
| `0x11` Report Server ID | Shortest request at 4 bytes (`01 11 C0 2C`), but often unsupported; used in the identification stage instead |

`0x01` and `0x02` are poor probes because a device with no bit-addressable data
answers `0x01 Illegal Function` — still a hit, but no better than `0x03` and less
widely present.

### 6.3 Hit criteria

A response counts as a hit only when **both** hold:

1. The CRC validates.
2. `response[0]` equals the address that was probed. §2.3 requires a slave to
   place its own address in the response.

Bytes arriving is not a hit. At the wrong baud rate the receiver produces
garbage, and garbage passing a CRC-16 check is not a practical concern.

## 7. Algorithm

### 7.1 Stage 1 — passive listen

Before transmitting anything, open the port at each candidate line setting and
listen for a fixed window (default 500 ms). If a master is already polling the
bus, its traffic reveals the baud rate, the format and every address in use,
with nothing sent and nothing at risk.

Roughly 16 seconds for the full generic set, and it resolves a large share of
real cases outright. It runs first and by default.

Passive listen needs raw framing rather than `ModbusRtuClient`: buffers are split
on inter-frame silence and each candidate frame is CRC-checked with `ModbusCrc`.
Any frame that validates is recorded, along with its address and direction where
that can be inferred.

### 7.2 Stage 2 — active sweep

```text
for each line setting (ordered, see §7.4):
    configure port, DiscardBuffers()
    for each address in the configured range:
        wait InterFrameDelay()
        send the 0x03 probe
        read until a complete frame or the response timeout
        CRC valid and address matches  -> candidate hit
        CRC valid, different address   -> passive discovery, record separately
        timeout or garbage             -> next address
```

The address loop is inner. Changing a line setting means reconfiguring the port
and resynchronising; changing the address costs one frame.

A CRC-valid frame carrying an address that was not probed is free information —
it means another master is talking or another device is answering. It is recorded
without being probed, folding passive discovery into the active sweep.

### 7.3 Stage 3 — confirm and identify

Every candidate from stage 2 is re-probed with a longer timeout and at least two
repetitions. A candidate that does not answer consistently is reported as
*unconfirmed* rather than dropped, because an intermittent responder is itself a
finding worth showing.

A confirmed hit is then offered to the identification chain, in order:

1. `0x11` Report Server ID. If answered, the payload identifies the device
   directly and no convention is required.
2. Product-profile probes. For ESMOD devices, input registers `0x0020` and
   `0x0021` carry the firmware version. Additional identification registers are
   expected from the firmware side and are read through the profile, not
   hard-coded here.
3. Nothing. The device is reported as unidentified, with its address and line
   settings, which is still the answer the user came for.

Identification failure never downgrades a hit.

### 7.4 Ordering

Ordering matters more than raw throughput, because the median case should finish
in seconds rather than approaching the worst case.

Line settings, most likely first: `19200/8E1` (the specification's default),
`9600/8E1`, `9600/8N1`, `19200/8N1`, then the remaining rates ascending with
`8E1` before `8N1` before `8O1` before `8N2`.

Addresses: 1 first, then 2–10, then 247, then the remainder ascending. A product
profile overrides this with its own factory default address.

An optional *stop on first hit* mode ends the sweep at the first confirmed
device. It is off by default, because a bus with two devices at the same address
is a fault the user needs to see.

## 8. Timing

`SerialSettings.InterFrameDelay()` already implements the t3.5 rule correctly —
derived from the character time at or below 19200 baud, fixed at 1.75 ms above
it, matching §2.5.1.1 — and the finder reuses it rather than reimplementing it.

Response timeout is the dominant cost of the whole scan. The specification's
guidance of one second or more targets production polling; a scanner can be far
more aggressive because stage 3 re-verifies everything:

```text
probeTimeout = max(50 ms, time to receive the longest expected response
                          at this baud rate) + margin
```

Default margin 25 ms. At 100 ms per probe the generic worst case is roughly
14 minutes, and the ESMOD profile roughly 6.5 minutes; ordering means most real
scans end far sooner.

`DiscardBuffers()` is called before every probe. A partial character left over
from a wrong-baud attempt will otherwise corrupt the next frame and produce a
false negative on a setting that would have worked.

## 9. Component layout

```text
EsModbus.Core/
  Discovery/
    DeviceFinder.cs          orchestrates the three stages
    FinderOptions.cs         axes, ranges, timeouts, ordering, stop-on-first-hit
    FinderResult.cs          one discovered device
    FinderProgress.cs        progress and current position, for IProgress<T>
    ProbeStrategy.cs         builds the probe, decides hit or miss
    PassiveListener.cs       stage 1, plus the sniffing used inside stage 2
    DeviceIdentifier.cs      stage 3 identification chain
```

Everything lives in `EsModbus.Core` and references no WPF type, in line with the
existing invariant. `EsModbus.App` gains a view model and a window that drive
`DeviceFinder` and display `FinderResult` rows; it holds no protocol knowledge
and no scan policy.

`DeviceFinder` runs on a caller-supplied thread, takes a `CancellationToken` and
reports through `IProgress<FinderProgress>`. A scan that may run for minutes must
be cancellable at any point and must show where it is.

Where cross-thread state needs guarding, use a plain
`private readonly object gate = new();`, never `System.Threading.Lock` — the
solution targets `net8.0` throughout.

## 10. Port ownership

A `ChannelWorker` owns its COM port exclusively and RS-485 is half-duplex, so a
scan and a running channel on the same port are a bus collision, not a race that
locking resolves.

**The finder must acquire the port exclusively.** `EngineHost` gains the ability
to stop the worker on a named port, hand the port to the finder, and restart the
worker when the scan ends or is cancelled. Attempting to scan a port owned by a
running worker without that handover is rejected with a clear message rather than
being attempted and silently corrupting the bus.

The restart must survive an exception or a cancellation inside the scan; the
handover therefore belongs in a `try`/`finally`, and leaving a channel stopped
after a failed scan is a defect.

## 11. Safety rules

These are rules, not preferences. Each exists because violating it damages a live
plant.

- **No write function code is ever issued during discovery.** Not `0x05`, `0x06`,
  `0x0F`, `0x10`, `0x16`, and not a broadcast. The finder is read-only, and the
  UI must say so.
- **No broadcast at all.** Broadcast is write-only by definition (§2.1) and would
  reach every device on the segment. A broadcast-based recovery trick exists —
  setting every slave to a known address — and it is deliberately excluded: it
  repairs one device by reconfiguring the whole panel.
- **Every responder is reported, and the scan does not stop at the first.** Two
  devices answering at one address, or answering at different line settings, is a
  fault the user must be shown.
- **A scan must be cancellable and must leave the bus as it found it.**

## 12. Result model

`FinderResult` carries, per discovered device:

| Field | Notes |
|---|---|
| `SlaveAddress` | 1 – 247 |
| `SerialSettings` | The settings it answered on |
| `NonStandardFormat` | True for `8N1`, so the user can see why a device may be flaky |
| `Confirmed` | False when stage 3 could not reproduce the response |
| `DiscoveryMode` | Active probe or passive observation |
| `ProbeOutcome` | Data returned, or the exception code returned |
| `Identification` | Server ID payload, product id and firmware version, or none |
| `FirstSeen`, `ResponseTime` | For diagnosing a marginal bus |

A result should be directly usable to create a channel and a device entry, so the
user is not asked to retype what the finder just discovered. The exact wiring is
an App-layer concern and out of scope for this document.

## 13. Persistence and configuration

`FinderOptions` defaults are stored in `%AppData%\EsModbus\` as JSON alongside
the existing settings, carrying an integer `SchemaVersion`, following
`JsonStore`'s write-to-temp-and-move contract.

Scan results are session state and are not persisted. A user who wants a record
exports the result list; growing a second historian for scans is not warranted.

Any comparison of profile ids or product names uses
`StringComparer.OrdinalIgnoreCase`, matching the established convention.

## 14. Testability

No test opens a real COM port. `FakeSerialTransport` is extended to script:

- A device that answers only at one baud rate and format, silence elsewhere
- A device that answers with an exception response — must be a hit
- A device that answers on an address other than the one probed
- Garbage bytes at wrong line settings, including bytes that form a
  well-shaped frame with a bad CRC
- A truncated response, and a response arriving just after the timeout
- An intermittent responder, for the unconfirmed path
- A bus with two devices, to prove the sweep does not stop at the first
- Cancellation mid-sweep, asserting the port is released and the channel restarts

The last item is the one most likely to be skipped and most likely to matter.

## 15. UI surface

A single window, launched from the main window, holding: port selection, the
three axes with sensible defaults and a product-profile selector, a start and
cancel button, a progress indicator naming the current line setting and address,
and a result grid.

The window must state plainly that the scan is read-only, and that scanning a
port stops any channel using it for the duration.

## 16. Open questions

- **Identification depends on the firmware.** `0x11` is implemented in the ESMOD
  shared core but not yet enabled in esmodR0001, and no register reports a model
  id. Until one of those lands, identification of an ESMOD device can only report
  the two firmware version registers, which is weak evidence on its own. Track
  this against the esmod repository rather than working around it here.
- **Should the finder offer a narrow re-scan?** Re-probing one address across all
  line settings is the common follow-up when a device is suspected but not found.
  Cheap to add; not required for the first version.
- **Character formats beyond the four listed.** 7-bit formats exist in ASCII mode
  only and are out of scope, but some RTU devices are configured `8E2` or `8O2`.
  Adding them costs two more combinations per baud rate; deferred until a real
  device demands it.
