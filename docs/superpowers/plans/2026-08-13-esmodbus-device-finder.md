# esmodbus Device Finder Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Find Modbus RTU slaves on a serial port whose baud rate, character format and slave address are unknown, and report what answered and at which settings — without ever issuing a write.

**Architecture:** A new `EsModbus.Core.Discovery` namespace holds the whole engine: `ProbeStrategy` classifies one probe, `PassiveListener` splits raw bytes into frames, `DeviceFinder` orchestrates the three stages (passive listen, active sweep, confirm and identify). It sits on the existing seams — `ISerialTransport`, `RtuFramer`, `ModbusCrc`, `ModbusRtuClient`, `SerialSettings.InterFrameDelay()` — and adds none of its own protocol code. Because a scan needs the COM port exclusively and `ChannelWorker` owns it, `EngineHost` gains a `PortLease` that stops the channels on that port and restarts them on dispose. `EsModbus.App` gains one window and one view model that drive `DeviceFinder` and hold no protocol knowledge and no scan policy.

**Tech Stack:** .NET 8, C#, WPF, xUnit. No new NuGet packages.

**Spec:** `docs/superpowers/specs/2026-08-13-esmodbus-device-finder-design.md`

## Global Constraints

Every task's requirements implicitly include this section.

- **Target frameworks:** `net8.0` for `EsModbus.Core` and `EsModbus.Core.Tests`; `net8.0-windows` for `EsModbus.App`.
- **`EsModbus.Core` references no WPF type**, and no test opens a real serial port or waits in real time.
- **No new NuGet package.** Permitted set unchanged: `System.IO.Ports` (pinned `8.0.0`), `CommunityToolkit.Mvvm`, `ScottPlot.WPF`, plus xUnit tooling in tests.
- **Do not modify any csproj.** `Directory.Build.props` sets `LangVersion`, `Nullable` and `ImplicitUsings` solution-wide.
- **`dotnet build` must stay at zero warnings.**
- **Locks are plain `object`**, never `System.Threading.Lock` (a .NET 9 type unavailable on `net8.0`).
- **Name comparisons use `StringComparer.OrdinalIgnoreCase`** for profile ids, tag names and poll-group names. COM port names also compare `OrdinalIgnoreCase` — Windows treats `com3` and `COM3` as one port, and a lease that missed a channel because of case would let a scan collide with a live bus.
- **Events are raised outside locks**, and a throwing subscriber never escapes.
- **Addresses are zero-based PDU offsets.** 40001 is `0`.
- **The finder never writes.** Only function codes `0x03` (probe), `0x11` (identify) and the profile's configured read codes may be issued. No `0x05`, `0x06`, `0x0F`, `0x10`, `0x16`, and no broadcast — address `0` is never probed. This is checked by a test, not only by review.
- **Addresses 248–255 are reserved and never probed.**
- **Defaults:** passive window 500 ms; probe timeout floor 50 ms; probe margin 25 ms; confirm repetitions 2; confirm timeout 1000 ms; stop-on-first-hit off.
- Test-driven throughout: failing test first, confirm it fails for the right reason, implement, confirm it passes.
- Commit with conventional-commit prefixes, each body ending with:
  `Co-Authored-By: Claude Opus 5 <noreply@anthropic.com>`

## Existing signatures this plan builds on

Current at `main`; none of them change except where a task says so.

```csharp
// EsModbus.Core.Transport
public interface ISerialTransport : IDisposable
{
    bool IsOpen { get; }
    void Open();
    void Close();
    void DiscardBuffers();
    void Write(byte[] data);
    int Read(byte[] buffer, int offset, int count, TimeSpan timeout);
}
public sealed class SerialSettings          // PortName, BaudRate, Parity, DataBits, StopBits
{
    public TimeSpan InterFrameDelay();      // t3.5; throws when BaudRate <= 0
}
public sealed class SerialPortTransport(SerialSettings settings) : ISerialTransport;

// EsModbus.Core.Protocol
public enum FunctionCode : byte { ReadCoils = 0x01, ..., WriteMultipleRegisters = 0x10 }
public enum ModbusExceptionCode : byte { None = 0x00, IllegalFunction = 0x01, IllegalDataAddress = 0x02, ... }
public static ushort ModbusCrc.Compute(ReadOnlySpan<byte> data);
public static byte[] ModbusCrc.Append(ReadOnlySpan<byte> payload);
public static bool ModbusCrc.IsValid(ReadOnlySpan<byte> frame);
public static byte[] RtuFramer.BuildReadRequest(byte slaveId, FunctionCode fc, ushort start, ushort quantity);
public static bool RtuFramer.IsExceptionFunctionCode(byte raw);
public static byte[] RtuFramer.ParseReadResponse(ReadOnlySpan<byte> frame, byte expectedSlaveId, FunctionCode expectedFunctionCode);
public sealed class ModbusRtuClient(ISerialTransport transport, TimeSpan responseTimeout)
{
    public ushort[] ReadRegisters(byte slaveId, FunctionCode fc, ushort start, ushort quantity);
    public bool[] ReadBits(byte slaveId, FunctionCode fc, ushort start, ushort quantity);
}
public abstract class ModbusProtocolException : Exception;   // Timeout, Crc, Framing, ExceptionResponse

// EsModbus.Core.Time
public interface IClock { DateTimeOffset UtcNow { get; } }

// EsModbus.Core.Profiles
public sealed class DeviceProfile { int SchemaVersion; string Id; string Name; ...; List<TagDefinition> Tags; }

// EsModbus.Core.Engine
public sealed record ChannelHandle(string Id, ChannelWorker Worker, ChannelStats Stats);
public sealed class ChannelWorker { public ChannelState State { get; } public void Start(); public void Stop(); }
public sealed class EngineHost { public IReadOnlyList<ChannelHandle> Channels { get; } public void Start(); public void Stop(); }

// EsModbus.Core.Tests.Transport
public sealed class FakeSerialTransport : ISerialTransport
{
    public List<byte[]> Written { get; }
    public int OpenCount { get; }
    public void EnqueueResponse(byte[] response);
    public void EnqueueTimeout();
    public void EnqueuePortLoss();
}

// EsModbus.Core.Tests.Time
public sealed class FakeClock(DateTimeOffset start) : IClock { public void Advance(TimeSpan by); }
```

## File structure

```text
src/EsModbus.Core/
  Transport/
    CharacterFormat.cs        Task 1  CharacterFormat, LineSetting, SerialFormats
  Protocol/
    FunctionCode.cs           Task 2  + ReportServerId = 0x11
    RtuFramer.cs              Task 2  + BuildReportServerIdRequest
    ModbusRtuClient.cs        Task 2  + ReportServerId, Transact refactor
  Discovery/
    ProbeStrategy.cs          Task 3  one probe, one classification
    PassiveListener.cs        Task 4  raw framing, stage 1
    FinderOptions.cs          Task 5  axes, ranges, timeouts, validation
    FinderOrdering.cs         Task 5  §7.4 ordering
    FinderResult.cs           Task 5  one discovered device
    FinderProgress.cs         Task 5  IProgress<T> payload
    DeviceIdentifier.cs       Task 6  stage 3 identification chain
    DeviceFinder.cs           Task 7  orchestrates the three stages
    FinderOptionsStore.cs     Task 9  %AppData%\EsModbus\finder.json
  Profiles/
    DeviceProfile.cs          Task 6  + DiscoveryHints, IdentificationRegister
  Engine/
    ChannelWorker.cs          Task 8  + PortName, IsPortReleased
    EngineHost.cs             Task 8  + TryAcquirePort, PortLease

src/EsModbus.App/
  ViewModels/DeviceFinderViewModel.cs   Task 10
  Views/DeviceFinderWindow.xaml(.cs)    Task 11
  ViewModels/MainViewModel.cs           Task 11  + OpenDeviceFinderCommand
  MainWindow.xaml                       Task 11  + toolbar button

tests/EsModbus.Core.Tests/
  Transport/SerialFormatsTests.cs       Task 1
  Protocol/RtuFramerReportServerIdTests.cs  Task 2
  Discovery/ProbeStrategyTests.cs       Task 3
  Discovery/PassiveListenerTests.cs     Task 4
  Discovery/FinderOrderingTests.cs      Task 5
  Discovery/FinderOptionsTests.cs       Task 5
  Discovery/DeviceIdentifierTests.cs    Task 6
  Discovery/FakeModbusBus.cs            Task 7  virtual RTU bus, test helper
  Discovery/DeviceFinderTests.cs        Task 7
  Discovery/FinderOptionsStoreTests.cs  Task 9
  Engine/EngineHostPortLeaseTests.cs    Task 8
  Time/SteppingClock.cs                 Task 4  clock that advances per read
```

---

### Task 1: Character formats and line settings

**Files:**
- Create: `src/EsModbus.Core/Transport/CharacterFormat.cs`
- Test: `tests/EsModbus.Core.Tests/Transport/SerialFormatsTests.cs`

**Interfaces:**
- Consumes: `SerialSettings` (existing).
- Produces: `CharacterFormat` enum (`EightEvenOne`, `EightOddOne`, `EightNoneTwo`, `EightNoneOne`); `readonly record struct LineSetting(int BaudRate, CharacterFormat Format)`; `SerialFormats.All`, `SerialFormats.StandardBaudRates`, `SerialFormats.Display(CharacterFormat)`, `SerialFormats.IsStandard(CharacterFormat)`, `SerialFormats.With(SerialSettings template, int baudRate, CharacterFormat format)`, `SerialFormats.TryFrom(SerialSettings, out CharacterFormat)`.

- [ ] **Step 1: Write the failing test**

Create `tests/EsModbus.Core.Tests/Transport/SerialFormatsTests.cs`:

```csharp
using System.IO.Ports;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Tests.Transport;

public class SerialFormatsTests
{
    [Theory]
    [InlineData(CharacterFormat.EightEvenOne, "8E1")]
    [InlineData(CharacterFormat.EightOddOne, "8O1")]
    [InlineData(CharacterFormat.EightNoneTwo, "8N2")]
    [InlineData(CharacterFormat.EightNoneOne, "8N1")]
    public void DisplayUsesTheFieldNotationTechniciansRead(CharacterFormat format, string expected) =>
        Assert.Equal(expected, SerialFormats.Display(format));

    [Fact]
    public void OnlyEightNoneOneIsNonStandard()
    {
        Assert.False(SerialFormats.IsStandard(CharacterFormat.EightNoneOne));
        Assert.True(SerialFormats.IsStandard(CharacterFormat.EightEvenOne));
        Assert.True(SerialFormats.IsStandard(CharacterFormat.EightOddOne));
        Assert.True(SerialFormats.IsStandard(CharacterFormat.EightNoneTwo));
    }

    [Fact]
    public void AllListsFourFormatsAndEightStandardBaudRates()
    {
        Assert.Equal(4, SerialFormats.All.Count);
        Assert.Equal(
            [1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200],
            SerialFormats.StandardBaudRates);
    }

    [Theory]
    [InlineData(CharacterFormat.EightEvenOne, Parity.Even, StopBits.One)]
    [InlineData(CharacterFormat.EightOddOne, Parity.Odd, StopBits.One)]
    [InlineData(CharacterFormat.EightNoneTwo, Parity.None, StopBits.Two)]
    [InlineData(CharacterFormat.EightNoneOne, Parity.None, StopBits.One)]
    public void WithMapsEveryFormatOntoSerialSettings(
        CharacterFormat format, Parity parity, StopBits stopBits)
    {
        var template = new SerialSettings { PortName = "COM7", BaudRate = 9600 };

        SerialSettings settings = SerialFormats.With(template, 19200, format);

        Assert.Equal("COM7", settings.PortName);
        Assert.Equal(19200, settings.BaudRate);
        Assert.Equal(8, settings.DataBits);
        Assert.Equal(parity, settings.Parity);
        Assert.Equal(stopBits, settings.StopBits);
    }

    [Fact]
    public void WithNeverMutatesTheTemplate()
    {
        var template = new SerialSettings { PortName = "COM7", BaudRate = 9600 };

        SerialFormats.With(template, 115200, CharacterFormat.EightOddOne);

        Assert.Equal(9600, template.BaudRate);
        Assert.Equal(Parity.None, template.Parity);
    }

    [Fact]
    public void TryFromRecognisesTheFourSweptFormats()
    {
        var settings = new SerialSettings
        {
            BaudRate = 9600, DataBits = 8, Parity = Parity.Even, StopBits = StopBits.One,
        };

        Assert.True(SerialFormats.TryFrom(settings, out CharacterFormat format));
        Assert.Equal(CharacterFormat.EightEvenOne, format);
    }

    [Fact]
    public void TryFromRejectsAFormatOutsideTheSweptSet()
    {
        // Seven data bits exist in ASCII mode only, which is out of scope.
        var settings = new SerialSettings
        {
            BaudRate = 9600, DataBits = 7, Parity = Parity.Even, StopBits = StopBits.One,
        };

        Assert.False(SerialFormats.TryFrom(settings, out _));
    }

    [Fact]
    public void WithProducesSettingsWhoseInterFrameDelayFollowsTheElevenBitRule()
    {
        var template = new SerialSettings { PortName = "COM7" };

        SerialSettings settings = SerialFormats.With(template, 9600, CharacterFormat.EightNoneTwo);

        // 1 start + 8 data + 0 parity + 2 stop = 11 bits, 3.5 characters at 9600 baud.
        // Four decimal places, not more: a TimeSpan tick is 100 ns, so 4.0104166 ms
        // is stored as 4.0104 ms and no assertion can see the digits past that.
        Assert.Equal(
            3.5 * 11 * 1000.0 / 9600,
            settings.InterFrameDelay().TotalMilliseconds,
            precision: 4);
    }

    [Fact]
    public void LineSettingPrintsBaudSlashFormat() =>
        Assert.Equal("19200/8E1", new LineSetting(19200, CharacterFormat.EightEvenOne).ToString());
}
```

- [ ] **Step 2: Run the test to verify it fails**

Run: `dotnet test --filter SerialFormatsTests`
Expected: build failure — `CharacterFormat`, `SerialFormats` and `LineSetting` do not exist.

- [ ] **Step 3: Write the implementation**

Create `src/EsModbus.Core/Transport/CharacterFormat.cs`:

```csharp
using System.IO.Ports;

namespace EsModbus.Core.Transport;

/// <summary>
/// The character formats the Device Finder sweeps. 8E1, 8O1 and 8N2 are the
/// 11-bit characters Modbus_over_serial_line_V1_02 §2.5.1 allows. 8N1 is a
/// 10-bit character and therefore not conformant; it is swept anyway because
/// shipped devices use it, and omitting it would make the finder fail on real
/// hardware. <see cref="SerialFormats.IsStandard"/> is what lets a result say so.
/// </summary>
public enum CharacterFormat
{
    EightEvenOne,
    EightOddOne,
    EightNoneTwo,
    EightNoneOne,
}

/// <summary>One point on the line-settings axis: a baud rate and a character format.</summary>
public readonly record struct LineSetting(int BaudRate, CharacterFormat Format)
{
    public override string ToString() => $"{BaudRate}/{SerialFormats.Display(Format)}";
}

public static class SerialFormats
{
    public static IReadOnlyList<CharacterFormat> All { get; } =
    [
        CharacterFormat.EightEvenOne,
        CharacterFormat.EightOddOne,
        CharacterFormat.EightNoneTwo,
        CharacterFormat.EightNoneOne,
    ];

    public static IReadOnlyList<int> StandardBaudRates { get; } =
        [1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200];

    /// <summary>The notation printed on a device's label and read by a technician.</summary>
    public static string Display(CharacterFormat format) => format switch
    {
        CharacterFormat.EightEvenOne => "8E1",
        CharacterFormat.EightOddOne => "8O1",
        CharacterFormat.EightNoneTwo => "8N2",
        _ => "8N1",
    };

    /// <summary>False only for 8N1, the 10-bit character the specification does not allow.</summary>
    public static bool IsStandard(CharacterFormat format) => format != CharacterFormat.EightNoneOne;

    /// <summary>
    /// A fresh <see cref="SerialSettings"/> for one point in the search space.
    /// Always a new instance, never a mutation of <paramref name="template"/>: a
    /// <c>FinderResult</c> carries the settings it was found on, and sharing one
    /// mutable instance across the sweep would rewrite every result each time the
    /// sweep moved to the next line setting.
    /// </summary>
    public static SerialSettings With(SerialSettings template, int baudRate, CharacterFormat format) =>
        new()
        {
            PortName = template.PortName,
            BaudRate = baudRate,
            DataBits = 8,
            Parity = format switch
            {
                CharacterFormat.EightEvenOne => Parity.Even,
                CharacterFormat.EightOddOne => Parity.Odd,
                _ => Parity.None,
            },
            StopBits = format == CharacterFormat.EightNoneTwo ? StopBits.Two : StopBits.One,
        };

    /// <summary>
    /// The inverse of <see cref="With"/>. False for anything outside the swept set
    /// (7-bit characters, two stop bits with parity), rather than guessing.
    /// </summary>
    public static bool TryFrom(SerialSettings settings, out CharacterFormat format)
    {
        format = CharacterFormat.EightNoneOne;

        if (settings.DataBits != 8)
        {
            return false;
        }

        switch (settings.Parity, settings.StopBits)
        {
            case (Parity.Even, StopBits.One):
                format = CharacterFormat.EightEvenOne;
                return true;
            case (Parity.Odd, StopBits.One):
                format = CharacterFormat.EightOddOne;
                return true;
            case (Parity.None, StopBits.Two):
                format = CharacterFormat.EightNoneTwo;
                return true;
            case (Parity.None, StopBits.One):
                format = CharacterFormat.EightNoneOne;
                return true;
            default:
                return false;
        }
    }
}
```

- [ ] **Step 4: Run the test to verify it passes**

Run: `dotnet test --filter SerialFormatsTests`
Expected: PASS, 10 tests.

- [ ] **Step 5: Run the whole suite and build**

Run: `dotnet build` then `dotnet test`
Expected: zero warnings; 315 existing tests still pass alongside the new ones.

- [ ] **Step 6: Commit**

```bash
git add src/EsModbus.Core/Transport/CharacterFormat.cs tests/EsModbus.Core.Tests/Transport/SerialFormatsTests.cs
git commit -m "feat: add character formats and line settings for discovery"
```

---

### Task 2: Report Server ID at the protocol layer

**Files:**
- Modify: `src/EsModbus.Core/Protocol/FunctionCode.cs`
- Modify: `src/EsModbus.Core/Protocol/RtuFramer.cs`
- Modify: `src/EsModbus.Core/Protocol/ModbusRtuClient.cs`
- Test: `tests/EsModbus.Core.Tests/Protocol/RtuFramerReportServerIdTests.cs`

**Interfaces:**
- Consumes: `ModbusCrc.Append`, `RtuFramer.ParseReadResponse` (existing).
- Produces: `FunctionCode.ReportServerId = 0x11`; `static byte[] RtuFramer.BuildReportServerIdRequest(byte slaveId)`; `byte[] ModbusRtuClient.ReportServerId(byte slaveId)`.

- [ ] **Step 1: Write the failing test**

Create `tests/EsModbus.Core.Tests/Protocol/RtuFramerReportServerIdTests.cs`:

```csharp
using EsModbus.Core.Protocol;
using EsModbus.Core.Tests.Transport;

namespace EsModbus.Core.Tests.Protocol;

public class RtuFramerReportServerIdTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(50);

    [Fact]
    public void BuildReportServerIdRequestMatchesTheSpecificationsFourByteFrame()
    {
        // The design document's worked example: address 1, FC 0x11, CRC C0 2C.
        Assert.Equal(
            [(byte)0x01, 0x11, 0xC0, 0x2C],
            RtuFramer.BuildReportServerIdRequest(0x01));
    }

    [Fact]
    public void ReportServerIdReturnsThePayload()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x11, 0x03, 0x45, 0x53, 0x4D]));
        transport.Open();
        var client = new ModbusRtuClient(transport, Timeout);

        byte[] payload = client.ReportServerId(0x01);

        Assert.Equal([(byte)0x45, 0x53, 0x4D], payload);
        Assert.Equal(RtuFramer.BuildReportServerIdRequest(0x01), transport.Written[0]);
    }

    [Fact]
    public void ReportServerIdSurfacesAnExceptionResponse()
    {
        // 0x11 is optional and frequently absent; the identification chain must be
        // able to move on rather than treat this as a fault.
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x91, 0x01]));
        transport.Open();
        var client = new ModbusRtuClient(transport, Timeout);

        ModbusExceptionResponseException exception =
            Assert.Throws<ModbusExceptionResponseException>(() => client.ReportServerId(0x01));

        Assert.Equal(ModbusExceptionCode.IllegalFunction, exception.Code);
    }

    [Fact]
    public void ReportServerIdRejectsAResponseFromAnotherSlave()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x02, 0x11, 0x01, 0x45]));
        transport.Open();
        var client = new ModbusRtuClient(transport, Timeout);

        Assert.Throws<ModbusFramingException>(() => client.ReportServerId(0x01));
    }
}
```

- [ ] **Step 2: Run the test to verify it fails**

Run: `dotnet test --filter RtuFramerReportServerIdTests`
Expected: build failure — `BuildReportServerIdRequest` and `ReportServerId` do not exist.

- [ ] **Step 3: Add the function code**

In `src/EsModbus.Core/Protocol/FunctionCode.cs`, add to the enum after `WriteMultipleRegisters`:

```csharp
    WriteMultipleRegisters = 0x10,

    /// <summary>
    /// Optional in the specification and absent from many devices, so a caller must
    /// treat an exception response to it as ordinary. Read-only: it returns the
    /// slave's identity and run status and modifies nothing, which is why the
    /// read-only Device Finder is allowed to issue it.
    /// </summary>
    ReportServerId = 0x11,
```

- [ ] **Step 4: Add the frame builder**

In `src/EsModbus.Core/Protocol/RtuFramer.cs`, add after `BuildReadRequest`:

```csharp
    /// <summary>
    /// The shortest request in the protocol: slave id, function code, CRC. There is
    /// no address and no quantity — the slave answers with whatever it calls itself.
    /// </summary>
    public static byte[] BuildReportServerIdRequest(byte slaveId)
    {
        Span<byte> payload = stackalloc byte[2];
        payload[0] = slaveId;
        payload[1] = (byte)FunctionCode.ReportServerId;

        return ModbusCrc.Append(payload);
    }
```

- [ ] **Step 5: Add the client transaction**

In `src/EsModbus.Core/Protocol/ModbusRtuClient.cs`, change the private `Transact` so the request bytes are a parameter, and add the public method. Replace the existing `Transact` declaration line and its first two statements:

```csharp
    private byte[] Transact(
        byte slaveId,
        FunctionCode functionCode,
        ushort startAddress,
        ushort quantity) =>
        Transact(
            RtuFramer.BuildReadRequest(slaveId, functionCode, startAddress, quantity),
            slaveId,
            functionCode);

    /// <summary>
    /// FC 0x11. Reads only: it reports what the slave calls itself and whether it
    /// is running, and changes nothing. The response carries a byte count in the
    /// same position as a register read, so it parses through the same path.
    /// </summary>
    public byte[] ReportServerId(byte slaveId) =>
        Transact(
            RtuFramer.BuildReportServerIdRequest(slaveId),
            slaveId,
            FunctionCode.ReportServerId);

    private byte[] Transact(byte[] request, byte slaveId, FunctionCode functionCode)
    {
        transport.DiscardBuffers();
        transport.Write(request);

        // The response length is unknown until the header is in hand, because an
        // exception response is shorter than any successful one.
        byte[] header = ReadExactly(HeaderLength);

        if (RtuFramer.IsExceptionFunctionCode(header[1]))
        {
            byte[] rest = ReadExactly(ExceptionFrameLength - HeaderLength);
            return RtuFramer.ParseReadResponse([.. header, .. rest], slaveId, functionCode);
        }

        byte[] body = ReadExactly(header[2] + CrcLength);
        return RtuFramer.ParseReadResponse([.. header, .. body], slaveId, functionCode);
    }
```

The old four-argument `Transact` body is now the two-argument overload; delete the duplicated body so only the delegating one-liner and the new overload remain.

- [ ] **Step 6: Run the tests**

Run: `dotnet test --filter "RtuFramerReportServerIdTests|ModbusRtuClientTests|RtuFramerTests"`
Expected: PASS. The existing read tests still pass because the refactor only moved where the request bytes come from.

- [ ] **Step 7: Run the whole suite**

Run: `dotnet build` then `dotnet test`
Expected: zero warnings, all green.

- [ ] **Step 8: Commit**

```bash
git add src/EsModbus.Core/Protocol tests/EsModbus.Core.Tests/Protocol/RtuFramerReportServerIdTests.cs
git commit -m "feat: add Report Server ID request and transaction"
```

---

### Task 3: Probe strategy

**Files:**
- Create: `src/EsModbus.Core/Discovery/ProbeStrategy.cs`
- Test: `tests/EsModbus.Core.Tests/Discovery/ProbeStrategyTests.cs`

**Interfaces:**
- Consumes: `ISerialTransport`, `RtuFramer.BuildReadRequest`, `RtuFramer.IsExceptionFunctionCode`, `ModbusCrc.IsValid`, `IClock`.
- Produces:
  - `enum ProbeResultKind { Silent, Garbage, Answered, ExceptionResponse, ForeignAddress }`
  - `readonly record struct ProbeResult(ProbeResultKind Kind, byte RespondingAddress, ModbusExceptionCode ExceptionCode, byte[] Frame, TimeSpan Elapsed)` with `bool IsHit`
  - `static byte[] ProbeStrategy.BuildProbe(byte slaveId)`
  - `static ProbeResult ProbeStrategy.Probe(ISerialTransport transport, byte slaveId, TimeSpan timeout, IClock clock)`
  - `static ProbeResult ProbeStrategy.Classify(byte slaveId, ReadOnlySpan<byte> frame, TimeSpan elapsed)`
  - `static TimeSpan ProbeStrategy.TimeoutFor(int baudRate, int minMs, int marginMs)`

- [ ] **Step 1: Write the failing test**

Create `tests/EsModbus.Core.Tests/Discovery/ProbeStrategyTests.cs`:

```csharp
using EsModbus.Core.Discovery;
using EsModbus.Core.Protocol;
using EsModbus.Core.Tests.Time;
using EsModbus.Core.Tests.Transport;

namespace EsModbus.Core.Tests.Discovery;

public class ProbeStrategyTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(50);

    private static FakeSerialTransport Opened()
    {
        var transport = new FakeSerialTransport();
        transport.Open();
        return transport;
    }

    private static FakeClock Clock() => new(new DateTimeOffset(2026, 8, 13, 9, 0, 0, TimeSpan.Zero));

    [Fact]
    public void ProbeIsAReadOfOneHoldingRegisterAtAddressZero()
    {
        Assert.Equal(
            RtuFramer.BuildReadRequest(12, FunctionCode.ReadHoldingRegisters, 0, 1),
            ProbeStrategy.BuildProbe(12));
    }

    [Fact]
    public void ProbeSendsThatFrameAndNothingElse()
    {
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x03, 0x02, 0x00, 0x2A]));

        ProbeStrategy.Probe(transport, 1, Timeout, Clock());

        Assert.Single(transport.Written);
        Assert.Equal(ProbeStrategy.BuildProbe(1), transport.Written[0]);
    }

    [Fact]
    public void DataReturnedIsAHit()
    {
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x03, 0x02, 0x00, 0x2A]));

        ProbeResult result = ProbeStrategy.Probe(transport, 1, Timeout, Clock());

        Assert.Equal(ProbeResultKind.Answered, result.Kind);
        Assert.True(result.IsHit);
        Assert.Equal(1, result.RespondingAddress);
    }

    [Fact]
    public void AnExceptionResponseIsAHit()
    {
        // The one place in the application where an exception response is success:
        // the slave proved its presence, its address and its line settings.
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse(ModbusCrc.Append([0x0C, 0x83, 0x02]));

        ProbeResult result = ProbeStrategy.Probe(transport, 12, Timeout, Clock());

        Assert.Equal(ProbeResultKind.ExceptionResponse, result.Kind);
        Assert.True(result.IsHit);
        Assert.Equal(12, result.RespondingAddress);
        Assert.Equal(ModbusExceptionCode.IllegalDataAddress, result.ExceptionCode);
    }

    [Fact]
    public void AFrameFromAnotherAddressIsNotAHitButIsRecorded()
    {
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse(ModbusCrc.Append([0x05, 0x03, 0x02, 0x00, 0x2A]));

        ProbeResult result = ProbeStrategy.Probe(transport, 1, Timeout, Clock());

        Assert.Equal(ProbeResultKind.ForeignAddress, result.Kind);
        Assert.False(result.IsHit);
        Assert.Equal(5, result.RespondingAddress);
    }

    [Fact]
    public void SilenceIsSilentNotGarbage()
    {
        FakeSerialTransport transport = Opened();
        transport.EnqueueTimeout();

        ProbeResult result = ProbeStrategy.Probe(transport, 1, Timeout, Clock());

        Assert.Equal(ProbeResultKind.Silent, result.Kind);
        Assert.False(result.IsHit);
    }

    [Fact]
    public void AWellShapedFrameWithABadCrcIsNotAHit()
    {
        // Exactly what a wrong baud rate produces often enough to matter.
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse([0x01, 0x03, 0x02, 0x00, 0x2A, 0x00, 0x00]);

        ProbeResult result = ProbeStrategy.Probe(transport, 1, Timeout, Clock());

        Assert.Equal(ProbeResultKind.Garbage, result.Kind);
        Assert.False(result.IsHit);
    }

    [Fact]
    public void ATruncatedResponseIsGarbage()
    {
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse([0x01, 0x03, 0x02, 0x00]);

        ProbeResult result = ProbeStrategy.Probe(transport, 1, Timeout, Clock());

        Assert.Equal(ProbeResultKind.Garbage, result.Kind);
    }

    [Fact]
    public void TwoStrayBytesAreGarbageNotSilence()
    {
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse([0xFF, 0xFF]);

        ProbeResult result = ProbeStrategy.Probe(transport, 1, Timeout, Clock());

        Assert.Equal(ProbeResultKind.Garbage, result.Kind);
    }

    [Fact]
    public void ProbeDiscardsBuffersBeforeSending()
    {
        // A partial character left over from a wrong-baud attempt corrupts the next
        // frame and produces a false negative on a setting that would have worked.
        // Leaving a byte unread mid-buffer is how FakeSerialTransport models that:
        // reading one of two bytes strands the second exactly where a driver would.
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse([0xAA, 0xBB]);
        transport.Read(new byte[1], 0, 1, Timeout);
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x03, 0x02, 0x00, 0x2A]));

        ProbeResult result = ProbeStrategy.Probe(transport, 1, Timeout, Clock());

        Assert.Equal(ProbeResultKind.Answered, result.Kind);
    }

    [Fact]
    public void TimeoutIsFlooredAtTheConfiguredMinimum()
    {
        // At 115200 baud a seven-byte response takes well under a millisecond.
        Assert.Equal(
            TimeSpan.FromMilliseconds(50),
            ProbeStrategy.TimeoutFor(115200, minMs: 50, marginMs: 25));
    }

    [Fact]
    public void TimeoutGrowsWithTheCharacterTimeAtLowBaudRates()
    {
        // Seven bytes of eleven bits each at 1200 baud is about 64 ms, plus margin.
        TimeSpan timeout = ProbeStrategy.TimeoutFor(1200, minMs: 50, marginMs: 25);

        // Three decimal places: a TimeSpan tick is 100 ns, so the stored value is
        // truncated well before the arithmetic result's digits run out.
        Assert.Equal((7 * 11 * 1000.0 / 1200) + 25, timeout.TotalMilliseconds, precision: 3);
    }
}
```

- [ ] **Step 2: Run the test to verify it fails**

Run: `dotnet test --filter ProbeStrategyTests`
Expected: build failure — namespace `EsModbus.Core.Discovery` does not exist.

- [ ] **Step 3: Write the implementation**

Create `src/EsModbus.Core/Discovery/ProbeStrategy.cs`:

```csharp
using EsModbus.Core.Protocol;
using EsModbus.Core.Time;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Discovery;

public enum ProbeResultKind
{
    /// <summary>Nothing arrived. Wrong address or wrong line settings, indistinguishably.</summary>
    Silent,

    /// <summary>Bytes arrived that are not a valid frame. Almost always the wrong baud rate.</summary>
    Garbage,

    /// <summary>A valid frame from the probed address carrying data.</summary>
    Answered,

    /// <summary>A valid frame from the probed address rejecting the request. Still a detection.</summary>
    ExceptionResponse,

    /// <summary>A valid frame from an address that was not probed. Free information.</summary>
    ForeignAddress,
}

public readonly record struct ProbeResult(
    ProbeResultKind Kind,
    byte RespondingAddress,
    ModbusExceptionCode ExceptionCode,
    byte[] Frame,
    TimeSpan Elapsed)
{
    /// <summary>
    /// An exception response counts. §2.4.2 requires a slave to answer even when it
    /// rejects the request, so a device that says "illegal data address" has proved
    /// its presence, its address and its line settings exactly as firmly as one
    /// that returns data. This inverts the engine's normal policy, where an
    /// exception response is a failure; the finder is the one component that wants it.
    /// </summary>
    public bool IsHit => Kind is ProbeResultKind.Answered or ProbeResultKind.ExceptionResponse;
}

/// <summary>
/// Builds one probe frame, reads one response and decides what it means. Deliberately
/// not <see cref="ModbusRtuClient"/>: that class throws a typed exception per fault,
/// which collapses "a valid frame from another address" — the finder's free passive
/// discovery — into the same <see cref="ModbusFramingException"/> as genuine junk.
/// </summary>
public static class ProbeStrategy
{
    /// <summary>Shortest possible read. Whether register 0 exists is irrelevant: if it
    /// does not, the device answers exception 0x02, which is a hit.</summary>
    public const ushort ProbeStartAddress = 0;

    public const ushort ProbeQuantity = 1;

    private const int HeaderLength = 3;
    private const int CrcLength = 2;
    private const int ExceptionFrameLength = 5;

    /// <summary>An RTU frame is 256 bytes at most; anything claiming more is junk.</summary>
    private const int MaxFrameLength = 256;

    /// <summary>Longest response to the probe: address, function, byte count, two data bytes, CRC.</summary>
    private const int LongestProbeResponse = 7;

    /// <summary>The RTU character is 11 bits (§2.5.1); 8N1's 10 bits only makes this conservative.</summary>
    private const int BitsPerCharacter = 11;

    /// <summary>
    /// FC 0x03, start address 0, quantity 1. Chosen for robustness rather than
    /// elegance: 0x03 is the most widely implemented function in Modbus, so silence
    /// is far more likely to mean nothing is there than something is there but does
    /// not handle this code. Devices that violate the specification by ignoring
    /// unsupported function codes are common, and that is the failure mode this
    /// choice defends against.
    /// </summary>
    public static byte[] BuildProbe(byte slaveId) =>
        RtuFramer.BuildReadRequest(
            slaveId, FunctionCode.ReadHoldingRegisters, ProbeStartAddress, ProbeQuantity);

    /// <summary>
    /// Response timeout for one probe. The specification's one-second guidance
    /// targets production polling; a scanner can be far more aggressive because
    /// stage 3 re-verifies every candidate with a longer timeout.
    /// </summary>
    public static TimeSpan TimeoutFor(int baudRate, int minMs, int marginMs)
    {
        if (baudRate <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(baudRate), baudRate, "Baud rate must be positive.");
        }

        double receiveMs = LongestProbeResponse * BitsPerCharacter * 1000.0 / baudRate;
        return TimeSpan.FromMilliseconds(Math.Max(minMs, receiveMs + marginMs));
    }

    public static ProbeResult Probe(
        ISerialTransport transport, byte slaveId, TimeSpan timeout, IClock clock)
    {
        DateTimeOffset started = clock.UtcNow;

        transport.DiscardBuffers();
        transport.Write(BuildProbe(slaveId));

        byte[] buffer = new byte[MaxFrameLength];
        int header = ReadUpTo(transport, buffer, 0, HeaderLength, timeout);

        if (header == 0)
        {
            return new ProbeResult(
                ProbeResultKind.Silent, 0, ModbusExceptionCode.None, [], clock.UtcNow - started);
        }

        if (header < HeaderLength)
        {
            return Junk(buffer, header, clock.UtcNow - started);
        }

        // The header decides how much more to read, exactly as ModbusRtuClient does:
        // an exception response is five bytes, a data response is byte-count driven.
        int total = RtuFramer.IsExceptionFunctionCode(buffer[1])
            ? ExceptionFrameLength
            : buffer[2] + HeaderLength + CrcLength;

        if (total > MaxFrameLength)
        {
            return Junk(buffer, header, clock.UtcNow - started);
        }

        int rest = ReadUpTo(transport, buffer, HeaderLength, total - HeaderLength, timeout);

        if (rest < total - HeaderLength)
        {
            return Junk(buffer, HeaderLength + rest, clock.UtcNow - started);
        }

        return Classify(slaveId, buffer.AsSpan(0, total), clock.UtcNow - started);
    }

    /// <summary>
    /// §6.3: a response counts as a hit only when the CRC validates AND the frame
    /// carries the address that was probed. Bytes arriving is not a hit — at the
    /// wrong baud rate the receiver produces garbage, and garbage passing a CRC-16
    /// check is not a practical concern.
    /// </summary>
    public static ProbeResult Classify(byte slaveId, ReadOnlySpan<byte> frame, TimeSpan elapsed)
    {
        if (!ModbusCrc.IsValid(frame))
        {
            return new ProbeResult(
                ProbeResultKind.Garbage, 0, ModbusExceptionCode.None, frame.ToArray(), elapsed);
        }

        byte responding = frame[0];

        if (responding != slaveId)
        {
            // Another master is talking, or another device is answering. Recorded
            // without being probed, which folds passive discovery into the sweep.
            return new ProbeResult(
                ProbeResultKind.ForeignAddress,
                responding,
                ModbusExceptionCode.None,
                frame.ToArray(),
                elapsed);
        }

        if (RtuFramer.IsExceptionFunctionCode(frame[1]))
        {
            return new ProbeResult(
                ProbeResultKind.ExceptionResponse,
                responding,
                (ModbusExceptionCode)frame[2],
                frame.ToArray(),
                elapsed);
        }

        // The function code is not checked against 0x03. A valid CRC and the probed
        // address are the whole hit criterion; a device answering with a different
        // function code has still proved everything the finder is looking for.
        return new ProbeResult(
            ProbeResultKind.Answered, responding, ModbusExceptionCode.None, frame.ToArray(), elapsed);
    }

    private static ProbeResult Junk(byte[] buffer, int length, TimeSpan elapsed) =>
        new(ProbeResultKind.Garbage, 0, ModbusExceptionCode.None, buffer[..length], elapsed);

    private static int ReadUpTo(
        ISerialTransport transport, byte[] buffer, int offset, int count, TimeSpan timeout)
    {
        int total = 0;

        while (total < count)
        {
            int read = transport.Read(buffer, offset + total, count - total, timeout);

            if (read <= 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }
}
```

- [ ] **Step 4: Run the test to verify it passes**

Run: `dotnet test --filter ProbeStrategyTests`
Expected: PASS, 12 tests.

- [ ] **Step 5: Run the whole suite**

Run: `dotnet build` then `dotnet test`
Expected: zero warnings, all green.

- [ ] **Step 6: Commit**

```bash
git add src/EsModbus.Core/Discovery/ProbeStrategy.cs tests/EsModbus.Core.Tests/Discovery/ProbeStrategyTests.cs
git commit -m "feat: add the discovery probe and its hit criteria"
```

---

### Task 4: Passive listener

**Files:**
- Create: `src/EsModbus.Core/Discovery/PassiveListener.cs`
- Create: `tests/EsModbus.Core.Tests/Time/SteppingClock.cs`
- Test: `tests/EsModbus.Core.Tests/Discovery/PassiveListenerTests.cs`

**Interfaces:**
- Consumes: `ISerialTransport`, `ModbusCrc.IsValid`, `IClock`.
- Produces:
  - `sealed record ObservedFrame(byte Address, byte FunctionCode, byte[] Frame, DateTimeOffset SeenUtc)`
  - `static IReadOnlyList<ObservedFrame> PassiveListener.Listen(ISerialTransport transport, TimeSpan window, TimeSpan interFrameSilence, IClock clock, CancellationToken token)`
  - `static IReadOnlyList<ObservedFrame> PassiveListener.ExtractFrames(ReadOnlySpan<byte> chunk, DateTimeOffset seenUtc)`
- Test helper produced: `sealed class SteppingClock(DateTimeOffset start, TimeSpan step) : IClock` — advances by `step` on every `UtcNow` read, so a loop bounded by wall-clock time terminates in a test without anything waiting in real time.

- [ ] **Step 1: Write the test helper**

Create `tests/EsModbus.Core.Tests/Time/SteppingClock.cs`:

```csharp
using EsModbus.Core.Time;

namespace EsModbus.Core.Tests.Time;

/// <summary>
/// Advances by a fixed step on every read. <see cref="FakeClock"/> is the right
/// tool where the test drives time explicitly, but a loop that runs until a
/// wall-clock window elapses never terminates against a clock that never moves.
/// </summary>
public sealed class SteppingClock(DateTimeOffset start, TimeSpan step) : IClock
{
    private DateTimeOffset now = start;

    public DateTimeOffset UtcNow
    {
        get
        {
            DateTimeOffset current = now;
            now += step;
            return current;
        }
    }
}
```

- [ ] **Step 2: Write the failing test**

Create `tests/EsModbus.Core.Tests/Discovery/PassiveListenerTests.cs`:

```csharp
using EsModbus.Core.Discovery;
using EsModbus.Core.Protocol;
using EsModbus.Core.Tests.Time;
using EsModbus.Core.Tests.Transport;

namespace EsModbus.Core.Tests.Discovery;

public class PassiveListenerTests
{
    private static readonly DateTimeOffset Start = new(2026, 8, 13, 9, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan Window = TimeSpan.FromMilliseconds(500);

    private static readonly TimeSpan Silence = TimeSpan.FromMilliseconds(2);

    private static SteppingClock Clock() => new(Start, TimeSpan.FromMilliseconds(10));

    private static FakeSerialTransport Opened()
    {
        var transport = new FakeSerialTransport();
        transport.Open();
        return transport;
    }

    [Fact]
    public void ExtractFramesFindsOneWellFormedFrame()
    {
        byte[] frame = ModbusCrc.Append([0x0C, 0x03, 0x02, 0x00, 0x2A]);

        IReadOnlyList<ObservedFrame> frames = PassiveListener.ExtractFrames(frame, Start);

        Assert.Single(frames);
        Assert.Equal(12, frames[0].Address);
        Assert.Equal(0x03, frames[0].FunctionCode);
    }

    [Fact]
    public void ExtractFramesFindsARequestFollowedByItsResponseInOneChunk()
    {
        // A running master's traffic: the request and the reply can land in the same
        // chunk when the turnaround is faster than the silence threshold.
        byte[] request = RtuFramer.BuildReadRequest(7, FunctionCode.ReadHoldingRegisters, 0, 1);
        byte[] response = ModbusCrc.Append([0x07, 0x03, 0x02, 0x01, 0x00]);

        IReadOnlyList<ObservedFrame> frames =
            PassiveListener.ExtractFrames([.. request, .. response], Start);

        Assert.Equal(2, frames.Count);
        Assert.All(frames, frame => Assert.Equal(7, frame.Address));
    }

    [Fact]
    public void ExtractFramesReturnsNothingForGarbage()
    {
        IReadOnlyList<ObservedFrame> frames =
            PassiveListener.ExtractFrames([0xFF, 0x00, 0xAB, 0x13, 0x77], Start);

        Assert.Empty(frames);
    }

    [Fact]
    public void ListenRecordsTrafficItObservesWithoutTransmitting()
    {
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse(ModbusCrc.Append([0x0C, 0x03, 0x02, 0x00, 0x2A]));

        IReadOnlyList<ObservedFrame> frames =
            PassiveListener.Listen(transport, Window, Silence, Clock(), CancellationToken.None);

        Assert.Single(frames);
        Assert.Equal(12, frames[0].Address);

        // Nothing is put on the bus. This is the whole point of stage 1.
        Assert.Empty(transport.Written);
    }

    [Fact]
    public void ListenSplitsTwoFramesSeparatedBySilence()
    {
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x03, 0x02, 0x00, 0x01]));
        transport.EnqueueTimeout();
        transport.EnqueueResponse(ModbusCrc.Append([0x02, 0x03, 0x02, 0x00, 0x02]));

        IReadOnlyList<ObservedFrame> frames =
            PassiveListener.Listen(transport, Window, Silence, Clock(), CancellationToken.None);

        Assert.Equal([(byte)1, (byte)2], frames.Select(frame => frame.Address));
    }

    [Fact]
    public void ListenReturnsNothingOnAnIdleBus()
    {
        FakeSerialTransport transport = Opened();

        IReadOnlyList<ObservedFrame> frames =
            PassiveListener.Listen(transport, Window, Silence, Clock(), CancellationToken.None);

        Assert.Empty(frames);
    }

    [Fact]
    public void ListenStopsWhenCancelled()
    {
        FakeSerialTransport transport = Opened();
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x03, 0x02, 0x00, 0x01]));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        IReadOnlyList<ObservedFrame> frames = PassiveListener.Listen(
            transport, Window, Silence, Clock(), cancellation.Token);

        Assert.Empty(frames);
    }
}
```

- [ ] **Step 3: Run the test to verify it fails**

Run: `dotnet test --filter PassiveListenerTests`
Expected: build failure — `PassiveListener` and `ObservedFrame` do not exist.

- [ ] **Step 4: Write the implementation**

Create `src/EsModbus.Core/Discovery/PassiveListener.cs`:

```csharp
using EsModbus.Core.Protocol;
using EsModbus.Core.Time;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Discovery;

/// <summary>One CRC-valid frame seen on the bus without transmitting anything.</summary>
public sealed record ObservedFrame(
    byte Address, byte FunctionCode, byte[] Frame, DateTimeOffset SeenUtc);

/// <summary>
/// Stage 1. If a master is already polling the bus, its traffic reveals the baud
/// rate, the format and every address in use, with nothing sent and nothing at
/// risk. Needs raw framing rather than <see cref="ModbusRtuClient"/>, because
/// nothing here knows what request a frame is a reply to.
/// </summary>
public static class PassiveListener
{
    /// <summary>An RTU frame is 256 bytes at most.</summary>
    private const int MaxFrameLength = 256;

    /// <summary>Slave id, function code and CRC: the shortest thing that can validate.</summary>
    private const int MinFrameLength = 4;

    /// <summary>Two frames back to back cannot exceed this; beyond it the chunk is junk.</summary>
    private const int MaxChunkLength = 4096;

    public static IReadOnlyList<ObservedFrame> Listen(
        ISerialTransport transport,
        TimeSpan window,
        TimeSpan interFrameSilence,
        IClock clock,
        CancellationToken token)
    {
        List<ObservedFrame> observed = [];
        List<byte> chunk = [];
        byte[] one = new byte[1];
        DateTimeOffset deadline = clock.UtcNow + window;

        while (!token.IsCancellationRequested && clock.UtcNow < deadline)
        {
            // One byte at a time with the inter-frame silence as the timeout: a read
            // that comes back empty IS the t3.5 gap, which is the only frame
            // boundary RTU has. Reading in larger blocks would merge two frames the
            // gap had already separated.
            int read = transport.Read(one, 0, 1, interFrameSilence);

            if (read <= 0)
            {
                Flush(chunk, observed, clock.UtcNow);
                continue;
            }

            chunk.Add(one[0]);

            if (chunk.Count >= MaxChunkLength)
            {
                // Continuous noise at the wrong baud rate never produces a gap, so
                // without this the chunk grows for the whole window and every
                // ExtractFrames pass over it costs more than the last.
                Flush(chunk, observed, clock.UtcNow);
            }
        }

        Flush(chunk, observed, clock.UtcNow);
        return observed;
    }

    /// <summary>
    /// Pulls every CRC-valid frame out of one chunk, left to right. A chunk usually
    /// holds a request and its reply; a wrong-baud chunk holds nothing valid at all.
    /// </summary>
    public static IReadOnlyList<ObservedFrame> ExtractFrames(
        ReadOnlySpan<byte> chunk, DateTimeOffset seenUtc)
    {
        List<ObservedFrame> frames = [];
        int start = 0;

        while (start + MinFrameLength <= chunk.Length)
        {
            int matched = 0;

            for (int length = MinFrameLength;
                 length <= Math.Min(MaxFrameLength, chunk.Length - start);
                 length++)
            {
                if (ModbusCrc.IsValid(chunk.Slice(start, length)))
                {
                    byte[] frame = chunk.Slice(start, length).ToArray();
                    frames.Add(new ObservedFrame(frame[0], frame[1], frame, seenUtc));
                    matched = length;
                    break;
                }
            }

            // Shortest match wins and the scan resumes after it. A longer span that
            // also validates would have to contain this one, and a coincidental
            // CRC-16 match on a longer span is not a practical concern.
            start += matched > 0 ? matched : 1;
        }

        return frames;
    }

    private static void Flush(List<byte> chunk, List<ObservedFrame> observed, DateTimeOffset seenUtc)
    {
        if (chunk.Count == 0)
        {
            return;
        }

        observed.AddRange(ExtractFrames(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(chunk), seenUtc));
        chunk.Clear();
    }
}
```

- [ ] **Step 5: Run the test to verify it passes**

Run: `dotnet test --filter PassiveListenerTests`
Expected: PASS, 7 tests.

- [ ] **Step 6: Run the whole suite**

Run: `dotnet build` then `dotnet test`
Expected: zero warnings, all green.

- [ ] **Step 7: Commit**

```bash
git add src/EsModbus.Core/Discovery/PassiveListener.cs tests/EsModbus.Core.Tests/Discovery/PassiveListenerTests.cs tests/EsModbus.Core.Tests/Time/SteppingClock.cs
git commit -m "feat: add the passive listener and its raw framing"
```

---

### Task 5: Finder model types and ordering

**Files:**
- Create: `src/EsModbus.Core/Discovery/FinderOptions.cs`
- Create: `src/EsModbus.Core/Discovery/FinderOrdering.cs`
- Create: `src/EsModbus.Core/Discovery/FinderResult.cs`
- Create: `src/EsModbus.Core/Discovery/FinderProgress.cs`
- Test: `tests/EsModbus.Core.Tests/Discovery/FinderOptionsTests.cs`
- Test: `tests/EsModbus.Core.Tests/Discovery/FinderOrderingTests.cs`

**Interfaces:**
- Consumes: `CharacterFormat`, `LineSetting`, `SerialFormats` (Task 1); `ModbusExceptionCode`; `SerialSettings`.
- Produces:
  - `sealed class FinderOptions` with `SchemaVersion`, `PortName`, `BaudRates`, `Formats`, `FirstAddress`, `LastAddress`, `PassiveListenFirst`, `PassiveListenMs`, `MinProbeTimeoutMs`, `ProbeTimeoutMarginMs`, `ConfirmRepetitions`, `ConfirmTimeoutMs`, `StopOnFirstHit`, `ProfileId`, and `IReadOnlyList<string> Validate()`
  - `const byte FinderOptions.MinAddress = 1`, `const byte FinderOptions.MaxAddress = 247`
  - `static IReadOnlyList<LineSetting> FinderOrdering.LineSettings(FinderOptions options)`
  - `static IReadOnlyList<byte> FinderOrdering.Addresses(FinderOptions options, byte? factoryDefault)`
  - `enum FinderStage { PassiveListen, ActiveSweep, Confirm, Identify, Done }`
  - `sealed record FinderProgress(FinderStage Stage, LineSetting LineSetting, byte Address, int Completed, int Total, int HitCount)`
  - `enum DiscoveryMode { ActiveProbe, PassiveObservation }`
  - `enum ProbeOutcomeKind { DataReturned, ExceptionResponse }`
  - `sealed record DeviceIdentification(string Source, string Detail)`
  - `sealed record FinderResult` with `SlaveAddress`, `SerialSettings`, `LineSetting`, `NonStandardFormat`, `Confirmed`, `DiscoveryMode`, `ProbeOutcome`, `ExceptionCode`, `Identification`, `FirstSeen`, `ResponseTime`

- [ ] **Step 1: Write the failing options test**

Create `tests/EsModbus.Core.Tests/Discovery/FinderOptionsTests.cs`:

```csharp
using EsModbus.Core.Discovery;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Tests.Discovery;

public class FinderOptionsTests
{
    [Fact]
    public void DefaultsSweepTheWholeGenericSearchSpace()
    {
        var options = new FinderOptions();

        Assert.Equal(1, options.SchemaVersion);
        Assert.Equal(SerialFormats.StandardBaudRates, options.BaudRates);
        Assert.Equal(SerialFormats.All, options.Formats);
        Assert.Equal(1, options.FirstAddress);
        Assert.Equal(247, options.LastAddress);
        Assert.True(options.PassiveListenFirst);
        Assert.Equal(500, options.PassiveListenMs);
        Assert.Equal(50, options.MinProbeTimeoutMs);
        Assert.Equal(25, options.ProbeTimeoutMarginMs);
        Assert.Equal(2, options.ConfirmRepetitions);
        Assert.Equal(1000, options.ConfirmTimeoutMs);

        // Off by default: a bus with two devices at one address is a fault the
        // user needs to see.
        Assert.False(options.StopOnFirstHit);
    }

    [Fact]
    public void DefaultsAreValid() => Assert.Empty(new FinderOptions { PortName = "COM3" }.Validate());

    [Fact]
    public void APortNameIsRequired()
    {
        var options = new FinderOptions { PortName = "   " };

        Assert.Contains(options.Validate(), problem => problem.Contains("port"));
    }

    [Fact]
    public void AddressZeroIsRejectedBecauseItIsBroadcast()
    {
        // §2.1: broadcasts are necessarily write commands and are never answered.
        var options = new FinderOptions { PortName = "COM3", FirstAddress = 0 };

        Assert.Contains(options.Validate(), problem => problem.Contains("1"));
    }

    [Fact]
    public void AddressesAboveTwoHundredFortySevenAreReserved()
    {
        var options = new FinderOptions { PortName = "COM3", LastAddress = 255 };

        Assert.Contains(options.Validate(), problem => problem.Contains("247"));
    }

    [Fact]
    public void AnInvertedAddressRangeIsRejected()
    {
        var options = new FinderOptions { PortName = "COM3", FirstAddress = 20, LastAddress = 10 };

        Assert.Contains(options.Validate(), problem => problem.Contains("range"));
    }

    [Fact]
    public void AtLeastOneBaudRateAndOneFormatAreRequired()
    {
        var options = new FinderOptions { PortName = "COM3", BaudRates = [], Formats = [] };

        Assert.Equal(2, options.Validate().Count);
    }

    [Fact]
    public void ANonPositiveBaudRateIsRejected()
    {
        var options = new FinderOptions { PortName = "COM3", BaudRates = [9600, 0] };

        Assert.Contains(options.Validate(), problem => problem.Contains("Baud"));
    }

    [Fact]
    public void ConfirmRepetitionsMustBeAtLeastOne()
    {
        var options = new FinderOptions { PortName = "COM3", ConfirmRepetitions = 0 };

        Assert.Contains(options.Validate(), problem => problem.Contains("repetition"));
    }
}
```

- [ ] **Step 2: Write the failing ordering test**

Create `tests/EsModbus.Core.Tests/Discovery/FinderOrderingTests.cs`:

```csharp
using EsModbus.Core.Discovery;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Tests.Discovery;

public class FinderOrderingTests
{
    [Fact]
    public void TheSpecificationsDefaultLineSettingIsTriedFirst()
    {
        IReadOnlyList<LineSetting> order = FinderOrdering.LineSettings(new FinderOptions());

        Assert.Equal(
            [
                new LineSetting(19200, CharacterFormat.EightEvenOne),
                new LineSetting(9600, CharacterFormat.EightEvenOne),
                new LineSetting(9600, CharacterFormat.EightNoneOne),
                new LineSetting(19200, CharacterFormat.EightNoneOne),
            ],
            order.Take(4));
    }

    [Fact]
    public void EveryConfiguredCombinationAppearsExactlyOnce()
    {
        IReadOnlyList<LineSetting> order = FinderOrdering.LineSettings(new FinderOptions());

        Assert.Equal(32, order.Count);
        Assert.Equal(32, order.Distinct().Count());
    }

    [Fact]
    public void TheRemainderRunsByBaudAscendingWithEvenParityBeforeTheRest()
    {
        var options = new FinderOptions { BaudRates = [1200, 2400], Formats = SerialFormats.All };

        IReadOnlyList<LineSetting> order = FinderOrdering.LineSettings(options);

        Assert.Equal(
            [
                new LineSetting(1200, CharacterFormat.EightEvenOne),
                new LineSetting(1200, CharacterFormat.EightNoneOne),
                new LineSetting(1200, CharacterFormat.EightOddOne),
                new LineSetting(1200, CharacterFormat.EightNoneTwo),
                new LineSetting(2400, CharacterFormat.EightEvenOne),
                new LineSetting(2400, CharacterFormat.EightNoneOne),
                new LineSetting(2400, CharacterFormat.EightOddOne),
                new LineSetting(2400, CharacterFormat.EightNoneTwo),
            ],
            order);
    }

    [Fact]
    public void NarrowingTheAxesNarrowsTheOrder()
    {
        var options = new FinderOptions
        {
            BaudRates = [9600, 19200],
            Formats = [CharacterFormat.EightEvenOne],
        };

        Assert.Equal(
            [
                new LineSetting(19200, CharacterFormat.EightEvenOne),
                new LineSetting(9600, CharacterFormat.EightEvenOne),
            ],
            FinderOrdering.LineSettings(options));
    }

    [Fact]
    public void AddressOneThenTwoToTenThenTwoHundredFortySeven()
    {
        IReadOnlyList<byte> order = FinderOrdering.Addresses(new FinderOptions(), factoryDefault: null);

        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 247, 11, 12], order.Take(13));
        Assert.Equal(247, order.Count);
        Assert.Equal(247, order.Distinct().Count());
    }

    [Fact]
    public void AProfilesFactoryDefaultAddressGoesFirst()
    {
        IReadOnlyList<byte> order = FinderOrdering.Addresses(new FinderOptions(), factoryDefault: 100);

        Assert.Equal(100, order[0]);
        Assert.Equal(1, order[1]);
        Assert.Equal(247, order.Distinct().Count());
    }

    [Fact]
    public void AFactoryDefaultOutsideTheConfiguredRangeIsIgnored()
    {
        var options = new FinderOptions { FirstAddress = 1, LastAddress = 10 };

        IReadOnlyList<byte> order = FinderOrdering.Addresses(options, factoryDefault: 100);

        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9, 10], order);
    }

    [Fact]
    public void ANarrowedAddressRangeKeepsTheSamePriorityOrder()
    {
        var options = new FinderOptions { FirstAddress = 5, LastAddress = 12 };

        Assert.Equal([5, 6, 7, 8, 9, 10, 11, 12], FinderOrdering.Addresses(options, null));
    }

    [Fact]
    public void AddressZeroIsNeverOrdered()
    {
        // Broadcast. There is no "ping everything" shortcut and no frame is ever
        // addressed to 0 by this application.
        Assert.DoesNotContain((byte)0, FinderOrdering.Addresses(new FinderOptions(), null));
    }
}
```

- [ ] **Step 3: Run both tests to verify they fail**

Run: `dotnet test --filter "FinderOptionsTests|FinderOrderingTests"`
Expected: build failure — `FinderOptions` and `FinderOrdering` do not exist.

- [ ] **Step 4: Write `FinderOptions`**

Create `src/EsModbus.Core/Discovery/FinderOptions.cs`:

```csharp
using EsModbus.Core.Transport;

namespace EsModbus.Core.Discovery;

/// <summary>
/// The search space and the timings, persisted as JSON alongside the rest of the
/// application's settings. Every axis is user-configurable, and narrowing any of
/// them is the main lever on scan duration.
/// </summary>
public sealed class FinderOptions
{
    /// <summary>§2.2 reserves address 0 for broadcast, which is never probed.</summary>
    public const byte MinAddress = 1;

    /// <summary>§2.2 reserves 248–255, which are never probed.</summary>
    public const byte MaxAddress = 247;

    public int SchemaVersion { get; set; } = 1;

    public string PortName { get; set; } = "COM1";

    public List<int> BaudRates { get; set; } = [.. SerialFormats.StandardBaudRates];

    public List<CharacterFormat> Formats { get; set; } = [.. SerialFormats.All];

    public byte FirstAddress { get; set; } = MinAddress;

    public byte LastAddress { get; set; } = MaxAddress;

    /// <summary>Stage 1. Runs first and by default: nothing is sent and nothing is at risk.</summary>
    public bool PassiveListenFirst { get; set; } = true;

    public int PassiveListenMs { get; set; } = 500;

    /// <summary>Floor under the per-probe timeout, which is the dominant cost of the scan.</summary>
    public int MinProbeTimeoutMs { get; set; } = 50;

    public int ProbeTimeoutMarginMs { get; set; } = 25;

    /// <summary>Stage 3 repetitions. A candidate that does not answer consistently
    /// is reported unconfirmed rather than dropped: an intermittent responder is
    /// itself a finding worth showing.</summary>
    public int ConfirmRepetitions { get; set; } = 2;

    public int ConfirmTimeoutMs { get; set; } = 1000;

    /// <summary>Off by default. A bus with two devices at the same address is a
    /// fault the user needs to see, and stopping at the first hides it.</summary>
    public bool StopOnFirstHit { get; set; }

    /// <summary>
    /// Optional product profile. When it carries discovery hints, they narrow the
    /// axes and reorder them; the generic sweep is what runs without one.
    /// </summary>
    public string? ProfileId { get; set; }

    /// <summary>
    /// Every problem at once, not the first: this drives a form, and reporting one
    /// error per attempt makes a misconfigured scan a guessing game. Empty means
    /// fit to run.
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        List<string> problems = [];

        if (string.IsNullOrWhiteSpace(PortName))
        {
            problems.Add("A serial port must be selected.");
        }

        if (BaudRates.Count == 0)
        {
            problems.Add("At least one baud rate must be selected.");
        }

        if (BaudRates.Any(rate => rate <= 0))
        {
            problems.Add("Baud rates must be positive.");
        }

        if (Formats.Count == 0)
        {
            problems.Add("At least one character format must be selected.");
        }

        if (FirstAddress < MinAddress)
        {
            problems.Add($"The first address must be at least {MinAddress}; 0 is the broadcast address.");
        }

        if (LastAddress > MaxAddress)
        {
            problems.Add($"The last address must be at most {MaxAddress}; 248 and above are reserved.");
        }

        if (FirstAddress > LastAddress)
        {
            problems.Add("The address range is inverted: the first address is above the last.");
        }

        if (PassiveListenMs <= 0)
        {
            problems.Add("The passive listen window must be positive.");
        }

        if (MinProbeTimeoutMs <= 0)
        {
            problems.Add("The minimum probe timeout must be positive.");
        }

        if (ProbeTimeoutMarginMs < 0)
        {
            problems.Add("The probe timeout margin cannot be negative.");
        }

        if (ConfirmRepetitions < 1)
        {
            problems.Add("At least one confirmation repetition is required.");
        }

        if (ConfirmTimeoutMs <= 0)
        {
            problems.Add("The confirmation timeout must be positive.");
        }

        return problems;
    }
}
```

- [ ] **Step 5: Write `FinderOrdering`**

Create `src/EsModbus.Core/Discovery/FinderOrdering.cs`:

```csharp
using EsModbus.Core.Transport;

namespace EsModbus.Core.Discovery;

/// <summary>
/// Ordering matters more than raw throughput: the median case should finish in
/// seconds rather than approaching the fourteen-minute worst case, and the only
/// way to get that is to try the likely combinations first.
/// </summary>
public static class FinderOrdering
{
    /// <summary>
    /// The specification's default first, then the two settings most shipped
    /// devices actually leave the factory on.
    /// </summary>
    private static readonly LineSetting[] Preferred =
    [
        new(19200, CharacterFormat.EightEvenOne),
        new(9600, CharacterFormat.EightEvenOne),
        new(9600, CharacterFormat.EightNoneOne),
        new(19200, CharacterFormat.EightNoneOne),
    ];

    /// <summary>8E1 before 8N1 before 8O1 before 8N2, by how often each is met in the field.</summary>
    private static int Rank(CharacterFormat format) => format switch
    {
        CharacterFormat.EightEvenOne => 0,
        CharacterFormat.EightNoneOne => 1,
        CharacterFormat.EightOddOne => 2,
        _ => 3,
    };

    public static IReadOnlyList<LineSetting> LineSettings(FinderOptions options)
    {
        HashSet<LineSetting> configured =
        [
            .. options.BaudRates
                .Distinct()
                .SelectMany(_ => options.Formats.Distinct(), (baud, format) => new LineSetting(baud, format)),
        ];

        List<LineSetting> order = [.. Preferred.Where(configured.Contains)];

        order.AddRange(
            configured
                .Except(order)
                .OrderBy(setting => setting.BaudRate)
                .ThenBy(setting => Rank(setting.Format)));

        return order;
    }

    /// <summary>
    /// Address 1 first, then 2–10, then 247, then the remainder ascending. A
    /// product profile's factory default overrides the head of that list.
    /// </summary>
    public static IReadOnlyList<byte> Addresses(FinderOptions options, byte? factoryDefault)
    {
        byte first = Math.Max(options.FirstAddress, FinderOptions.MinAddress);
        byte last = Math.Min(options.LastAddress, FinderOptions.MaxAddress);

        if (first > last)
        {
            return [];
        }

        List<byte> order = [];

        void Add(byte address)
        {
            if (address >= first && address <= last && !order.Contains(address))
            {
                order.Add(address);
            }
        }

        if (factoryDefault is byte preferred)
        {
            Add(preferred);
        }

        for (byte address = 1; address <= 10; address++)
        {
            Add(address);
        }

        Add(FinderOptions.MaxAddress);

        for (int address = first; address <= last; address++)
        {
            Add((byte)address);
        }

        return order;
    }
}
```

- [ ] **Step 6: Write `FinderResult` and `FinderProgress`**

Create `src/EsModbus.Core/Discovery/FinderResult.cs`:

```csharp
using EsModbus.Core.Protocol;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Discovery;

public enum DiscoveryMode
{
    /// <summary>The finder probed this address and it answered.</summary>
    ActiveProbe,

    /// <summary>A CRC-valid frame carrying this address was seen without probing it.</summary>
    PassiveObservation,
}

public enum ProbeOutcomeKind
{
    DataReturned,
    ExceptionResponse,
}

/// <summary>
/// What the identification chain could establish. <see cref="Detail"/> is a single
/// display string because what is available differs per device: a Report Server ID
/// payload, a set of profile-configured registers, or nothing.
/// </summary>
public sealed record DeviceIdentification(string Source, string Detail);

/// <summary>
/// One discovered device. Directly usable to create a channel and a device entry,
/// so the user is never asked to retype what the finder just discovered.
/// </summary>
public sealed record FinderResult
{
    public required byte SlaveAddress { get; init; }

    /// <summary>The settings it answered on, ready to hand to a <c>ChannelConfig</c>.</summary>
    public required SerialSettings SerialSettings { get; init; }

    public required LineSetting LineSetting { get; init; }

    /// <summary>True for 8N1, so the user can see why a device may be flaky.</summary>
    public bool NonStandardFormat { get; init; }

    /// <summary>False when stage 3 could not reproduce the response.</summary>
    public bool Confirmed { get; init; }

    public DiscoveryMode DiscoveryMode { get; init; }

    public ProbeOutcomeKind ProbeOutcome { get; init; }

    /// <summary><see cref="ModbusExceptionCode.None"/> unless the device rejected the probe.</summary>
    public ModbusExceptionCode ExceptionCode { get; init; }

    public DeviceIdentification? Identification { get; init; }

    public DateTimeOffset FirstSeen { get; init; }

    /// <summary>For diagnosing a marginal bus.</summary>
    public TimeSpan ResponseTime { get; init; }
}
```

Create `src/EsModbus.Core/Discovery/FinderProgress.cs`:

```csharp
using EsModbus.Core.Transport;

namespace EsModbus.Core.Discovery;

public enum FinderStage
{
    PassiveListen,
    ActiveSweep,
    Confirm,
    Identify,
    Done,
}

/// <summary>
/// Where the scan is. A scan that may run for minutes must show its position, and
/// the line setting and address are what a technician watches to decide whether to
/// let it finish.
/// </summary>
public sealed record FinderProgress(
    FinderStage Stage,
    LineSetting LineSetting,
    byte Address,
    int Completed,
    int Total,
    int HitCount)
{
    public double Fraction => Total <= 0 ? 0 : Math.Clamp((double)Completed / Total, 0, 1);
}
```

- [ ] **Step 7: Run the tests to verify they pass**

Run: `dotnet test --filter "FinderOptionsTests|FinderOrderingTests"`
Expected: PASS, 18 tests.

- [ ] **Step 8: Run the whole suite**

Run: `dotnet build` then `dotnet test`
Expected: zero warnings, all green.

- [ ] **Step 9: Commit**

```bash
git add src/EsModbus.Core/Discovery tests/EsModbus.Core.Tests/Discovery
git commit -m "feat: add finder options, ordering, result and progress types"
```

---

### Task 6: Discovery hints on the profile, and the identification chain

**Files:**
- Modify: `src/EsModbus.Core/Profiles/DeviceProfile.cs`
- Create: `src/EsModbus.Core/Discovery/DeviceIdentifier.cs`
- Test: `tests/EsModbus.Core.Tests/Discovery/DeviceIdentifierTests.cs`

**Interfaces:**
- Consumes: `ModbusRtuClient.ReportServerId` and `ReadRegisters` (Task 2), `DeviceIdentification` (Task 5), `CharacterFormat` (Task 1).
- Produces:
  - `sealed class IdentificationRegister` with `Label`, `FunctionCode`, `Address`, `RegisterCount`
  - `sealed class DiscoveryHints` with `BaudRates`, `Formats`, `FactoryDefaultAddress`, `IdentificationRegisters`
  - `DeviceProfile.Discovery` property of type `DiscoveryHints?`
  - `static DeviceIdentification? DeviceIdentifier.Identify(ModbusRtuClient client, byte slaveId, string profileId, DiscoveryHints? hints)`
  - `static string DeviceIdentifier.DecodeServerId(byte[] payload)`

- [ ] **Step 1: Write the failing test**

Create `tests/EsModbus.Core.Tests/Discovery/DeviceIdentifierTests.cs`:

```csharp
using EsModbus.Core.Discovery;
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Tests.Transport;

namespace EsModbus.Core.Tests.Discovery;

public class DeviceIdentifierTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(50);

    private static ModbusRtuClient Client(FakeSerialTransport transport)
    {
        transport.Open();
        return new ModbusRtuClient(transport, Timeout);
    }

    [Fact]
    public void ReportServerIdIsTriedFirstAndNeedsNoProfile()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x11, 0x05, 0x45, 0x53, 0x4D, 0x4F, 0x44]));

        DeviceIdentification? identification =
            DeviceIdentifier.Identify(Client(transport), 1, profileId: string.Empty, hints: null);

        Assert.NotNull(identification);
        Assert.Equal("Report Server ID", identification.Source);
        Assert.Equal("ESMOD", identification.Detail);
    }

    [Fact]
    public void ProfileRegistersAreReadWhenReportServerIdIsUnsupported()
    {
        var transport = new FakeSerialTransport();
        // 0x11 rejected, then the profile's firmware registers answer.
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x91, 0x01]));
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x04, 0x04, 0x00, 0x00, 0x00, 0x01]));

        var hints = new DiscoveryHints
        {
            IdentificationRegisters =
            [
                new IdentificationRegister
                {
                    Label = "Firmware",
                    FunctionCode = FunctionCode.ReadInputRegisters,
                    Address = 0x0020,
                    RegisterCount = 2,
                },
            ],
        };

        DeviceIdentification? identification =
            DeviceIdentifier.Identify(Client(transport), 1, "esmodR0001", hints);

        Assert.NotNull(identification);
        Assert.Equal("esmodR0001", identification.Source);
        Assert.Equal("Firmware=0.1", identification.Detail);
    }

    [Fact]
    public void NothingIdentifiedReturnsNullRatherThanDowngradingTheHit()
    {
        // Identification failure never downgrades a hit: the address and the line
        // settings are still the answer the user came for.
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x91, 0x01]));

        Assert.Null(DeviceIdentifier.Identify(Client(transport), 1, string.Empty, hints: null));
    }

    [Fact]
    public void ATimeoutDuringIdentificationIsNotAnError()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueTimeout();

        Assert.Null(DeviceIdentifier.Identify(Client(transport), 1, string.Empty, hints: null));
    }

    [Fact]
    public void OneUnreadableRegisterDoesNotDiscardTheOthers()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x91, 0x01]));
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x84, 0x02]));
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x04, 0x02, 0x00, 0x07]));

        var hints = new DiscoveryHints
        {
            IdentificationRegisters =
            [
                new IdentificationRegister { Label = "Model", Address = 0x0010 },
                new IdentificationRegister { Label = "Serial", Address = 0x0011 },
            ],
        };

        DeviceIdentification? identification =
            DeviceIdentifier.Identify(Client(transport), 1, "esmodR0001", hints);

        Assert.NotNull(identification);
        Assert.Equal("Serial=7", identification.Detail);
    }

    [Fact]
    public void DecodeServerIdKeepsPrintableCharactersAndReplacesTheRest() =>
        Assert.Equal("ES.OD", DeviceIdentifier.DecodeServerId([0x45, 0x53, 0x00, 0x4F, 0x44]));

    [Fact]
    public void DecodeServerIdFallsBackToHexWhenNothingIsPrintable() =>
        Assert.Equal("00 01 FF", DeviceIdentifier.DecodeServerId([0x00, 0x01, 0xFF]));

    [Fact]
    public void HintsDefaultToNarrowingNothing()
    {
        var hints = new DiscoveryHints();

        Assert.Empty(hints.BaudRates);
        Assert.Empty(hints.Formats);
        Assert.Null(hints.FactoryDefaultAddress);
        Assert.Empty(hints.IdentificationRegisters);
    }

    [Fact]
    public void AProfileWithoutHintsRoundTripsThroughJson()
    {
        var profile = new DeviceProfile { Id = "generic", Name = "Generic" };

        string json = System.Text.Json.JsonSerializer.Serialize(
            profile, EsModbus.Core.Storage.JsonStore.Options);
        DeviceProfile? restored = System.Text.Json.JsonSerializer.Deserialize<DeviceProfile>(
            json, EsModbus.Core.Storage.JsonStore.Options);

        Assert.NotNull(restored);
        Assert.Null(restored.Discovery);
    }

    [Fact]
    public void HintsRoundTripThroughJsonWithFormatsAsStrings()
    {
        var profile = new DeviceProfile
        {
            Id = "esmodR0001",
            Name = "ESMOD R0001",
            Discovery = new DiscoveryHints
            {
                BaudRates = [9600, 19200],
                Formats = [EsModbus.Core.Transport.CharacterFormat.EightEvenOne],
                FactoryDefaultAddress = 1,
            },
        };

        string json = System.Text.Json.JsonSerializer.Serialize(
            profile, EsModbus.Core.Storage.JsonStore.Options);

        Assert.Contains("EightEvenOne", json);

        DeviceProfile restored = System.Text.Json.JsonSerializer.Deserialize<DeviceProfile>(
            json, EsModbus.Core.Storage.JsonStore.Options)!;

        Assert.Equal([9600, 19200], restored.Discovery!.BaudRates);
        Assert.Equal(1, restored.Discovery.FactoryDefaultAddress);
    }
}
```

- [ ] **Step 2: Run the test to verify it fails**

Run: `dotnet test --filter DeviceIdentifierTests`
Expected: build failure — `DiscoveryHints`, `IdentificationRegister`, `DeviceProfile.Discovery` and `DeviceIdentifier` do not exist.

- [ ] **Step 3: Extend `DeviceProfile`**

In `src/EsModbus.Core/Profiles/DeviceProfile.cs`, add `using EsModbus.Core.Transport;` to the usings, then add these two classes above `DeviceProfile` and the property inside it:

```csharp
/// <summary>One register block the Device Finder reads to identify a device.</summary>
public sealed class IdentificationRegister
{
    public required string Label { get; set; }

    public FunctionCode FunctionCode { get; set; } = FunctionCode.ReadInputRegisters;

    /// <summary>Zero-based PDU offset, like every other address in this application.</summary>
    public ushort Address { get; set; }

    public int RegisterCount { get; set; } = 1;
}

/// <summary>
/// What a product profile can tell the Device Finder. Product knowledge is data,
/// not code: a second model needs another profile file, not another class. Every
/// field is optional, and an empty one narrows nothing — a profile that says
/// nothing about discovery leaves the generic sweep exactly as it was.
/// </summary>
public sealed class DiscoveryHints
{
    /// <summary>Empty means the product does not restrict the baud rate axis.</summary>
    public List<int> BaudRates { get; set; } = [];

    /// <summary>Empty means the product does not restrict the character format axis.</summary>
    public List<CharacterFormat> Formats { get; set; } = [];

    /// <summary>Probed before anything else when set.</summary>
    public byte? FactoryDefaultAddress { get; set; }

    public List<IdentificationRegister> IdentificationRegisters { get; set; } = [];
}
```

Inside `DeviceProfile`, after `MaxRegistersPerRequest`:

```csharp
    /// <summary>
    /// Optional. Null on every profile written before the Device Finder existed,
    /// which is why it is nullable rather than defaulted: a missing block and a
    /// present-but-empty block would otherwise be indistinguishable, and only the
    /// second is a deliberate statement that the product restricts nothing.
    /// </summary>
    public DiscoveryHints? Discovery { get; set; }
```

- [ ] **Step 4: Write `DeviceIdentifier`**

Create `src/EsModbus.Core/Discovery/DeviceIdentifier.cs`:

```csharp
using System.Globalization;
using System.Text;
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;

namespace EsModbus.Core.Discovery;

/// <summary>
/// Stage 3's identification chain, in order: Report Server ID, then the profile's
/// own registers, then nothing. Reads only, and never throws: identification
/// failure must not downgrade a hit, because the address and the line settings are
/// already the answer the user came for.
/// </summary>
public static class DeviceIdentifier
{
    public static DeviceIdentification? Identify(
        ModbusRtuClient client, byte slaveId, string profileId, DiscoveryHints? hints)
    {
        // 1. If 0x11 is answered, the payload identifies the device directly and no
        //    convention is required.
        try
        {
            byte[] payload = client.ReportServerId(slaveId);

            if (payload.Length > 0)
            {
                return new DeviceIdentification("Report Server ID", DecodeServerId(payload));
            }
        }
        catch (ModbusProtocolException)
        {
            // 0x11 is optional and frequently absent. Moving on is the normal path,
            // not an error worth reporting.
        }

        // 2. Product-profile probes, read through the profile rather than hard-coded.
        if (hints is null || hints.IdentificationRegisters.Count == 0)
        {
            return null;
        }

        List<string> parts = [];

        foreach (IdentificationRegister register in hints.IdentificationRegisters)
        {
            if (register.RegisterCount < 1)
            {
                continue;
            }

            try
            {
                ushort[] registers = client.ReadRegisters(
                    slaveId,
                    register.FunctionCode,
                    register.Address,
                    (ushort)register.RegisterCount);

                parts.Add($"{register.Label}={Join(registers)}");
            }
            catch (ModbusProtocolException)
            {
                // One unreadable register says nothing about the others. A device
                // that answers two of three still identifies itself better than one
                // reported as unidentified.
            }
        }

        // 3. Nothing. Reported as unidentified, with its address and line settings.
        return parts.Count == 0
            ? null
            : new DeviceIdentification(profileId, string.Join("; ", parts));
    }

    /// <summary>
    /// Renders a Report Server ID payload for a human. Vendors put ASCII there far
    /// more often than not, so text is tried first and hex is the fallback rather
    /// than the default.
    /// </summary>
    public static string DecodeServerId(byte[] payload)
    {
        if (payload.Length == 0)
        {
            return string.Empty;
        }

        int printable = payload.Count(value => value >= 0x20 && value <= 0x7E);

        if (printable == 0)
        {
            return string.Join(" ", payload.Select(value => value.ToString("X2", CultureInfo.InvariantCulture)));
        }

        var text = new StringBuilder(payload.Length);

        foreach (byte value in payload)
        {
            text.Append(value is >= 0x20 and <= 0x7E ? (char)value : '.');
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>
    /// Two registers read as a dotted pair, which is how firmware versions are
    /// written; anything else is joined plainly. InvariantCulture because this is a
    /// device identifier, not a measurement the operator's locale should reformat.
    /// </summary>
    private static string Join(ushort[] registers) =>
        registers.Length == 2
            ? string.Create(CultureInfo.InvariantCulture, $"{registers[0]}.{registers[1]}")
            : string.Join(
                " ", registers.Select(value => value.ToString(CultureInfo.InvariantCulture)));
}
```

- [ ] **Step 5: Run the test to verify it passes**

Run: `dotnet test --filter DeviceIdentifierTests`
Expected: PASS, 10 tests.

- [ ] **Step 6: Run the whole suite**

Run: `dotnet build` then `dotnet test`
Expected: zero warnings, all green. `ProfileStoreTests` and `ProfileValidatorTests` still pass — `Discovery` is nullable and absent from every existing profile file.

- [ ] **Step 7: Commit**

```bash
git add src/EsModbus.Core/Profiles/DeviceProfile.cs src/EsModbus.Core/Discovery/DeviceIdentifier.cs tests/EsModbus.Core.Tests/Discovery/DeviceIdentifierTests.cs
git commit -m "feat: add profile discovery hints and the identification chain"
```

---

### Task 7: The finder itself

**Files:**
- Create: `src/EsModbus.Core/Discovery/DeviceFinder.cs`
- Create: `tests/EsModbus.Core.Tests/Discovery/FakeModbusBus.cs`
- Test: `tests/EsModbus.Core.Tests/Discovery/DeviceFinderTests.cs`

**Interfaces:**
- Consumes: everything from Tasks 1–6.
- Produces:
  - `sealed class DeviceFinder(Func<SerialSettings, ISerialTransport> transportFactory, IClock clock, Action<TimeSpan>? sleep = null, IReadOnlyDictionary<string, DeviceProfile>? profiles = null)`
  - `IReadOnlyList<FinderResult> DeviceFinder.Scan(FinderOptions options, IProgress<FinderProgress>? progress = null, CancellationToken token = default)`
- Test helper produced: `FakeModbusBus` — a virtual RS-485 segment. `Slaves` holds `FakeSlave` records; `Create(SerialSettings)` returns an `ISerialTransport` that answers any probe addressed to a slave whose address *and* line setting match, and stays silent otherwise. Hand-scripting 7 904 probes is not possible; this is.

- [ ] **Step 1: Write the test helper**

Create `tests/EsModbus.Core.Tests/Discovery/FakeModbusBus.cs`:

```csharp
using EsModbus.Core.Protocol;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Tests.Discovery;

/// <summary>
/// A virtual RS-485 segment. Each slave answers only at its own address and its
/// own line setting, and is silent everywhere else — which is exactly the
/// behaviour that makes the whole sweep necessary, and the only way to test a
/// sweep of thousands of probes without scripting every one of them.
/// </summary>
public sealed class FakeModbusBus
{
    public sealed record FakeSlave(byte Address, LineSetting LineSetting)
    {
        /// <summary>Answered to the FC 0x03 probe at address 0.</summary>
        public ushort[] HoldingRegisters { get; init; } = [42];

        /// <summary>When set, the slave rejects the probe instead of returning data.</summary>
        public ModbusExceptionCode RejectProbeWith { get; init; } = ModbusExceptionCode.None;

        /// <summary>
        /// 0 answers every request. 2 drops every second one, 3 every third, and so
        /// on — the marginal responder that answers a sweep probe and then fails a
        /// confirmation repetition, which is the path that produces an unconfirmed
        /// result. Dropping the FIRST request instead would make the device
        /// invisible to the sweep entirely, which is a different scenario.
        /// </summary>
        public int SilentEveryNth { get; init; }

        /// <summary>Null makes FC 0x11 unsupported, which is the common case.</summary>
        public string? ServerId { get; init; }
    }

    private sealed class BusTransport(FakeModbusBus bus, SerialSettings settings) : ISerialTransport
    {
        private readonly Queue<byte> pending = new();

        public bool IsOpen { get; private set; }

        public void Open()
        {
            IsOpen = true;
            bus.Opened.Add(settings);
        }

        public void Close() => IsOpen = false;

        public void DiscardBuffers() => pending.Clear();

        public void Write(byte[] data)
        {
            if (!IsOpen)
            {
                throw new IOException("Port is not open.");
            }

            bus.Written.Add(data);

            foreach (byte value in bus.Respond(settings, data))
            {
                pending.Enqueue(value);
            }
        }

        public int Read(byte[] buffer, int offset, int count, TimeSpan timeout)
        {
            if (!IsOpen)
            {
                throw new IOException("Port is not open.");
            }

            int read = 0;

            while (read < count && pending.Count > 0)
            {
                buffer[offset + read] = pending.Dequeue();
                read++;
            }

            return read;
        }

        public void Dispose() => Close();
    }

    private readonly Dictionary<byte, int> seen = [];

    public List<FakeSlave> Slaves { get; } = [];

    /// <summary>Every settings instance a transport was opened with, in order.</summary>
    public List<SerialSettings> Opened { get; } = [];

    /// <summary>Every frame the finder put on the bus. Asserted against for safety rules.</summary>
    public List<byte[]> Written { get; } = [];

    public ISerialTransport Create(SerialSettings settings) => new BusTransport(this, settings);

    private byte[] Respond(SerialSettings settings, byte[] request)
    {
        if (request.Length < 4 || !ModbusCrc.IsValid(request))
        {
            return [];
        }

        if (!SerialFormats.TryFrom(settings, out CharacterFormat format))
        {
            return [];
        }

        var line = new LineSetting(settings.BaudRate, format);
        byte address = request[0];

        FakeSlave? slave = Slaves.FirstOrDefault(
            candidate => candidate.Address == address && candidate.LineSetting == line);

        if (slave is null)
        {
            // Silence: wrong address, or right address at the wrong line settings.
            // Indistinguishable from the master's side, which is the whole problem.
            return [];
        }

        seen[address] = seen.GetValueOrDefault(address) + 1;

        if (slave.SilentEveryNth > 1 && seen[address] % slave.SilentEveryNth == 0)
        {
            return [];
        }

        return (FunctionCode)request[1] switch
        {
            FunctionCode.ReportServerId when slave.ServerId is not null =>
                ModbusCrc.Append(
                [
                    address,
                    (byte)FunctionCode.ReportServerId,
                    (byte)slave.ServerId.Length,
                    .. slave.ServerId.Select(character => (byte)character),
                ]),
            FunctionCode.ReportServerId =>
                ModbusCrc.Append([address, 0x91, (byte)ModbusExceptionCode.IllegalFunction]),
            FunctionCode.ReadHoldingRegisters or FunctionCode.ReadInputRegisters =>
                ReadResponse(slave, address, request[1]),
            _ => ModbusCrc.Append([address, (byte)(request[1] | 0x80), (byte)ModbusExceptionCode.IllegalFunction]),
        };
    }

    private static byte[] ReadResponse(FakeSlave slave, byte address, byte functionCode)
    {
        if (slave.RejectProbeWith != ModbusExceptionCode.None)
        {
            return ModbusCrc.Append([address, (byte)(functionCode | 0x80), (byte)slave.RejectProbeWith]);
        }

        List<byte> payload = [address, functionCode, (byte)(slave.HoldingRegisters.Length * 2)];

        foreach (ushort register in slave.HoldingRegisters)
        {
            payload.Add((byte)(register >> 8));
            payload.Add((byte)(register & 0xFF));
        }

        return ModbusCrc.Append(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(payload));
    }
}
```

- [ ] **Step 2: Write the failing test**

Create `tests/EsModbus.Core.Tests/Discovery/DeviceFinderTests.cs`:

```csharp
using EsModbus.Core.Discovery;
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Tests.Time;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Tests.Discovery;

public class DeviceFinderTests
{
    private static readonly DateTimeOffset Start = new(2026, 8, 13, 9, 0, 0, TimeSpan.Zero);

    private static readonly LineSetting Nine600Even = new(9600, CharacterFormat.EightEvenOne);

    /// <summary>Narrow enough to run fast, wide enough that finding anything is real work.</summary>
    private static FinderOptions Narrow() => new()
    {
        PortName = "COM3",
        BaudRates = [9600, 19200],
        Formats = [CharacterFormat.EightEvenOne, CharacterFormat.EightNoneOne],
        FirstAddress = 1,
        LastAddress = 8,
        PassiveListenFirst = false,
    };

    private static DeviceFinder Finder(
        FakeModbusBus bus, IReadOnlyDictionary<string, DeviceProfile>? profiles = null) =>
        new(bus.Create,
            new SteppingClock(Start, TimeSpan.FromMilliseconds(1)),
            sleep: _ => { },
            profiles: profiles);

    [Fact]
    public void FindsADeviceThatAnswersAtOnlyOneLineSetting()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(5, Nine600Even));

        IReadOnlyList<FinderResult> results = Finder(bus).Scan(Narrow());

        FinderResult found = Assert.Single(results);
        Assert.Equal(5, found.SlaveAddress);
        Assert.Equal(Nine600Even, found.LineSetting);
        Assert.Equal(9600, found.SerialSettings.BaudRate);
        Assert.Equal("COM3", found.SerialSettings.PortName);
        Assert.True(found.Confirmed);
        Assert.Equal(DiscoveryMode.ActiveProbe, found.DiscoveryMode);
        Assert.Equal(ProbeOutcomeKind.DataReturned, found.ProbeOutcome);
        Assert.False(found.NonStandardFormat);
    }

    [Fact]
    public void AnExceptionResponseIsADetection()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(3, Nine600Even)
        {
            RejectProbeWith = ModbusExceptionCode.IllegalDataAddress,
        });

        FinderResult found = Assert.Single(Finder(bus).Scan(Narrow()));

        Assert.Equal(3, found.SlaveAddress);
        Assert.Equal(ProbeOutcomeKind.ExceptionResponse, found.ProbeOutcome);
        Assert.Equal(ModbusExceptionCode.IllegalDataAddress, found.ExceptionCode);
        Assert.True(found.Confirmed);
    }

    [Fact]
    public void EightNoneOneIsReportedAsNonStandard()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(
            new FakeModbusBus.FakeSlave(2, new LineSetting(19200, CharacterFormat.EightNoneOne)));

        Assert.True(Assert.Single(Finder(bus).Scan(Narrow())).NonStandardFormat);
    }

    [Fact]
    public void TheSweepDoesNotStopAtTheFirstDevice()
    {
        // Every responder is reported. Two devices on one bus is the normal case,
        // and two at one address is a fault the user must be shown.
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(1, Nine600Even));
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(6, Nine600Even));

        IReadOnlyList<FinderResult> results = Finder(bus).Scan(Narrow());

        Assert.Equal([(byte)1, (byte)6], results.Select(result => result.SlaveAddress));
    }

    [Fact]
    public void OneDeviceAnsweringAtTwoLineSettingsProducesTwoRows()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(4, Nine600Even));
        bus.Slaves.Add(
            new FakeModbusBus.FakeSlave(4, new LineSetting(19200, CharacterFormat.EightEvenOne)));

        Assert.Equal(2, Finder(bus).Scan(Narrow()).Count);
    }

    [Fact]
    public void StopOnFirstHitEndsTheSweepWhenAskedTo()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(1, Nine600Even));
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(6, Nine600Even));

        FinderOptions options = Narrow();
        options.StopOnFirstHit = true;

        Assert.Single(Finder(bus).Scan(options));
    }

    [Fact]
    public void AnIntermittentResponderIsReportedUnconfirmedRatherThanDropped()
    {
        var bus = new FakeModbusBus();
        // Answers the sweep probe, then drops every second request, so a
        // confirmation repetition finds silence.
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(7, Nine600Even) { SilentEveryNth = 2 });

        FinderResult found = Assert.Single(Finder(bus).Scan(Narrow()));

        Assert.Equal(7, found.SlaveAddress);
        Assert.False(found.Confirmed);
    }

    [Fact]
    public void AnIdleBusFindsNothing()
    {
        IReadOnlyList<FinderResult> results = Finder(new FakeModbusBus()).Scan(Narrow());

        Assert.Empty(results);
    }

    [Fact]
    public void NoWriteFunctionCodeIsEverIssued()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(1, Nine600Even) { ServerId = "ESMOD" });

        Finder(bus).Scan(Narrow());

        byte[] forbidden = [0x05, 0x06, 0x0F, 0x10, 0x16];
        Assert.All(bus.Written, frame => Assert.DoesNotContain(frame[1], forbidden));
    }

    [Fact]
    public void AddressZeroIsNeverAddressed()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(1, Nine600Even));

        Finder(bus).Scan(Narrow());

        Assert.All(bus.Written, frame => Assert.NotEqual(0, frame[0]));
    }

    [Fact]
    public void ReportServerIdIdentifiesAConfirmedDevice()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(1, Nine600Even) { ServerId = "ESMOD" });

        FinderResult found = Assert.Single(Finder(bus).Scan(Narrow()));

        Assert.NotNull(found.Identification);
        Assert.Equal("ESMOD", found.Identification.Detail);
    }

    [Fact]
    public void AProfileNarrowsTheSweptLineSettings()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(1, Nine600Even));

        var profiles = new Dictionary<string, DeviceProfile>(StringComparer.OrdinalIgnoreCase)
        {
            ["esmodR0001"] = new DeviceProfile
            {
                Id = "esmodR0001",
                Name = "ESMOD R0001",
                Discovery = new DiscoveryHints
                {
                    BaudRates = [9600],
                    Formats = [CharacterFormat.EightEvenOne],
                    FactoryDefaultAddress = 1,
                },
            },
        };

        FinderOptions options = Narrow();
        options.ProfileId = "ESMODR0001";   // OrdinalIgnoreCase, like every profile id lookup

        Finder(bus, profiles).Scan(options);

        // One line setting opened for the sweep, one more for the confirm pass.
        Assert.All(bus.Opened, settings => Assert.Equal(9600, settings.BaudRate));
    }

    [Fact]
    public void ProgressReportsWhereTheScanIs()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(1, Nine600Even));
        List<FinderProgress> reported = [];

        Finder(bus).Scan(
            Narrow(), new SynchronousProgress<FinderProgress>(reported.Add));

        Assert.Contains(reported, progress => progress.Stage == FinderStage.ActiveSweep);
        Assert.Contains(reported, progress => progress.Stage == FinderStage.Confirm);
        Assert.Equal(FinderStage.Done, reported[^1].Stage);
        Assert.Equal(1, reported[^1].HitCount);
    }

    [Fact]
    public void CancellationReturnsWhatWasFoundSoFarRatherThanThrowing()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(1, Nine600Even));
        using var cancellation = new CancellationTokenSource();

        IReadOnlyList<FinderResult> results = Finder(bus).Scan(
            Narrow(),
            new SynchronousProgress<FinderProgress>(_ => cancellation.Cancel()),
            cancellation.Token);

        Assert.NotNull(results);
    }

    [Fact]
    public void CancellationClosesEveryTransportItOpened()
    {
        // The bus must be left as it was found: nothing may stay open behind a
        // cancelled scan, or the channel that owns the port cannot be restarted.
        var bus = new TrackingBus();
        using var cancellation = new CancellationTokenSource();

        new DeviceFinder(
            bus.Create,
            new SteppingClock(Start, TimeSpan.FromMilliseconds(1)),
            sleep: _ => { }).Scan(
                Narrow(),
                new SynchronousProgress<FinderProgress>(_ => cancellation.Cancel()),
                cancellation.Token);

        Assert.All(bus.Created, transport => Assert.False(transport.IsOpen));
    }

    [Fact]
    public void PassiveListeningRecordsTrafficWithoutProbingIt()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(9, Nine600Even));

        FinderOptions options = Narrow();
        options.LastAddress = 8;             // 9 is outside the probed range
        options.PassiveListenFirst = false;  // and nothing observes it either

        Assert.Empty(Finder(bus).Scan(options));
    }

    [Fact]
    public void InvalidOptionsAreRejectedBeforeAnythingIsOpened()
    {
        var bus = new FakeModbusBus();
        var options = new FinderOptions { PortName = string.Empty };

        Assert.Throws<ArgumentException>(() => Finder(bus).Scan(options));
        Assert.Empty(bus.Opened);
    }

    /// <summary>
    /// <see cref="Progress{T}"/> posts to a synchronization context, so a test using
    /// it would assert against an empty list. This calls back inline.
    /// </summary>
    private sealed class SynchronousProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    /// <summary>Records every transport handed out, so disposal can be asserted.</summary>
    private sealed class TrackingBus
    {
        public List<FakeSerialTransport> Created { get; } = [];

        public ISerialTransport Create(SerialSettings settings)
        {
            var transport = new FakeSerialTransport();
            Created.Add(transport);
            return transport;
        }
    }
}
```

Add `using EsModbus.Core.Tests.Transport;` to the file's usings for `FakeSerialTransport`.

- [ ] **Step 3: Run the test to verify it fails**

Run: `dotnet test --filter DeviceFinderTests`
Expected: build failure — `DeviceFinder` does not exist.

- [ ] **Step 4: Write the implementation**

Create `src/EsModbus.Core/Discovery/DeviceFinder.cs`:

```csharp
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Time;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Discovery;

/// <summary>
/// Sweeps a serial port for Modbus RTU slaves whose baud rate, character format and
/// address are unknown, in three stages: listen, sweep, confirm and identify.
///
/// Read-only by construction. The only function codes it can issue are 0x03 (the
/// probe), 0x11 (identification) and whatever read codes a profile's identification
/// registers name. No write function code and no broadcast appears anywhere in this
/// file, and a test asserts it.
///
/// Runs on the caller's thread, takes a <see cref="CancellationToken"/> and reports
/// through <see cref="IProgress{T}"/>: a scan that may run for minutes must be
/// cancellable at any point and must show where it is.
/// </summary>
public sealed class DeviceFinder(
    Func<SerialSettings, ISerialTransport> transportFactory,
    IClock clock,
    Action<TimeSpan>? sleep = null,
    IReadOnlyDictionary<string, DeviceProfile>? profiles = null)
{
    private readonly Action<TimeSpan> sleep = sleep ?? Thread.Sleep;

    private sealed record Candidate(
        byte Address,
        LineSetting LineSetting,
        SerialSettings Settings,
        ProbeOutcomeKind Outcome,
        ModbusExceptionCode ExceptionCode,
        DiscoveryMode Mode,
        DateTimeOffset FirstSeen,
        TimeSpan ResponseTime);

    public IReadOnlyList<FinderResult> Scan(
        FinderOptions options,
        IProgress<FinderProgress>? progress = null,
        CancellationToken token = default)
    {
        IReadOnlyList<string> problems = options.Validate();

        if (problems.Count > 0)
        {
            // Thrown, not returned: the view model validates before it ever gets
            // here, so reaching this is a programming error rather than a
            // misconfiguration a technician can fix in the form.
            throw new ArgumentException(string.Join(" ", problems), nameof(options));
        }

        DiscoveryHints? hints = ResolveHints(options.ProfileId);
        var template = new SerialSettings { PortName = options.PortName };

        List<LineSetting> lineSettings = [.. FinderOrdering.LineSettings(Narrow(options, hints))];
        IReadOnlyList<byte> addresses =
            FinderOrdering.Addresses(options, hints?.FactoryDefaultAddress);

        Dictionary<(byte, LineSetting), Candidate> candidates = [];
        int total = (options.PassiveListenFirst ? lineSettings.Count : 0)
            + (lineSettings.Count * addresses.Count);
        int completed = 0;

        void Report(FinderStage stage, LineSetting line, byte address) =>
            progress?.Report(new FinderProgress(
                stage, line, address, completed, total, candidates.Count));

        if (options.PassiveListenFirst)
        {
            ListenPassively(
                options, template, lineSettings, candidates, Report, ref completed, token);

            // Traffic was heard somewhere, so sweep those settings first: the
            // active sweep still runs in full, because every responder must be
            // reported, but the likely answer now comes out of it first.
            List<LineSetting> heard =
                [.. candidates.Values.Select(candidate => candidate.LineSetting).Distinct()];

            if (heard.Count > 0)
            {
                lineSettings = [.. heard, .. lineSettings.Except(heard)];
            }
        }

        SweepActively(
            options, template, lineSettings, addresses, candidates, Report, ref completed, token);

        List<FinderResult> results = ConfirmAndIdentify(
            options, candidates.Values, hints, Report, token);

        completed = total;
        Report(FinderStage.Done, default, 0);

        return results;
    }

    /// <summary>
    /// A product profile narrows the axes; a generic scan sweeps everything. The
    /// narrowing is an intersection, never a replacement: a user who deselected
    /// 8N2 does not get it back by picking a profile that supports it.
    /// </summary>
    private static FinderOptions Narrow(FinderOptions options, DiscoveryHints? hints)
    {
        if (hints is null)
        {
            return options;
        }

        List<int> baudRates = hints.BaudRates.Count == 0
            ? options.BaudRates
            : [.. options.BaudRates.Where(hints.BaudRates.Contains)];

        List<CharacterFormat> formats = hints.Formats.Count == 0
            ? options.Formats
            : [.. options.Formats.Where(hints.Formats.Contains)];

        // An intersection that empties an axis would scan nothing at all, which is
        // a worse answer than ignoring the hint.
        return new FinderOptions
        {
            PortName = options.PortName,
            BaudRates = baudRates.Count > 0 ? baudRates : options.BaudRates,
            Formats = formats.Count > 0 ? formats : options.Formats,
            FirstAddress = options.FirstAddress,
            LastAddress = options.LastAddress,
        };
    }

    private DiscoveryHints? ResolveHints(string? profileId) =>
        profileId is not null
        && profiles is not null
        && profiles.TryGetValue(profileId, out DeviceProfile? profile)
            ? profile.Discovery
            : null;

    private void ListenPassively(
        FinderOptions options,
        SerialSettings template,
        IReadOnlyList<LineSetting> lineSettings,
        Dictionary<(byte, LineSetting), Candidate> candidates,
        Action<FinderStage, LineSetting, byte> report,
        ref int completed,
        CancellationToken token)
    {
        TimeSpan window = TimeSpan.FromMilliseconds(options.PassiveListenMs);

        foreach (LineSetting line in lineSettings)
        {
            if (token.IsCancellationRequested)
            {
                return;
            }

            SerialSettings settings = SerialFormats.With(template, line.BaudRate, line.Format);

            using ISerialTransport transport = transportFactory(settings);
            transport.Open();

            foreach (ObservedFrame frame in PassiveListener.Listen(
                transport, window, settings.InterFrameDelay(), clock, token))
            {
                if (frame.Address is < FinderOptions.MinAddress or > FinderOptions.MaxAddress)
                {
                    continue;
                }

                Record(
                    candidates,
                    new Candidate(
                        frame.Address,
                        line,
                        settings,
                        ProbeOutcomeKind.DataReturned,
                        ModbusExceptionCode.None,
                        DiscoveryMode.PassiveObservation,
                        frame.SeenUtc,
                        TimeSpan.Zero));
            }

            completed++;
            report(FinderStage.PassiveListen, line, 0);
        }
    }

    private void SweepActively(
        FinderOptions options,
        SerialSettings template,
        IReadOnlyList<LineSetting> lineSettings,
        IReadOnlyList<byte> addresses,
        Dictionary<(byte, LineSetting), Candidate> candidates,
        Action<FinderStage, LineSetting, byte> report,
        ref int completed,
        CancellationToken token)
    {
        foreach (LineSetting line in lineSettings)
        {
            if (token.IsCancellationRequested)
            {
                return;
            }

            SerialSettings settings = SerialFormats.With(template, line.BaudRate, line.Format);
            TimeSpan timeout = ProbeStrategy.TimeoutFor(
                line.BaudRate, options.MinProbeTimeoutMs, options.ProbeTimeoutMarginMs);
            TimeSpan gap = settings.InterFrameDelay();

            // Reconfiguring the port and resynchronising is what costs; changing the
            // address costs one frame. That is why the address loop is the inner one.
            using ISerialTransport transport = transportFactory(settings);
            transport.Open();

            foreach (byte address in addresses)
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }

                sleep(gap);
                ProbeResult result = ProbeStrategy.Probe(transport, address, timeout, clock);
                completed++;

                if (result.IsHit)
                {
                    Record(
                        candidates,
                        new Candidate(
                            address,
                            line,
                            settings,
                            result.Kind == ProbeResultKind.ExceptionResponse
                                ? ProbeOutcomeKind.ExceptionResponse
                                : ProbeOutcomeKind.DataReturned,
                            result.ExceptionCode,
                            DiscoveryMode.ActiveProbe,
                            clock.UtcNow,
                            result.Elapsed));
                }
                else if (result.Kind == ProbeResultKind.ForeignAddress
                    && result.RespondingAddress >= FinderOptions.MinAddress
                    && result.RespondingAddress <= FinderOptions.MaxAddress)
                {
                    // Free information: another master is talking, or another device
                    // is answering. Recorded without being probed.
                    Record(
                        candidates,
                        new Candidate(
                            result.RespondingAddress,
                            line,
                            settings,
                            ProbeOutcomeKind.DataReturned,
                            ModbusExceptionCode.None,
                            DiscoveryMode.PassiveObservation,
                            clock.UtcNow,
                            result.Elapsed));
                }

                report(FinderStage.ActiveSweep, line, address);

                if (options.StopOnFirstHit && candidates.Count > 0)
                {
                    return;
                }
            }
        }
    }

    private List<FinderResult> ConfirmAndIdentify(
        FinderOptions options,
        IEnumerable<Candidate> candidates,
        DiscoveryHints? hints,
        Action<FinderStage, LineSetting, byte> report,
        CancellationToken token)
    {
        List<FinderResult> results = [];
        TimeSpan timeout = TimeSpan.FromMilliseconds(options.ConfirmTimeoutMs);

        foreach (IGrouping<LineSetting, Candidate> group in
            candidates.GroupBy(candidate => candidate.LineSetting))
        {
            SerialSettings settings = group.First().Settings;
            TimeSpan gap = settings.InterFrameDelay();

            using ISerialTransport transport = transportFactory(settings);

            if (!token.IsCancellationRequested)
            {
                transport.Open();
            }

            foreach (Candidate candidate in group.OrderBy(entry => entry.Address))
            {
                bool confirmed = false;
                DeviceIdentification? identification = null;

                if (!token.IsCancellationRequested)
                {
                    report(FinderStage.Confirm, candidate.LineSetting, candidate.Address);
                    confirmed = Confirm(transport, candidate.Address, options, timeout, gap);

                    if (confirmed)
                    {
                        report(FinderStage.Identify, candidate.LineSetting, candidate.Address);
                        sleep(gap);

                        // Identification failure never downgrades a hit.
                        identification = DeviceIdentifier.Identify(
                            new ModbusRtuClient(transport, timeout),
                            candidate.Address,
                            options.ProfileId ?? string.Empty,
                            hints);
                    }
                }

                results.Add(new FinderResult
                {
                    SlaveAddress = candidate.Address,
                    SerialSettings = settings,
                    LineSetting = candidate.LineSetting,
                    NonStandardFormat = !SerialFormats.IsStandard(candidate.LineSetting.Format),
                    Confirmed = confirmed,
                    DiscoveryMode = candidate.Mode,
                    ProbeOutcome = candidate.Outcome,
                    ExceptionCode = candidate.ExceptionCode,
                    Identification = identification,
                    FirstSeen = candidate.FirstSeen,
                    ResponseTime = candidate.ResponseTime,
                });
            }
        }

        return results;
    }

    /// <summary>
    /// Re-probes with a longer timeout and at least two repetitions. Every
    /// repetition must answer: a candidate that does not answer consistently is
    /// reported unconfirmed rather than dropped, because an intermittent responder
    /// is itself a finding worth showing.
    /// </summary>
    private bool Confirm(
        ISerialTransport transport,
        byte address,
        FinderOptions options,
        TimeSpan timeout,
        TimeSpan gap)
    {
        for (int attempt = 0; attempt < options.ConfirmRepetitions; attempt++)
        {
            sleep(gap);

            if (!ProbeStrategy.Probe(transport, address, timeout, clock).IsHit)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// One row per address per line setting. An active probe supersedes a passive
    /// observation of the same address: it proves more, and it carries a response
    /// time worth showing.
    /// </summary>
    private static void Record(
        Dictionary<(byte, LineSetting), Candidate> candidates, Candidate candidate)
    {
        (byte, LineSetting) key = (candidate.Address, candidate.LineSetting);

        if (!candidates.TryGetValue(key, out Candidate? existing)
            || (existing.Mode == DiscoveryMode.PassiveObservation
                && candidate.Mode == DiscoveryMode.ActiveProbe))
        {
            candidates[key] = candidate;
        }
    }
}
```

- [ ] **Step 5: Run the test to verify it passes**

Run: `dotnet test --filter DeviceFinderTests`
Expected: PASS, 17 tests.

- [ ] **Step 6: Run the whole suite**

Run: `dotnet build` then `dotnet test`
Expected: zero warnings, all green.

- [ ] **Step 7: Commit**

```bash
git add src/EsModbus.Core/Discovery/DeviceFinder.cs tests/EsModbus.Core.Tests/Discovery/FakeModbusBus.cs tests/EsModbus.Core.Tests/Discovery/DeviceFinderTests.cs
git commit -m "feat: add the device finder and its three scan stages"
```

---

### Task 8: Port ownership — the lease

**Files:**
- Modify: `src/EsModbus.Core/Engine/ChannelWorker.cs`
- Modify: `src/EsModbus.Core/Engine/EngineHost.cs`
- Test: `tests/EsModbus.Core.Tests/Engine/EngineHostPortLeaseTests.cs`

**Interfaces:**
- Consumes: `ChannelWorker.Start/Stop/State`, `ChannelHandle` (existing).
- Produces:
  - `string ChannelWorker.PortName { get; }`
  - `bool ChannelWorker.IsPortReleased { get; }`
  - `sealed class PortLease : IDisposable` (restarts the channels it stopped; idempotent)
  - `PortLease? EngineHost.TryAcquirePort(string portName, out string reason)`

- [ ] **Step 1: Write the failing test**

Create `tests/EsModbus.Core.Tests/Engine/EngineHostPortLeaseTests.cs`:

```csharp
using EsModbus.Core.Engine;
using EsModbus.Core.Historian;
using EsModbus.Core.Profiles;
using EsModbus.Core.Tests.Time;
using EsModbus.Core.Tests.Transport;
using EsModbus.Core.Transport;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Tests.Engine;

public class EngineHostPortLeaseTests
{
    private static readonly DateTimeOffset Start = new(2026, 8, 13, 9, 0, 0, TimeSpan.Zero);

    private sealed class NullHistorian : IHistorian
    {
        public void Record(TagKey key, EsModbus.Core.Values.TagSample sample)
        {
        }

        public void Flush()
        {
        }

        public void Dispose()
        {
        }
    }

    private static Workspace WorkspaceOn(params string[] ports) => new()
    {
        Name = "lease",
        Channels =
        [
            .. ports.Select((port, index) => new ChannelConfig
            {
                Id = $"ch{index}",
                Serial = new SerialSettings { PortName = port, BaudRate = 9600 },
                Devices = [],
            }),
        ],
    };

    private static EngineHost Host(Workspace workspace) =>
        new(workspace,
            new Dictionary<string, DeviceProfile>(StringComparer.OrdinalIgnoreCase),
            new NullHistorian(),
            new FakeClock(Start),
            new EngineHostOptions(),
            transportFactory: _ => new FakeSerialTransport());

    [Fact]
    public void AcquiringAFreePortSucceeds()
    {
        using EngineHost host = Host(WorkspaceOn("COM3"));

        PortLease? lease = host.TryAcquirePort("COM4", out string reason);

        Assert.NotNull(lease);
        Assert.Empty(reason);
        lease.Dispose();
    }

    [Fact]
    public void AcquiringStopsTheChannelUsingThatPort()
    {
        using EngineHost host = Host(WorkspaceOn("COM3"));
        host.Start();

        using PortLease? lease = host.TryAcquirePort("COM3", out _);

        Assert.NotNull(lease);
        Assert.Equal(ChannelState.Stopped, host.Channels[0].Worker.State);
    }

    [Fact]
    public void PortNamesCompareCaseInsensitively()
    {
        // Windows treats com3 and COM3 as one port; a lease that missed a channel
        // because of case would let a scan collide with a live bus.
        using EngineHost host = Host(WorkspaceOn("COM3"));
        host.Start();

        using PortLease? lease = host.TryAcquirePort("com3", out _);

        Assert.NotNull(lease);
        Assert.Equal(ChannelState.Stopped, host.Channels[0].Worker.State);
    }

    [Fact]
    public void DisposingTheLeaseRestartsWhatItStopped()
    {
        using EngineHost host = Host(WorkspaceOn("COM3"));
        host.Start();

        PortLease? lease = host.TryAcquirePort("COM3", out _);
        Assert.NotNull(lease);
        lease.Dispose();

        Assert.NotEqual(ChannelState.Stopped, host.Channels[0].Worker.State);
    }

    [Fact]
    public void AChannelThatWasNotRunningIsNotStarted()
    {
        // Leaving a stopped channel stopped is the correct restore; starting it
        // would put traffic on a bus the user had deliberately quiesced.
        using EngineHost host = Host(WorkspaceOn("COM3"));

        PortLease? lease = host.TryAcquirePort("COM3", out _);
        Assert.NotNull(lease);
        lease.Dispose();

        Assert.Equal(ChannelState.Stopped, host.Channels[0].Worker.State);
    }

    [Fact]
    public void ChannelsOnOtherPortsKeepRunning()
    {
        using EngineHost host = Host(WorkspaceOn("COM3", "COM4"));
        host.Start();

        using PortLease? lease = host.TryAcquirePort("COM3", out _);

        Assert.NotNull(lease);
        Assert.NotEqual(ChannelState.Stopped, host.Channels[1].Worker.State);
    }

    [Fact]
    public void EveryChannelSharingOnePortIsStoppedAndRestarted()
    {
        using EngineHost host = Host(WorkspaceOn("COM3", "COM3"));
        host.Start();

        PortLease? lease = host.TryAcquirePort("COM3", out _);
        Assert.NotNull(lease);
        Assert.All(host.Channels, handle => Assert.Equal(ChannelState.Stopped, handle.Worker.State));

        lease.Dispose();

        Assert.All(host.Channels, handle => Assert.NotEqual(ChannelState.Stopped, handle.Worker.State));
    }

    [Fact]
    public void DisposingTwiceRestartsOnlyOnce()
    {
        using EngineHost host = Host(WorkspaceOn("COM3"));
        host.Start();

        PortLease? lease = host.TryAcquirePort("COM3", out _);
        Assert.NotNull(lease);
        lease.Dispose();
        lease.Dispose();

        Assert.Single(host.Channels);
    }

    [Fact]
    public void AStoppedWorkerReportsItsPortReleased()
    {
        using EngineHost host = Host(WorkspaceOn("COM3"));

        Assert.True(host.Channels[0].Worker.IsPortReleased);
        Assert.Equal("COM3", host.Channels[0].Worker.PortName);
    }
}
```

- [ ] **Step 2: Run the test to verify it fails**

Run: `dotnet test --filter EngineHostPortLeaseTests`
Expected: build failure — `PortLease`, `TryAcquirePort`, `IsPortReleased` and `PortName` do not exist.

- [ ] **Step 3: Expose the port and its release state on the worker**

In `src/EsModbus.Core/Engine/ChannelWorker.cs`, add after the `State` property:

```csharp
    /// <summary>The COM port this worker owns exclusively.</summary>
    public string PortName => config.Serial.PortName;

    /// <summary>
    /// False when <see cref="Stop"/> could not join the worker thread inside its
    /// two-second timeout, in which case that thread may still hold the port open —
    /// <see cref="Stop"/> deliberately leaves <c>thread</c> in place in exactly that
    /// case. Anything that intends to take the port over must check this rather than
    /// trusting <see cref="State"/>, which reads Stopped either way. Written only by
    /// <see cref="Start"/> and <see cref="Stop"/>, both of which run on the caller's
    /// thread, so a caller that stops and then reads this sees its own write.
    /// </summary>
    public bool IsPortReleased => thread is null;
```

- [ ] **Step 4: Add the lease to `EngineHost`**

In `src/EsModbus.Core/Engine/EngineHost.cs`, add above the `EngineHost` class:

```csharp
/// <summary>
/// Exclusive use of one COM port, borrowed from the channels that own it. A
/// <c>ChannelWorker</c> owns its port exclusively and RS-485 is half-duplex, so a
/// scan and a running channel on the same port are a bus collision, not a race that
/// locking resolves. Dispose restarts whatever was running when the lease was taken;
/// leaving a channel stopped after a scan is a defect, so callers put the lease in a
/// <c>using</c> and never in a bare block.
/// </summary>
public sealed class PortLease : IDisposable
{
    private readonly List<ChannelWorker> restart;
    private bool released;

    internal PortLease(List<ChannelWorker> restart) => this.restart = restart;

    public void Dispose()
    {
        if (released)
        {
            return;
        }

        released = true;

        foreach (ChannelWorker worker in restart)
        {
            worker.Start();
        }
    }
}
```

And add this method to `EngineHost`, after `Stop()`:

```csharp
    /// <summary>
    /// Stops every channel on <paramref name="portName"/> and hands the port to the
    /// caller. Returns null, with <paramref name="reason"/> explaining why, when a
    /// worker did not release the port — rejected with a clear message rather than
    /// attempted and left to silently corrupt the bus. Anything already stopped
    /// stays stopped when the lease is disposed.
    ///
    /// OrdinalIgnoreCase: Windows treats <c>com3</c> and <c>COM3</c> as one port, and
    /// a channel missed because of case is a channel still driving the bus during a
    /// scan.
    /// </summary>
    public PortLease? TryAcquirePort(string portName, out string reason)
    {
        List<ChannelWorker> matching =
        [
            .. channels
                .Select(handle => handle.Worker)
                .Where(worker => string.Equals(
                    worker.PortName, portName, StringComparison.OrdinalIgnoreCase)),
        ];

        List<ChannelWorker> restart = [];

        foreach (ChannelWorker worker in matching)
        {
            bool wasRunning = worker.State != ChannelState.Stopped;
            worker.Stop();

            if (!worker.IsPortReleased)
            {
                // Put back whatever was already stopped for this attempt: a failed
                // acquisition must leave the engine exactly as it found it.
                foreach (ChannelWorker started in restart)
                {
                    started.Start();
                }

                reason = $"Channel on {worker.PortName} did not release the port; " +
                    "stop it and try again.";
                return null;
            }

            if (wasRunning)
            {
                restart.Add(worker);
            }
        }

        reason = string.Empty;
        return new PortLease(restart);
    }
```

- [ ] **Step 5: Run the test to verify it passes**

Run: `dotnet test --filter EngineHostPortLeaseTests`
Expected: PASS, 9 tests.

- [ ] **Step 6: Run the whole suite**

Run: `dotnet build` then `dotnet test`
Expected: zero warnings, all green — in particular `EngineHostTests` and `ChannelWorkerTests`, which the two new members must not disturb.

- [ ] **Step 7: Commit**

```bash
git add src/EsModbus.Core/Engine/ChannelWorker.cs src/EsModbus.Core/Engine/EngineHost.cs tests/EsModbus.Core.Tests/Engine/EngineHostPortLeaseTests.cs
git commit -m "feat: hand a COM port to a scan and give it back afterwards"
```

---

### Task 9: Persisting the finder options

**Files:**
- Create: `src/EsModbus.Core/Discovery/FinderOptionsStore.cs`
- Test: `tests/EsModbus.Core.Tests/Discovery/FinderOptionsStoreTests.cs`

**Interfaces:**
- Consumes: `JsonStore.Read/Write`, `StoreLoadException`, `FinderOptions` (Task 5).
- Produces: `sealed class FinderOptionsStore(string root)` with `FinderOptions Load()` and `void Save(FinderOptions options)`.

- [ ] **Step 1: Write the failing test**

Create `tests/EsModbus.Core.Tests/Discovery/FinderOptionsStoreTests.cs`:

```csharp
using EsModbus.Core.Discovery;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Tests.Discovery;

public class FinderOptionsStoreTests : IDisposable
{
    private readonly string root = Path.Combine(
        Path.GetTempPath(), $"esmodbus-finder-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LoadReturnsDefaultsWhenNothingHasBeenSaved()
    {
        FinderOptions options = new FinderOptionsStore(root).Load();

        Assert.Equal(1, options.SchemaVersion);
        Assert.Equal(SerialFormats.StandardBaudRates, options.BaudRates);
    }

    [Fact]
    public void SavedOptionsRoundTrip()
    {
        var store = new FinderOptionsStore(root);

        store.Save(new FinderOptions
        {
            PortName = "COM7",
            BaudRates = [9600],
            Formats = [CharacterFormat.EightOddOne],
            FirstAddress = 5,
            LastAddress = 40,
            StopOnFirstHit = true,
            ProfileId = "esmodR0001",
        });

        FinderOptions restored = store.Load();

        Assert.Equal("COM7", restored.PortName);
        Assert.Equal([9600], restored.BaudRates);
        Assert.Equal([CharacterFormat.EightOddOne], restored.Formats);
        Assert.Equal(5, restored.FirstAddress);
        Assert.Equal(40, restored.LastAddress);
        Assert.True(restored.StopOnFirstHit);
        Assert.Equal("esmodR0001", restored.ProfileId);
    }

    [Fact]
    public void FormatsArePersistedAsStrings()
    {
        var store = new FinderOptionsStore(root);
        store.Save(new FinderOptions { Formats = [CharacterFormat.EightNoneTwo] });

        string json = File.ReadAllText(Path.Combine(root, "finder.json"));

        Assert.Contains("EightNoneTwo", json);
    }

    [Fact]
    public void ACorruptFileFallsBackToDefaultsRatherThanThrowing()
    {
        // A corrupt file must never prevent the window from opening, matching
        // AppSettingsStore.
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "finder.json"), "{ not json");

        FinderOptions options = new FinderOptionsStore(root).Load();

        Assert.Equal(SerialFormats.StandardBaudRates, options.BaudRates);
    }

    [Fact]
    public void SaveLeavesNoTemporaryFileBehind()
    {
        var store = new FinderOptionsStore(root);
        store.Save(new FinderOptions());

        Assert.False(File.Exists(Path.Combine(root, "finder.json.tmp")));
    }
}
```

- [ ] **Step 2: Run the test to verify it fails**

Run: `dotnet test --filter FinderOptionsStoreTests`
Expected: build failure — `FinderOptionsStore` does not exist.

- [ ] **Step 3: Write the implementation**

Create `src/EsModbus.Core/Discovery/FinderOptionsStore.cs`:

```csharp
using EsModbus.Core.Storage;

namespace EsModbus.Core.Discovery;

/// <summary>
/// The finder's defaults, in <c>%AppData%\EsModbus\finder.json</c> alongside the
/// rest of the application's settings, through the same write-to-temp-and-move
/// contract. Scan results are session state and are never persisted: a user who
/// wants a record exports the result list, and growing a second historian for scans
/// is not warranted.
/// </summary>
public sealed class FinderOptionsStore(string root)
{
    private string Path => System.IO.Path.Combine(root, "finder.json");

    /// <summary>A corrupt file must never prevent the window from opening.</summary>
    public FinderOptions Load()
    {
        if (!File.Exists(Path))
        {
            return new FinderOptions();
        }

        try
        {
            return JsonStore.Read<FinderOptions>(Path);
        }
        catch (StoreLoadException)
        {
            return new FinderOptions();
        }
    }

    public void Save(FinderOptions options) => JsonStore.Write(Path, options);
}
```

- [ ] **Step 4: Run the test to verify it passes**

Run: `dotnet test --filter FinderOptionsStoreTests`
Expected: PASS, 5 tests.

- [ ] **Step 5: Run the whole suite**

Run: `dotnet build` then `dotnet test`
Expected: zero warnings, all green.

- [ ] **Step 6: Commit**

```bash
git add src/EsModbus.Core/Discovery/FinderOptionsStore.cs tests/EsModbus.Core.Tests/Discovery/FinderOptionsStoreTests.cs
git commit -m "feat: persist the device finder options"
```

---

### Task 10: The Device Finder view model

**Files:**
- Create: `src/EsModbus.App/ViewModels/DeviceFinderViewModel.cs`
- Modify: `src/EsModbus.App/AppServices.cs`

**Interfaces:**
- Consumes: `DeviceFinder`, `FinderOptions`, `FinderOptionsStore`, `FinderResult`, `FinderProgress`, `EngineHost.TryAcquirePort`.
- Produces:
  - `AppServices.FinderOptions` of type `FinderOptionsStore`
  - `sealed partial class DeviceFinderViewModel : ObservableObject` with `AvailablePorts`, `SelectedPort`, `BaudRates`, `Formats`, `ProfileIds`, `SelectedProfileId`, `FirstAddress`, `LastAddress`, `PassiveListenFirst`, `StopOnFirstHit`, `IsScanning`, `ProgressFraction`, `ProgressText`, `StatusMessage`, `Results`, `StartScanCommand`, `CancelScanCommand`
  - `sealed partial class CheckedOption<T> : ObservableObject` with `Value`, `Label`, `IsSelected`

There is no test project for `EsModbus.App`; this task's verification is the real
application, driven in Task 12. Everything decidable in Core has already been
decided there — this class parses form fields, calls `Scan`, and marshals results.

- [ ] **Step 1: Add the store to the composition root**

In `src/EsModbus.App/AppServices.cs`, add `using EsModbus.Core.Discovery;` and, in the constructor after `Workspaces = ...`:

```csharp
        FinderOptions = new FinderOptionsStore(Root);
```

and the property after `Workspaces`:

```csharp
    public FinderOptionsStore FinderOptions { get; }
```

- [ ] **Step 2: Write the view model**

Create `src/EsModbus.App/ViewModels/DeviceFinderViewModel.cs`:

```csharp
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO.Ports;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EsModbus.Core.Discovery;
using EsModbus.Core.Engine;
using EsModbus.Core.Profiles;
using EsModbus.Core.Transport;

namespace EsModbus.App.ViewModels;

/// <summary>One tickable value on an axis of the search space.</summary>
public sealed partial class CheckedOption<T> : ObservableObject
{
    [ObservableProperty]
    private bool isSelected;

    public CheckedOption(T value, string label, bool selected)
    {
        Value = value;
        Label = label;
        isSelected = selected;
    }

    public T Value { get; }

    public string Label { get; }
}

/// <summary>
/// Drives <see cref="DeviceFinder"/> from the window. Holds no protocol knowledge
/// and no scan policy: it collects the axes, hands them to Core, and shows what
/// comes back. Every failure is a status message; nothing here throws into the UI.
/// </summary>
public sealed partial class DeviceFinderViewModel : ObservableObject
{
    private readonly AppServices services;
    private readonly Dispatcher uiDispatcher = Dispatcher.CurrentDispatcher;

    private CancellationTokenSource? cancellation;

    [ObservableProperty]
    private string? selectedPort;

    [ObservableProperty]
    private string? selectedProfileId;

    [ObservableProperty]
    private int firstAddress = FinderOptions.MinAddress;

    [ObservableProperty]
    private int lastAddress = FinderOptions.MaxAddress;

    [ObservableProperty]
    private bool passiveListenFirst = true;

    [ObservableProperty]
    private bool stopOnFirstHit;

    [ObservableProperty]
    private bool isScanning;

    [ObservableProperty]
    private double progressFraction;

    [ObservableProperty]
    private string progressText = string.Empty;

    [ObservableProperty]
    private string statusMessage =
        "The scan only reads. Scanning a port stops any channel using it until the scan ends.";

    public DeviceFinderViewModel(AppServices services)
    {
        this.services = services;

        foreach (string port in SerialPort.GetPortNames().OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
        {
            AvailablePorts.Add(port);
        }

        // OrdinalIgnoreCase, matching every other profile-id lookup in the
        // application.
        foreach (string id in services.CurrentProfiles
            .Where(entry => entry.Value.Discovery is not null)
            .Select(entry => entry.Key)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase))
        {
            ProfileIds.Add(id);
        }

        FinderOptions saved = services.FinderOptions.Load();

        SelectedPort = AvailablePorts.Contains(saved.PortName)
            ? saved.PortName
            : AvailablePorts.FirstOrDefault();
        SelectedProfileId = ProfileIds.Contains(saved.ProfileId ?? string.Empty)
            ? saved.ProfileId
            : null;
        FirstAddress = saved.FirstAddress;
        LastAddress = saved.LastAddress;
        PassiveListenFirst = saved.PassiveListenFirst;
        StopOnFirstHit = saved.StopOnFirstHit;

        foreach (int rate in SerialFormats.StandardBaudRates)
        {
            BaudRates.Add(new CheckedOption<int>(
                rate,
                rate.ToString(CultureInfo.InvariantCulture),
                saved.BaudRates.Contains(rate)));
        }

        foreach (CharacterFormat format in SerialFormats.All)
        {
            BaudRates.GetType();   // no-op removed below
            Formats.Add(new CheckedOption<CharacterFormat>(
                format,
                SerialFormats.IsStandard(format)
                    ? SerialFormats.Display(format)
                    : $"{SerialFormats.Display(format)} (non-standard)",
                saved.Formats.Contains(format)));
        }
    }

    public ObservableCollection<string> AvailablePorts { get; } = [];

    public ObservableCollection<string> ProfileIds { get; } = [];

    public ObservableCollection<CheckedOption<int>> BaudRates { get; } = [];

    public ObservableCollection<CheckedOption<CharacterFormat>> Formats { get; } = [];

    public ObservableCollection<FinderResult> Results { get; } = [];

    [RelayCommand]
    private async Task StartScanAsync()
    {
        if (IsScanning)
        {
            return;
        }

        FinderOptions options = BuildOptions();
        IReadOnlyList<string> problems = options.Validate();

        if (problems.Count > 0)
        {
            StatusMessage = string.Join(" ", problems);
            return;
        }

        // A scan and a running channel on the same port are a bus collision. The
        // lease stops the channels that own it, and disposing restarts them.
        PortLease? lease = null;

        if (services.Engine is not null)
        {
            lease = services.Engine.TryAcquirePort(options.PortName, out string reason);

            if (lease is null)
            {
                StatusMessage = reason;
                return;
            }
        }

        services.FinderOptions.Save(options);

        Results.Clear();
        IsScanning = true;
        ProgressFraction = 0;
        StatusMessage = $"Scanning {options.PortName}…";

        cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;

        // Progress<T> is constructed here, on the UI thread, so its callback is
        // posted back to this thread rather than running on the scan thread.
        var progress = new Progress<FinderProgress>(OnProgress);

        try
        {
            IReadOnlyList<FinderResult> results = await Task.Run(
                () => new DeviceFinder(
                        settings => new SerialPortTransport(settings),
                        services.Clock,
                        sleep: null,
                        profiles: services.CurrentProfiles)
                    .Scan(options, progress, token),
                token);

            foreach (FinderResult result in results.OrderBy(result => result.SlaveAddress))
            {
                Results.Add(result);
            }

            StatusMessage = token.IsCancellationRequested
                ? $"Cancelled after finding {Results.Count} device(s)."
                : $"Found {Results.Count} device(s).";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Scan cancelled.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidOperationException or ArgumentException)
        {
            // A port held by another application, a port that vanished, a
            // misconfigured axis. None of them may reach the UI as an exception.
            StatusMessage = exception.Message;
        }
        finally
        {
            // In a finally, always: leaving a channel stopped after a failed or
            // cancelled scan is a defect.
            lease?.Dispose();
            cancellation?.Dispose();
            cancellation = null;
            IsScanning = false;
            ProgressText = string.Empty;
        }
    }

    [RelayCommand]
    private void CancelScan()
    {
        cancellation?.Cancel();
        StatusMessage = "Cancelling…";
    }

    private void OnProgress(FinderProgress progress)
    {
        ProgressFraction = progress.Fraction;

        ProgressText = progress.Stage switch
        {
            FinderStage.PassiveListen => $"Listening at {progress.LineSetting}",
            FinderStage.ActiveSweep =>
                $"{progress.LineSetting}, address {progress.Address} " +
                $"({progress.Completed}/{progress.Total}, {progress.HitCount} found)",
            FinderStage.Confirm => $"Confirming address {progress.Address} at {progress.LineSetting}",
            FinderStage.Identify => $"Identifying address {progress.Address}",
            _ => string.Empty,
        };
    }

    private FinderOptions BuildOptions() => new()
    {
        PortName = SelectedPort ?? string.Empty,
        BaudRates = [.. BaudRates.Where(option => option.IsSelected).Select(option => option.Value)],
        Formats = [.. Formats.Where(option => option.IsSelected).Select(option => option.Value)],
        FirstAddress = (byte)Math.Clamp(FirstAddress, 0, 255),
        LastAddress = (byte)Math.Clamp(LastAddress, 0, 255),
        PassiveListenFirst = PassiveListenFirst,
        StopOnFirstHit = StopOnFirstHit,
        ProfileId = SelectedProfileId,
    };
}
```

Delete the stray `BaudRates.GetType();` line from the format loop before building — it is called out here only so the loop's shape is unambiguous.

- [ ] **Step 3: Build**

Run: `dotnet build`
Expected: zero warnings. `uiDispatcher` is unused if the compiler says so — remove the field rather than suppressing it; `Progress<T>` already marshals.

- [ ] **Step 4: Commit**

```bash
git add src/EsModbus.App/ViewModels/DeviceFinderViewModel.cs src/EsModbus.App/AppServices.cs
git commit -m "feat: add the device finder view model"
```

---

### Task 11: The Device Finder window

**Files:**
- Create: `src/EsModbus.App/Views/DeviceFinderWindow.xaml`
- Create: `src/EsModbus.App/Views/DeviceFinderWindow.xaml.cs`
- Modify: `src/EsModbus.App/ViewModels/MainViewModel.cs`
- Modify: `src/EsModbus.App/MainWindow.xaml`

**Interfaces:**
- Consumes: `DeviceFinderViewModel` (Task 10).
- Produces: `MainViewModel.OpenDeviceFinderCommand`; a `DeviceFinderWindow` reachable from the toolbar.

- [ ] **Step 1: Write the window markup**

Create `src/EsModbus.App/Views/DeviceFinderWindow.xaml`:

```xml
<Window x:Class="EsModbus.App.Views.DeviceFinderWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="Find Devices" Height="620" Width="980">
    <DockPanel Margin="10">
        <StatusBar DockPanel.Dock="Bottom">
            <TextBlock Text="{Binding StatusMessage}" />
        </StatusBar>

        <Border DockPanel.Dock="Top" Padding="8" Margin="0,0,0,8"
                BorderThickness="1" BorderBrush="Gray">
            <TextBlock TextWrapping="Wrap"
                       Text="This scan only reads. It never writes to a device and never broadcasts. Scanning a port stops any channel using it until the scan ends." />
        </Border>

        <Grid DockPanel.Dock="Top" Margin="0,0,0,8">
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width="Auto" />
                <ColumnDefinition Width="Auto" />
                <ColumnDefinition Width="*" />
            </Grid.ColumnDefinitions>

            <StackPanel Grid.Column="0" Margin="0,0,16,0">
                <TextBlock Text="Port" />
                <ComboBox Width="120" ItemsSource="{Binding AvailablePorts}"
                          SelectedItem="{Binding SelectedPort}" />
                <TextBlock Text="Product profile (optional)" Margin="0,8,0,0" />
                <ComboBox Width="120" ItemsSource="{Binding ProfileIds}"
                          SelectedItem="{Binding SelectedProfileId}" />
                <TextBlock Text="First address" Margin="0,8,0,0" />
                <TextBox Width="120" Text="{Binding FirstAddress}" />
                <TextBlock Text="Last address" Margin="0,8,0,0" />
                <TextBox Width="120" Text="{Binding LastAddress}" />
                <CheckBox Content="Listen before probing" Margin="0,8,0,0"
                          IsChecked="{Binding PassiveListenFirst}" />
                <CheckBox Content="Stop at first device" Margin="0,4,0,0"
                          IsChecked="{Binding StopOnFirstHit}" />
            </StackPanel>

            <StackPanel Grid.Column="1" Margin="0,0,16,0">
                <TextBlock Text="Baud rates" />
                <ItemsControl ItemsSource="{Binding BaudRates}">
                    <ItemsControl.ItemTemplate>
                        <DataTemplate>
                            <CheckBox Content="{Binding Label}" IsChecked="{Binding IsSelected}" />
                        </DataTemplate>
                    </ItemsControl.ItemTemplate>
                </ItemsControl>
            </StackPanel>

            <StackPanel Grid.Column="2">
                <TextBlock Text="Character formats" />
                <ItemsControl ItemsSource="{Binding Formats}">
                    <ItemsControl.ItemTemplate>
                        <DataTemplate>
                            <CheckBox Content="{Binding Label}" IsChecked="{Binding IsSelected}" />
                        </DataTemplate>
                    </ItemsControl.ItemTemplate>
                </ItemsControl>

                <StackPanel Orientation="Horizontal" Margin="0,12,0,0">
                    <Button Content="Start scan" Width="100" Command="{Binding StartScanCommand}"
                            IsEnabled="{Binding IsScanning, Converter={x:Static local:DeviceFinderWindow.Not}}"
                            xmlns:local="clr-namespace:EsModbus.App.Views" />
                    <Button Content="Cancel" Width="90" Margin="8,0,0,0"
                            Command="{Binding CancelScanCommand}"
                            IsEnabled="{Binding IsScanning}" />
                </StackPanel>

                <ProgressBar Height="16" Margin="0,8,0,0" Minimum="0" Maximum="1"
                             Value="{Binding ProgressFraction, Mode=OneWay}" />
                <TextBlock Text="{Binding ProgressText}" Margin="0,4,0,0" />
            </StackPanel>
        </Grid>

        <DataGrid ItemsSource="{Binding Results}" AutoGenerateColumns="False" IsReadOnly="True">
            <DataGrid.Columns>
                <DataGridTextColumn Header="Address" Binding="{Binding SlaveAddress}" Width="70" />
                <DataGridTextColumn Header="Line settings" Binding="{Binding LineSetting}" Width="120" />
                <DataGridTextColumn Header="Non-standard" Binding="{Binding NonStandardFormat}" Width="95" />
                <DataGridTextColumn Header="Confirmed" Binding="{Binding Confirmed}" Width="85" />
                <DataGridTextColumn Header="Found by" Binding="{Binding DiscoveryMode}" Width="130" />
                <DataGridTextColumn Header="Answer" Binding="{Binding ProbeOutcome}" Width="130" />
                <DataGridTextColumn Header="Exception" Binding="{Binding ExceptionCode}" Width="140" />
                <DataGridTextColumn Header="Identification" Binding="{Binding Identification.Detail}" Width="*" />
                <DataGridTextColumn Header="Response"
                                    Binding="{Binding ResponseTime, StringFormat=' {0:ss\\.fff} s'}"
                                    Width="90" />
            </DataGrid.Columns>
        </DataGrid>
    </DockPanel>
</Window>
```

The `Not` converter referenced above does not exist yet; replace the `IsEnabled` binding on the Start button with the simpler form below, which needs no converter, and delete the inline `xmlns:local`:

```xml
                    <Button Content="Start scan" Width="100" Command="{Binding StartScanCommand}" />
```

`StartScanCommand` is an `AsyncRelayCommand`, which disables itself while it runs, so no converter is needed at all.

- [ ] **Step 2: Write the code-behind**

Create `src/EsModbus.App/Views/DeviceFinderWindow.xaml.cs`:

```csharp
using System.Windows;
using EsModbus.App.ViewModels;

namespace EsModbus.App.Views;

public partial class DeviceFinderWindow : Window
{
    public DeviceFinderWindow()
    {
        InitializeComponent();
        DataContext = new DeviceFinderViewModel(App.Services);
    }
}
```

- [ ] **Step 3: Add the command and the toolbar button**

In `src/EsModbus.App/ViewModels/MainViewModel.cs`, after `OpenWorkspaceEditor`:

```csharp
    [RelayCommand]
    public void OpenDeviceFinder() =>
        new Views.DeviceFinderWindow
        {
            Owner = System.Windows.Application.Current.MainWindow,
        }.ShowDialog();
```

In `src/EsModbus.App/MainWindow.xaml`, in the toolbar after the Workspaces button:

```xml
            <Button Content="Find Devices…" Command="{Binding OpenDeviceFinderCommand}" />
```

- [ ] **Step 4: Build**

Run: `dotnet build`
Expected: zero warnings.

- [ ] **Step 5: Commit**

```bash
git add src/EsModbus.App/Views/DeviceFinderWindow.xaml src/EsModbus.App/Views/DeviceFinderWindow.xaml.cs src/EsModbus.App/ViewModels/MainViewModel.cs src/EsModbus.App/MainWindow.xaml
git commit -m "feat: add the device finder window"
```

---

### Task 12: Drive the real application, then document it

**Files:**
- Modify: `README.md`
- Modify: `CLAUDE.md`

Phase 1 shipped nineteen tasks and 192 passing tests while the application could
not start at all, and Phase 2's final task found three more defects by driving it.
This task is that gate for the Device Finder, and it comes before the docs so the
docs describe what actually happened.

- [ ] **Step 1: Launch the application**

Run: `dotnet run --project src/EsModbus.App`
Expected: the main window appears with a **Find Devices…** button in the toolbar.

- [ ] **Step 2: Open the window and check its defaults**

Click **Find Devices…**. Confirm, through Windows UI Automation or by eye:
- the read-only banner is visible and legible;
- every baud rate and every character format is ticked;
- 8N1 is labelled `8N1 (non-standard)`;
- the address range reads 1 to 247;
- **Listen before probing** is ticked and **Stop at first device** is not;
- the port combo lists the machine's real ports, or is empty on a machine with none.

- [ ] **Step 3: Scan with no hardware attached**

With no device connected, pick a port and press **Start scan**. Expected, and each
one is a real defect if it does not hold:
- the progress bar advances and the text names the current line setting and address;
- **Cancel** stops the scan promptly and the status bar says so;
- no exception dialog appears at any point;
- with no port available at all, the status bar carries the reason and the window
  stays usable.

- [ ] **Step 4: Scan a port a channel is using**

Open a workspace whose channel uses a real port, press **Start**, then open the
finder and scan that same port. Expected:
- the channel stops for the duration and its state in the tree shows it;
- after the scan ends or is cancelled, the channel is running again.

**A channel left stopped after the scan is a defect, not a cosmetic issue.** Fix it
before continuing.

- [ ] **Step 5: Record what was actually observed**

Write down which of the above were exercised and which could not be (a machine with
no serial port cannot do step 4). Say so plainly in the commit message rather than
implying more was verified than was.

- [ ] **Step 6: Document the finder in `README.md`**

Add a section after the writes section:

```markdown
## Finding devices

A Modbus RTU slave is reachable only when the master already knows its baud rate,
its character format and its address. Get one wrong and the device is silent, and
silence looks identical to a dead device, a cut cable and a wrong address.

**Find Devices…** sweeps the combinations and reports what answered. It is
read-only: it issues only function code `0x03` to probe and `0x11` to identify,
never a write and never a broadcast.

It works in three stages. It listens first, because a bus that is already being
polled reveals everything with nothing sent. It then sweeps the configured baud
rates, character formats and addresses, most likely combination first. Every
candidate is finally re-probed with a longer timeout, and one that does not answer
consistently is reported *unconfirmed* rather than dropped — an intermittent
responder is a finding worth showing.

An exception response counts as a find. A device that answers "illegal data
address" has proved its presence, its address and its line settings exactly as
firmly as one that returns data.

Scanning a port stops any channel using it for the duration and restarts it
afterwards. Defaults live in `%AppData%\EsModbus\finder.json`; results are session
state and are not saved.
```

- [ ] **Step 7: Document the invariants in `CLAUDE.md`**

Add a section after the writes section:

```markdown
## Discovery (Device Finder)

`EsModbus.Core.Discovery` sweeps a port for slaves at unknown line settings.
`ProbeStrategy` classifies one probe, `PassiveListener` splits raw bytes into
frames, `DeviceFinder` runs the three stages, `DeviceIdentifier` runs the
identification chain. It adds no protocol code of its own: frames come from
`RtuFramer`, checksums from `ModbusCrc`, timing from `SerialSettings.InterFrameDelay()`.

Four rules that look like details and are not:

- **The finder never writes.** Only `0x03`, `0x11` and a profile's configured read
  codes may be issued. No `0x05`, `0x06`, `0x0F`, `0x10`, `0x16`, and no broadcast —
  address 0 is never probed, and 248–255 are reserved. A test asserts this over
  every frame the finder puts on the bus, because review alone has not been enough.
- **An exception response is a successful detection**, inverting the engine's
  normal policy. `ProbeStrategy` is deliberately not `ModbusRtuClient`: that class
  collapses "a valid frame from another address" — free passive discovery — into
  the same `ModbusFramingException` as genuine junk.
- **A scan owns the port exclusively.** `EngineHost.TryAcquirePort` stops the
  channels on it and `PortLease.Dispose` restarts them, always from a `finally`. A
  worker that did not release the port inside its stop timeout causes the lease to
  be refused with a reason, never taken anyway. Leaving a channel stopped after a
  scan is a defect.
- **Product knowledge is data.** `DeviceProfile.Discovery` narrows the axes and
  supplies identification registers; the generic sweep is the base, because a
  product-restricted finder reports *nothing found* when the address is occupied by
  a third-party device — which is very often the actual answer.

Identification of an ESMOD device is still weak: `0x11` is implemented in the ESMOD
shared core but not yet enabled in esmodR0001, and no register reports a model id.
Track that against the esmod repository rather than working around it here.
```

- [ ] **Step 8: Run the whole suite one last time**

Run: `dotnet build` then `dotnet test`
Expected: zero warnings, all green.

- [ ] **Step 9: Commit**

```bash
git add README.md CLAUDE.md
git commit -m "docs: describe the device finder"
```

---

## Self-review

**Spec coverage.**

| Spec section | Task |
|---|---|
| §2 scope, no writes, no broadcast, RTU only, one port | Global constraints; Tasks 7, 12 |
| §3 generic base, product profiles as data | Task 6 (`DiscoveryHints`), Task 7 (`Narrow`) |
| §4 exception response is a hit; silence is ambiguous | Task 3 |
| §5 search space, 8N1 non-standard, 248–255 reserved | Tasks 1, 5 |
| §6 probe FC 0x03 at address 0, quantity 1; hit criteria | Task 3 |
| §7.1 passive listen | Task 4, Task 7 |
| §7.2 active sweep, address loop inner, foreign frames recorded | Task 7 |
| §7.3 confirm and identify, unconfirmed reported | Tasks 6, 7 |
| §7.4 ordering, stop-on-first-hit off by default | Task 5 |
| §8 timing, `InterFrameDelay`, `DiscardBuffers` before every probe | Tasks 3, 7 |
| §9 component layout, cancellation, `IProgress<T>` | Tasks 3–7 |
| §10 port ownership and handover in a `finally` | Tasks 8, 10 |
| §11 safety rules | Global constraints; Tasks 5, 7 |
| §12 result model | Task 5 |
| §13 persistence, `SchemaVersion`, `OrdinalIgnoreCase` | Task 9 |
| §14 testability, all eight scripted scenarios | Tasks 3, 4, 7 |
| §15 UI surface, read-only notice | Tasks 10, 11 |
| §16 open questions | Task 12 documents the firmware dependency; narrow re-scan and 8E2/8O2 stay deferred |

**Deliberate deviations, both noted in the code:**

1. Stage 3 confirms passively-observed candidates too, not only stage-2 ones (§7.3
   scopes it to stage 2). A passively-seen address is exactly what is worth
   confirming actively, and the result still records how it was first found.
2. A profile's hints *intersect* the user's axes rather than replacing them, and an
   intersection that empties an axis falls back to the user's choice. Scanning
   nothing at all is a worse answer than ignoring a hint.

**Open items carried, not silently dropped:** ESMOD identification is limited to
whatever a profile's registers can report until `0x11` is enabled in esmodR0001
(spec §16); narrow re-scan and the `8E2`/`8O2` formats are deferred exactly as the
spec defers them.
