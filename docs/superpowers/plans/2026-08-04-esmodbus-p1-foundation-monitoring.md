# esmodbus Phase 1 — Foundation and Monitoring Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build a Windows application that polls multiple Modbus RTU serial buses concurrently, decodes registers into named engineering values via importable device profiles, displays them live with trending and bus health, logs them to CSV, and restores its whole configuration on restart.

**Architecture:** All protocol, scheduling, decoding and persistence logic lives in `EsModbus.Core`, a `net8.0` library with zero UI references that never opens a real serial port during tests. `ISerialTransport` is the seam that makes the entire engine unit-testable with no hardware attached. `EsModbus.App` is a thin `net8.0-windows` WPF shell that reads state and issues commands, containing no protocol knowledge, no scheduling and no error-recovery policy. One `ChannelWorker` thread owns each COM port exclusively, because RS-485 is half-duplex and concurrent transactions on one bus are collisions rather than races.

**Tech Stack:** .NET 8, C#, WPF, xUnit, `System.IO.Ports`, `CommunityToolkit.Mvvm`, `ScottPlot.WPF`.

**Spec:** `docs/superpowers/specs/2026-08-04-esmodbus-p1-design.md`

## Global Constraints

Every task's requirements implicitly include this section.

- **Target frameworks:** `net8.0` for `EsModbus.Core` and `EsModbus.Core.Tests`; `net8.0-windows` for `EsModbus.App`. The build SDK is 9.0.200; the .NET 8 targeting packs restore from NuGet automatically.
- **`EsModbus.Core` references no WPF type**, and no test opens a real serial port.
- **Permitted dependencies, total:** `System.IO.Ports`, `CommunityToolkit.Mvvm`, `ScottPlot.WPF`. Test projects additionally use `xunit`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`. Adding anything else is out of scope.
- **Nullable reference types enabled** solution-wide.
- **Addresses are zero-based PDU offsets.** 40001 is `0`, 40010 is `9`.
- **Every persisted JSON file carries an integer `SchemaVersion`**, currently `1`.
- **Storage root is `%AppData%\EsModbus\`** with `profiles\`, `workspaces\` and `logs\` beneath it. Every path is injected as a constructor argument so tests use temp directories.
- **Phase 1 performs no Modbus writes.** `TagAccess`, `Min`, `Max` and `EnumMap` are persisted but not enforced; Phase 2 enforces them.
- **Defaults:** retry count 3, response timeout 1000 ms, heartbeat interval 5 minutes, deadband 0, trend window 60 minutes, `MaxRegistersPerRequest` 125, UI flush rate 10 Hz.
- **Commit after every task** using conventional-commit prefixes (`feat:`, `test:`, `chore:`, `docs:`).

## File Structure

| Path | Responsibility |
|---|---|
| `src/EsModbus.Core/Protocol/ModbusCrc.cs` | CRC-16/Modbus computation and validation |
| `src/EsModbus.Core/Protocol/FunctionCode.cs` | Function code and exception code enums |
| `src/EsModbus.Core/Protocol/ModbusExceptions.cs` | Timeout, CRC, exception-response, framing exception types |
| `src/EsModbus.Core/Protocol/RtuFramer.cs` | Request frame construction, response frame parsing |
| `src/EsModbus.Core/Transport/ISerialTransport.cs` | The hardware seam |
| `src/EsModbus.Core/Transport/SerialPortTransport.cs` | Real `System.IO.Ports` implementation |
| `src/EsModbus.Core/Protocol/ModbusRtuClient.cs` | Read transactions over a transport |
| `src/EsModbus.Core/Values/TagValue.cs` | `TagSample`, `TagQuality`, `ModbusDataType`, `WordOrder` |
| `src/EsModbus.Core/Values/TagValueDecoder.cs` | Register words to engineering values |
| `src/EsModbus.Core/Profiles/DeviceProfile.cs` | Profile, tag and poll-group models |
| `src/EsModbus.Core/Profiles/ProfileStore.cs` | Profile JSON load and save |
| `src/EsModbus.Core/Profiles/CsvProfileImporter.cs` | Vendor spreadsheet ingestion |
| `src/EsModbus.Core/Workspaces/Workspace.cs` | Workspace, channel and device-instance models |
| `src/EsModbus.Core/Workspaces/WorkspaceStore.cs` | Workspace JSON load and save |
| `src/EsModbus.Core/Engine/PollGroupBuilder.cs` | Tags to contiguous register requests |
| `src/EsModbus.Core/Engine/TagCache.cs` | Current value, quality and change notification |
| `src/EsModbus.Core/Engine/PollScheduler.cs` | Due-group selection and per-group back-off |
| `src/EsModbus.Core/Engine/ChannelWorker.cs` | One thread per COM port, the transaction loop |
| `src/EsModbus.Core/Diagnostics/ChannelStats.cs` | Per-channel and per-device counters |
| `src/EsModbus.Core/Historian/TrendBuffer.cs` | In-memory ring buffer for charts |
| `src/EsModbus.Core/Historian/CsvHistorian.cs` | Narrow append-only archive, deadband, heartbeat |
| `src/EsModbus.Core/Historian/WideCsvExporter.cs` | On-demand wide export for Excel |
| `src/EsModbus.Core/Time/IClock.cs` | `SystemClock` and test `FakeClock` |
| `src/EsModbus.App/**` | WPF shell: views, view models, dialogs |
| `tests/EsModbus.Core.Tests/**` | xUnit, mirrors the Core namespace layout |

---

### Task 1: Solution skeleton

**Files:**
- Create: `EsModbus.sln`, `Directory.Build.props`, `.gitignore`
- Create: `src/EsModbus.Core/EsModbus.Core.csproj`
- Create: `src/EsModbus.App/EsModbus.App.csproj`
- Test: `tests/EsModbus.Core.Tests/EsModbus.Core.Tests.csproj`, `tests/EsModbus.Core.Tests/SmokeTest.cs`

**Interfaces:**
- Consumes: nothing.
- Produces: a solution where `dotnet test` runs green, and the project references every later task assumes.

- [ ] **Step 1: Create the solution and projects**

```bash
cd C:/Users/engin/Documents/GitHub/esmodbus
dotnet new sln -n EsModbus
dotnet new classlib -n EsModbus.Core -o src/EsModbus.Core -f net8.0
dotnet new wpf -n EsModbus.App -o src/EsModbus.App -f net8.0-windows
dotnet new xunit -n EsModbus.Core.Tests -o tests/EsModbus.Core.Tests -f net8.0
dotnet sln add src/EsModbus.Core src/EsModbus.App tests/EsModbus.Core.Tests
dotnet add tests/EsModbus.Core.Tests reference src/EsModbus.Core
dotnet add src/EsModbus.App reference src/EsModbus.Core
rm src/EsModbus.Core/Class1.cs
```

- [ ] **Step 2: Write `Directory.Build.props` at the repository root**

```xml
<Project>
  <PropertyGroup>
    <LangVersion>latest</LangVersion>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
</Project>
```

- [ ] **Step 3: Write `.gitignore`**

```gitignore
bin/
obj/
.vs/
*.user
publish/
TestResults/
```

- [ ] **Step 4: Add the serial port package to Core**

```bash
dotnet add src/EsModbus.Core package System.IO.Ports
```

- [ ] **Step 5: Write the smoke test**

`tests/EsModbus.Core.Tests/SmokeTest.cs`:

```csharp
namespace EsModbus.Core.Tests;

public class SmokeTest
{
    [Fact]
    public void CoreAssemblyIsReferenced()
    {
        var assembly = typeof(EsModbus.Core.CoreMarker).Assembly;
        Assert.Equal("EsModbus.Core", assembly.GetName().Name);
    }
}
```

`src/EsModbus.Core/CoreMarker.cs`:

```csharp
namespace EsModbus.Core;

/// <summary>Anchor type used to reference this assembly from tests.</summary>
public static class CoreMarker;
```

- [ ] **Step 6: Run the test suite**

Run: `dotnet test`
Expected: PASS, 1 test.

- [ ] **Step 7: Commit**

```bash
git add .
git commit -m "chore: scaffold EsModbus solution with Core, App and test projects"
```

---

### Task 2: CRC-16/Modbus

**Files:**
- Create: `src/EsModbus.Core/Protocol/ModbusCrc.cs`
- Test: `tests/EsModbus.Core.Tests/Protocol/ModbusCrcTests.cs`

**Interfaces:**
- Consumes: nothing.
- Produces:
  - `static ushort ModbusCrc.Compute(ReadOnlySpan<byte> data)`
  - `static byte[] ModbusCrc.Append(ReadOnlySpan<byte> payload)` — payload plus CRC, low byte first
  - `static bool ModbusCrc.IsValid(ReadOnlySpan<byte> frame)` — frame includes its trailing CRC

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Protocol/ModbusCrcTests.cs`:

```csharp
using EsModbus.Core.Protocol;

namespace EsModbus.Core.Tests.Protocol;

public class ModbusCrcTests
{
    // Known-good vectors. The expected value is the CRC as a ushort, NOT the
    // on-wire byte pair: RTU transmits the low byte first, so wire "84 0A" is
    // the value 0x0A84. Getting this backwards is the classic Modbus CRC bug.
    [Theory]
    [InlineData(new byte[] { 0x01, 0x03, 0x00, 0x00, 0x00, 0x01 }, (ushort)0x0A84)] // wire 84 0A
    [InlineData(new byte[] { 0x01, 0x03, 0x00, 0x00, 0x00, 0x02 }, (ushort)0x0BC4)] // wire C4 0B
    [InlineData(new byte[] { 0x11, 0x03, 0x00, 0x6B, 0x00, 0x03 }, (ushort)0x8776)] // wire 76 87
    public void ComputeMatchesKnownVectors(byte[] payload, ushort expected)
    {
        Assert.Equal(expected, ModbusCrc.Compute(payload));
    }

    [Fact]
    public void AppendPlacesLowByteFirst()
    {
        byte[] frame = ModbusCrc.Append(new byte[] { 0x01, 0x03, 0x00, 0x00, 0x00, 0x01 });

        Assert.Equal(8, frame.Length);
        Assert.Equal(0x84, frame[6]);
        Assert.Equal(0x0A, frame[7]);
    }

    [Fact]
    public void IsValidAcceptsAnAppendedFrame()
    {
        byte[] frame = ModbusCrc.Append(new byte[] { 0x11, 0x03, 0x00, 0x6B, 0x00, 0x03 });
        Assert.True(ModbusCrc.IsValid(frame));
    }

    [Fact]
    public void IsValidRejectsACorruptedFrame()
    {
        byte[] frame = ModbusCrc.Append(new byte[] { 0x11, 0x03, 0x00, 0x6B, 0x00, 0x03 });
        frame[2] ^= 0xFF;

        Assert.False(ModbusCrc.IsValid(frame));
    }

    [Fact]
    public void IsValidRejectsAFrameTooShortToHoldACrc()
    {
        Assert.False(ModbusCrc.IsValid(new byte[] { 0x01, 0x03, 0x00 }));
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --filter ModbusCrcTests`
Expected: FAIL, `ModbusCrc` does not exist.

- [ ] **Step 3: Write the implementation**

`src/EsModbus.Core/Protocol/ModbusCrc.cs`:

```csharp
namespace EsModbus.Core.Protocol;

/// <summary>CRC-16/Modbus: polynomial 0xA001 reflected, seed 0xFFFF.</summary>
public static class ModbusCrc
{
    public static ushort Compute(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;

        foreach (byte item in data)
        {
            crc ^= item;

            for (int bit = 0; bit < 8; bit++)
            {
                bool lsbSet = (crc & 0x0001) != 0;
                crc >>= 1;

                if (lsbSet)
                {
                    crc ^= 0xA001;
                }
            }
        }

        return crc;
    }

    public static byte[] Append(ReadOnlySpan<byte> payload)
    {
        byte[] frame = new byte[payload.Length + 2];
        payload.CopyTo(frame);

        ushort crc = Compute(payload);
        frame[^2] = (byte)(crc & 0xFF);
        frame[^1] = (byte)(crc >> 8);

        return frame;
    }

    public static bool IsValid(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 4)
        {
            return false;
        }

        ushort expected = Compute(frame[..^2]);
        ushort actual = (ushort)(frame[^2] | (frame[^1] << 8));
        return expected == actual;
    }
}
```

- [ ] **Step 4: Run the tests to verify they pass**

Run: `dotnet test --filter ModbusCrcTests`
Expected: PASS, 7 tests.

- [ ] **Step 5: Commit**

```bash
git add src/EsModbus.Core/Protocol/ModbusCrc.cs tests/EsModbus.Core.Tests/Protocol/ModbusCrcTests.cs
git commit -m "feat: add CRC-16/Modbus computation and validation"
```

---

### Task 3: Protocol enums, exceptions and the RTU framer

**Files:**
- Create: `src/EsModbus.Core/Protocol/FunctionCode.cs`
- Create: `src/EsModbus.Core/Protocol/ModbusExceptions.cs`
- Create: `src/EsModbus.Core/Protocol/RtuFramer.cs`
- Test: `tests/EsModbus.Core.Tests/Protocol/RtuFramerTests.cs`

**Interfaces:**
- Consumes: `ModbusCrc` from Task 2.
- Produces:
  - `enum FunctionCode : byte` — `ReadCoils = 0x01`, `ReadDiscreteInputs = 0x02`, `ReadHoldingRegisters = 0x03`, `ReadInputRegisters = 0x04`, `WriteSingleCoil = 0x05`, `WriteSingleRegister = 0x06`, `WriteMultipleCoils = 0x0F`, `WriteMultipleRegisters = 0x10`
  - `enum ModbusExceptionCode : byte`
  - `ModbusTimeoutException`, `ModbusCrcException`, `ModbusFramingException`, `ModbusExceptionResponseException` (carries `ModbusExceptionCode Code`), all deriving from `ModbusProtocolException`
  - `static byte[] RtuFramer.BuildReadRequest(byte slaveId, FunctionCode functionCode, ushort startAddress, ushort quantity)`
  - `static bool RtuFramer.IsExceptionFunctionCode(byte raw)`
  - `static byte[] RtuFramer.ParseReadResponse(ReadOnlySpan<byte> frame, byte expectedSlaveId, FunctionCode expectedFunctionCode)` — returns the data bytes after the byte-count field
  - `static bool FunctionCodeExtensions.IsBitFunction(this FunctionCode fc)` — true for `ReadCoils` and `ReadDiscreteInputs`

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Protocol/RtuFramerTests.cs`:

```csharp
using EsModbus.Core.Protocol;

namespace EsModbus.Core.Tests.Protocol;

public class RtuFramerTests
{
    [Fact]
    public void BuildReadRequestProducesSlaveFunctionAddressQuantityAndCrc()
    {
        byte[] frame = RtuFramer.BuildReadRequest(0x11, FunctionCode.ReadHoldingRegisters, 0x006B, 0x0003);

        // The canonical Modbus spec example. CRC value 0x8776, transmitted low
        // byte first, so the frame ends 0x76 0x87.
        Assert.Equal(new byte[] { 0x11, 0x03, 0x00, 0x6B, 0x00, 0x03, 0x76, 0x87 }, frame);
    }

    [Fact]
    public void ParseReadResponseReturnsPayloadBytes()
    {
        byte[] frame = ModbusCrc.Append(new byte[] { 0x11, 0x03, 0x06, 0xAE, 0x41, 0x56, 0x52, 0x43, 0x40 });

        byte[] payload = RtuFramer.ParseReadResponse(frame, 0x11, FunctionCode.ReadHoldingRegisters);

        Assert.Equal(new byte[] { 0xAE, 0x41, 0x56, 0x52, 0x43, 0x40 }, payload);
    }

    [Fact]
    public void ParseReadResponseThrowsOnBadCrc()
    {
        byte[] frame = ModbusCrc.Append(new byte[] { 0x11, 0x03, 0x02, 0x00, 0x2A });
        frame[^1] ^= 0xFF;

        Assert.Throws<ModbusCrcException>(
            () => RtuFramer.ParseReadResponse(frame, 0x11, FunctionCode.ReadHoldingRegisters));
    }

    [Fact]
    public void ParseReadResponseThrowsOnExceptionResponseAndCarriesTheCode()
    {
        // Function code 0x03 with the high bit set, exception 0x02 illegal data address.
        byte[] frame = ModbusCrc.Append(new byte[] { 0x11, 0x83, 0x02 });

        var error = Assert.Throws<ModbusExceptionResponseException>(
            () => RtuFramer.ParseReadResponse(frame, 0x11, FunctionCode.ReadHoldingRegisters));

        Assert.Equal(ModbusExceptionCode.IllegalDataAddress, error.Code);
    }

    [Fact]
    public void ParseReadResponseThrowsWhenSlaveIdDoesNotMatch()
    {
        byte[] frame = ModbusCrc.Append(new byte[] { 0x12, 0x03, 0x02, 0x00, 0x2A });

        Assert.Throws<ModbusFramingException>(
            () => RtuFramer.ParseReadResponse(frame, 0x11, FunctionCode.ReadHoldingRegisters));
    }

    [Fact]
    public void ParseReadResponseThrowsWhenByteCountDisagreesWithFrameLength()
    {
        byte[] frame = ModbusCrc.Append(new byte[] { 0x11, 0x03, 0x06, 0x00, 0x2A });

        Assert.Throws<ModbusFramingException>(
            () => RtuFramer.ParseReadResponse(frame, 0x11, FunctionCode.ReadHoldingRegisters));
    }

    [Theory]
    [InlineData(FunctionCode.ReadCoils, true)]
    [InlineData(FunctionCode.ReadDiscreteInputs, true)]
    [InlineData(FunctionCode.ReadHoldingRegisters, false)]
    [InlineData(FunctionCode.ReadInputRegisters, false)]
    public void IsBitFunctionClassifiesReadFunctions(FunctionCode functionCode, bool expected)
    {
        Assert.Equal(expected, functionCode.IsBitFunction());
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --filter RtuFramerTests`
Expected: FAIL, `RtuFramer` does not exist.

- [ ] **Step 3: Write the enums**

`src/EsModbus.Core/Protocol/FunctionCode.cs`:

```csharp
namespace EsModbus.Core.Protocol;

public enum FunctionCode : byte
{
    ReadCoils = 0x01,
    ReadDiscreteInputs = 0x02,
    ReadHoldingRegisters = 0x03,
    ReadInputRegisters = 0x04,
    WriteSingleCoil = 0x05,
    WriteSingleRegister = 0x06,
    WriteMultipleCoils = 0x0F,
    WriteMultipleRegisters = 0x10,
}

public enum ModbusExceptionCode : byte
{
    None = 0x00,
    IllegalFunction = 0x01,
    IllegalDataAddress = 0x02,
    IllegalDataValue = 0x03,
    SlaveDeviceFailure = 0x04,
    Acknowledge = 0x05,
    SlaveDeviceBusy = 0x06,
    MemoryParityError = 0x08,
    GatewayPathUnavailable = 0x0A,
    GatewayTargetFailedToRespond = 0x0B,
}

public static class FunctionCodeExtensions
{
    /// <summary>True when the function returns packed bits rather than 16-bit registers.</summary>
    public static bool IsBitFunction(this FunctionCode functionCode) =>
        functionCode is FunctionCode.ReadCoils or FunctionCode.ReadDiscreteInputs;
}
```

- [ ] **Step 4: Write the exception types**

`src/EsModbus.Core/Protocol/ModbusExceptions.cs`:

```csharp
namespace EsModbus.Core.Protocol;

public abstract class ModbusProtocolException(string message) : Exception(message);

/// <summary>No response, or an incomplete response, arrived within the timeout.</summary>
public sealed class ModbusTimeoutException(string message) : ModbusProtocolException(message);

/// <summary>A frame arrived but its CRC did not match. Usually cabling or termination.</summary>
public sealed class ModbusCrcException(string message) : ModbusProtocolException(message);

/// <summary>A frame arrived but its structure was wrong: bad slave id, function or length.</summary>
public sealed class ModbusFramingException(string message) : ModbusProtocolException(message);

/// <summary>The slave answered with an exception response. The request itself was rejected.</summary>
public sealed class ModbusExceptionResponseException(ModbusExceptionCode code)
    : ModbusProtocolException($"Modbus exception response: {code}.")
{
    public ModbusExceptionCode Code { get; } = code;
}
```

- [ ] **Step 5: Write the framer**

`src/EsModbus.Core/Protocol/RtuFramer.cs`:

```csharp
using System.Buffers.Binary;

namespace EsModbus.Core.Protocol;

/// <summary>Builds RTU request frames and validates response frames.</summary>
public static class RtuFramer
{
    /// <summary>Set in the returned function code byte when the slave rejects a request.</summary>
    private const byte ExceptionFlag = 0x80;

    public static byte[] BuildReadRequest(
        byte slaveId,
        FunctionCode functionCode,
        ushort startAddress,
        ushort quantity)
    {
        Span<byte> payload = stackalloc byte[6];
        payload[0] = slaveId;
        payload[1] = (byte)functionCode;
        BinaryPrimitives.WriteUInt16BigEndian(payload[2..4], startAddress);
        BinaryPrimitives.WriteUInt16BigEndian(payload[4..6], quantity);

        return ModbusCrc.Append(payload);
    }

    public static bool IsExceptionFunctionCode(byte raw) => (raw & ExceptionFlag) != 0;

    public static byte[] ParseReadResponse(
        ReadOnlySpan<byte> frame,
        byte expectedSlaveId,
        FunctionCode expectedFunctionCode)
    {
        if (frame.Length < 5)
        {
            throw new ModbusFramingException(
                $"Response frame is {frame.Length} bytes, too short to be valid.");
        }

        if (!ModbusCrc.IsValid(frame))
        {
            throw new ModbusCrcException("Response CRC did not match.");
        }

        if (frame[0] != expectedSlaveId)
        {
            throw new ModbusFramingException(
                $"Response came from slave {frame[0]}, expected {expectedSlaveId}.");
        }

        if (IsExceptionFunctionCode(frame[1]))
        {
            throw new ModbusExceptionResponseException((ModbusExceptionCode)frame[2]);
        }

        if (frame[1] != (byte)expectedFunctionCode)
        {
            throw new ModbusFramingException(
                $"Response function code was 0x{frame[1]:X2}, expected 0x{(byte)expectedFunctionCode:X2}.");
        }

        int byteCount = frame[2];

        // slave + function + byte count + payload + CRC
        if (frame.Length != byteCount + 5)
        {
            throw new ModbusFramingException(
                $"Byte count {byteCount} disagrees with frame length {frame.Length}.");
        }

        return frame.Slice(3, byteCount).ToArray();
    }
}
```

- [ ] **Step 6: Run the tests to verify they pass**

Run: `dotnet test --filter RtuFramerTests`
Expected: PASS, 10 tests.

- [ ] **Step 7: Commit**

```bash
git add src/EsModbus.Core/Protocol tests/EsModbus.Core.Tests/Protocol
git commit -m "feat: add Modbus function codes, protocol exceptions and RTU framer"
```

---

### Task 4: The transport seam

**Files:**
- Create: `src/EsModbus.Core/Transport/ISerialTransport.cs`
- Create: `src/EsModbus.Core/Transport/SerialPortTransport.cs`
- Create: `src/EsModbus.Core/Transport/SerialSettings.cs`
- Test: `tests/EsModbus.Core.Tests/Transport/FakeSerialTransport.cs`
- Test: `tests/EsModbus.Core.Tests/Transport/FakeSerialTransportTests.cs`

`FakeSerialTransport` lives in the test project because nothing in production ships it. Every later engine test depends on it, so it is built and tested here.

**Interfaces:**
- Consumes: nothing.
- Produces:
  - `interface ISerialTransport : IDisposable` with `bool IsOpen { get; }`, `void Open()`, `void Close()`, `void DiscardBuffers()`, `void Write(byte[] data)`, `int Read(byte[] buffer, int offset, int count, TimeSpan timeout)` returning the number of bytes actually read, which may be fewer than requested on timeout
  - `sealed class SerialSettings` with `string PortName`, `int BaudRate`, `Parity Parity`, `int DataBits`, `StopBits StopBits`
  - `sealed class SerialPortTransport(SerialSettings settings) : ISerialTransport`
  - `sealed class FakeSerialTransport : ISerialTransport` with `List<byte[]> Written { get; }`, `void EnqueueResponse(byte[] response)`, `void EnqueueTimeout()`, `void EnqueuePortLoss()`, `int OpenCount { get; }`

`SerialPortTransport` throws `IOException` when the port vanishes; `FakeSerialTransport.EnqueuePortLoss` reproduces that.

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Transport/FakeSerialTransportTests.cs`:

```csharp
using EsModbus.Core.Transport;

namespace EsModbus.Core.Tests.Transport;

public class FakeSerialTransportTests
{
    [Fact]
    public void ReadReturnsTheEnqueuedResponse()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(new byte[] { 0x01, 0x02, 0x03 });
        transport.Open();

        byte[] buffer = new byte[8];
        int read = transport.Read(buffer, 0, 3, TimeSpan.FromMilliseconds(10));

        Assert.Equal(3, read);
        Assert.Equal(new byte[] { 0x01, 0x02, 0x03 }, buffer[..3]);
    }

    [Fact]
    public void ReadDrainsOneResponseAcrossSeveralCalls()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(new byte[] { 0x11, 0x03, 0x02, 0x00, 0x2A });
        transport.Open();

        byte[] buffer = new byte[8];
        Assert.Equal(2, transport.Read(buffer, 0, 2, TimeSpan.FromMilliseconds(10)));
        Assert.Equal(3, transport.Read(buffer, 2, 3, TimeSpan.FromMilliseconds(10)));
        Assert.Equal(new byte[] { 0x11, 0x03, 0x02, 0x00, 0x2A }, buffer[..5]);
    }

    [Fact]
    public void ReadReturnsZeroWhenATimeoutIsEnqueued()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueTimeout();
        transport.Open();

        Assert.Equal(0, transport.Read(new byte[8], 0, 5, TimeSpan.FromMilliseconds(10)));
    }

    [Fact]
    public void ReadThrowsIoExceptionWhenPortLossIsEnqueued()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueuePortLoss();
        transport.Open();

        Assert.Throws<IOException>(
            () => transport.Read(new byte[8], 0, 5, TimeSpan.FromMilliseconds(10)));
    }

    [Fact]
    public void WriteRecordsEveryFrameInOrder()
    {
        var transport = new FakeSerialTransport();
        transport.Open();

        transport.Write(new byte[] { 0xAA });
        transport.Write(new byte[] { 0xBB, 0xCC });

        Assert.Equal(2, transport.Written.Count);
        Assert.Equal(new byte[] { 0xAA }, transport.Written[0]);
        Assert.Equal(new byte[] { 0xBB, 0xCC }, transport.Written[1]);
    }

    [Fact]
    public void OpenAndCloseTrackState()
    {
        var transport = new FakeSerialTransport();
        Assert.False(transport.IsOpen);

        transport.Open();
        Assert.True(transport.IsOpen);
        Assert.Equal(1, transport.OpenCount);

        transport.Close();
        Assert.False(transport.IsOpen);
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --filter FakeSerialTransportTests`
Expected: FAIL, `ISerialTransport` does not exist.

- [ ] **Step 3: Write the interface and settings**

`src/EsModbus.Core/Transport/ISerialTransport.cs`:

```csharp
namespace EsModbus.Core.Transport;

/// <summary>
/// The hardware seam. Everything above this interface is testable without a serial port.
/// Implementations throw <see cref="IOException"/> when the underlying port disappears.
/// </summary>
public interface ISerialTransport : IDisposable
{
    bool IsOpen { get; }

    void Open();

    void Close();

    /// <summary>Drops anything left in the driver buffers before starting a transaction.</summary>
    void DiscardBuffers();

    void Write(byte[] data);

    /// <summary>
    /// Reads up to <paramref name="count"/> bytes. Returns the number actually read,
    /// which is fewer than requested when <paramref name="timeout"/> elapses first.
    /// </summary>
    int Read(byte[] buffer, int offset, int count, TimeSpan timeout);
}
```

`src/EsModbus.Core/Transport/SerialSettings.cs`:

```csharp
using System.IO.Ports;

namespace EsModbus.Core.Transport;

public sealed class SerialSettings
{
    public string PortName { get; set; } = "COM1";

    public int BaudRate { get; set; } = 9600;

    public Parity Parity { get; set; } = Parity.None;

    public int DataBits { get; set; } = 8;

    public StopBits StopBits { get; set; } = StopBits.One;

    /// <summary>
    /// Silence required between frames. RTU specifies 3.5 character times; below
    /// 19200 baud that is derived from the baud rate, above it the standard fixes
    /// it at 1.75 ms.
    /// </summary>
    public TimeSpan InterFrameDelay()
    {
        if (BaudRate > 19200)
        {
            return TimeSpan.FromMilliseconds(1.75);
        }

        int bitsPerCharacter = 1 + DataBits + (Parity == Parity.None ? 0 : 1)
            + (StopBits == StopBits.Two ? 2 : 1);
        double milliseconds = 3.5 * bitsPerCharacter * 1000.0 / BaudRate;
        return TimeSpan.FromMilliseconds(milliseconds);
    }
}
```

- [ ] **Step 4: Write the real transport**

`src/EsModbus.Core/Transport/SerialPortTransport.cs`:

```csharp
using System.Diagnostics;
using System.IO.Ports;

namespace EsModbus.Core.Transport;

public sealed class SerialPortTransport(SerialSettings settings) : ISerialTransport
{
    private SerialPort? port;

    public bool IsOpen => port is { IsOpen: true };

    public void Open()
    {
        Close();

        port = new SerialPort(
            settings.PortName,
            settings.BaudRate,
            settings.Parity,
            settings.DataBits,
            settings.StopBits);

        port.Open();
    }

    public void Close()
    {
        port?.Dispose();
        port = null;
    }

    public void DiscardBuffers()
    {
        if (port is { IsOpen: true })
        {
            port.DiscardInBuffer();
            port.DiscardOutBuffer();
        }
    }

    public void Write(byte[] data)
    {
        if (port is not { IsOpen: true })
        {
            throw new IOException($"Port {settings.PortName} is not open.");
        }

        port.Write(data, 0, data.Length);
    }

    public int Read(byte[] buffer, int offset, int count, TimeSpan timeout)
    {
        if (port is not { IsOpen: true })
        {
            throw new IOException($"Port {settings.PortName} is not open.");
        }

        int total = 0;
        Stopwatch elapsed = Stopwatch.StartNew();

        while (total < count)
        {
            TimeSpan remaining = timeout - elapsed.Elapsed;

            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            port.ReadTimeout = Math.Max(1, (int)remaining.TotalMilliseconds);

            try
            {
                int read = port.Read(buffer, offset + total, count - total);

                if (read <= 0)
                {
                    break;
                }

                total += read;
            }
            catch (TimeoutException)
            {
                break;
            }
        }

        return total;
    }

    public void Dispose() => Close();
}
```

- [ ] **Step 5: Write the fake transport**

`tests/EsModbus.Core.Tests/Transport/FakeSerialTransport.cs`:

```csharp
using EsModbus.Core.Transport;

namespace EsModbus.Core.Tests.Transport;

/// <summary>
/// Replays scripted byte sequences so protocol and engine behaviour, including
/// every failure mode, is verifiable with no hardware attached.
/// </summary>
public sealed class FakeSerialTransport : ISerialTransport
{
    private enum ScriptKind
    {
        Response,
        Timeout,
        PortLoss,
    }

    private readonly record struct ScriptStep(ScriptKind Kind, byte[] Data);

    private readonly Queue<ScriptStep> script = new();
    private byte[] current = [];
    private int currentOffset;

    public List<byte[]> Written { get; } = [];

    public int OpenCount { get; private set; }

    public bool IsOpen { get; private set; }

    public void EnqueueResponse(byte[] response) =>
        script.Enqueue(new ScriptStep(ScriptKind.Response, response));

    public void EnqueueTimeout() =>
        script.Enqueue(new ScriptStep(ScriptKind.Timeout, []));

    public void EnqueuePortLoss() =>
        script.Enqueue(new ScriptStep(ScriptKind.PortLoss, []));

    public void Open()
    {
        IsOpen = true;
        OpenCount++;
    }

    public void Close() => IsOpen = false;

    public void DiscardBuffers()
    {
        current = [];
        currentOffset = 0;
    }

    public void Write(byte[] data) => Written.Add(data);

    public int Read(byte[] buffer, int offset, int count, TimeSpan timeout)
    {
        if (currentOffset >= current.Length)
        {
            if (script.Count == 0)
            {
                return 0;
            }

            ScriptStep step = script.Dequeue();

            if (step.Kind == ScriptKind.Timeout)
            {
                return 0;
            }

            if (step.Kind == ScriptKind.PortLoss)
            {
                IsOpen = false;
                throw new IOException("Simulated port loss.");
            }

            current = step.Data;
            currentOffset = 0;
        }

        int available = Math.Min(count, current.Length - currentOffset);
        Array.Copy(current, currentOffset, buffer, offset, available);
        currentOffset += available;
        return available;
    }

    public void Dispose() => Close();
}
```

- [ ] **Step 6: Run the tests to verify they pass**

Run: `dotnet test --filter FakeSerialTransportTests`
Expected: PASS, 6 tests.

- [ ] **Step 7: Commit**

```bash
git add src/EsModbus.Core/Transport tests/EsModbus.Core.Tests/Transport
git commit -m "feat: add serial transport seam with real and fake implementations"
```

---

### Task 5: Modbus RTU read client

**Files:**
- Create: `src/EsModbus.Core/Protocol/ModbusRtuClient.cs`
- Test: `tests/EsModbus.Core.Tests/Protocol/ModbusRtuClientTests.cs`

Phase 1 reads only. Write functions belong to Phase 2 and are deliberately absent.

**Interfaces:**
- Consumes: `ISerialTransport` (Task 4), `RtuFramer`, `FunctionCode`, the protocol exceptions (Task 3).
- Produces:
  - `sealed class ModbusRtuClient(ISerialTransport transport, TimeSpan responseTimeout)`
  - `ushort[] ReadRegisters(byte slaveId, FunctionCode functionCode, ushort startAddress, ushort quantity)` — for `ReadHoldingRegisters` and `ReadInputRegisters`
  - `bool[] ReadBits(byte slaveId, FunctionCode functionCode, ushort startAddress, ushort quantity)` — for `ReadCoils` and `ReadDiscreteInputs`

Both throw `ModbusTimeoutException`, `ModbusCrcException`, `ModbusFramingException` or `ModbusExceptionResponseException`. Neither retries; retry policy is the `ChannelWorker`'s job in Task 14.

Response length is not known in advance, so the client reads the three-byte header first, branches on the exception flag, and only then reads the remainder.

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Protocol/ModbusRtuClientTests.cs`:

```csharp
using EsModbus.Core.Protocol;
using EsModbus.Core.Tests.Transport;

namespace EsModbus.Core.Tests.Protocol;

public class ModbusRtuClientTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(50);

    private static ModbusRtuClient CreateClient(FakeSerialTransport transport)
    {
        transport.Open();
        return new ModbusRtuClient(transport, Timeout);
    }

    [Fact]
    public void ReadRegistersSendsTheCorrectRequest()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x11, 0x03, 0x02, 0x00, 0x2A]));
        ModbusRtuClient client = CreateClient(transport);

        client.ReadRegisters(0x11, FunctionCode.ReadHoldingRegisters, 0x006B, 1);

        Assert.Single(transport.Written);
        Assert.Equal(
            RtuFramer.BuildReadRequest(0x11, FunctionCode.ReadHoldingRegisters, 0x006B, 1),
            transport.Written[0]);
    }

    [Fact]
    public void ReadRegistersDecodesBigEndianWords()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x11, 0x03, 0x04, 0x00, 0x2A, 0x01, 0x02]));
        ModbusRtuClient client = CreateClient(transport);

        ushort[] registers = client.ReadRegisters(0x11, FunctionCode.ReadHoldingRegisters, 0, 2);

        Assert.Equal([(ushort)0x002A, (ushort)0x0102], registers);
    }

    [Fact]
    public void ReadBitsUnpacksLeastSignificantBitFirst()
    {
        // One byte 0b0000_1101 for five coils: on, off, on, on, off.
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x11, 0x01, 0x01, 0x0D]));
        ModbusRtuClient client = CreateClient(transport);

        bool[] bits = client.ReadBits(0x11, FunctionCode.ReadCoils, 0, 5);

        Assert.Equal([true, false, true, true, false], bits);
    }

    [Fact]
    public void ReadRegistersThrowsTimeoutWhenNothingArrives()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueTimeout();
        ModbusRtuClient client = CreateClient(transport);

        Assert.Throws<ModbusTimeoutException>(
            () => client.ReadRegisters(0x11, FunctionCode.ReadHoldingRegisters, 0, 1));
    }

    [Fact]
    public void ReadRegistersThrowsTimeoutOnATruncatedResponse()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse([0x11, 0x03, 0x04, 0x00]);
        ModbusRtuClient client = CreateClient(transport);

        Assert.Throws<ModbusTimeoutException>(
            () => client.ReadRegisters(0x11, FunctionCode.ReadHoldingRegisters, 0, 2));
    }

    [Fact]
    public void ReadRegistersSurfacesAnExceptionResponse()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x11, 0x83, 0x02]));
        ModbusRtuClient client = CreateClient(transport);

        var error = Assert.Throws<ModbusExceptionResponseException>(
            () => client.ReadRegisters(0x11, FunctionCode.ReadHoldingRegisters, 0, 1));

        Assert.Equal(ModbusExceptionCode.IllegalDataAddress, error.Code);
    }

    [Fact]
    public void ReadRegistersRejectsABitFunction()
    {
        var transport = new FakeSerialTransport();
        ModbusRtuClient client = CreateClient(transport);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => client.ReadRegisters(0x11, FunctionCode.ReadCoils, 0, 1));
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --filter ModbusRtuClientTests`
Expected: FAIL, `ModbusRtuClient` does not exist.

- [ ] **Step 3: Write the implementation**

`src/EsModbus.Core/Protocol/ModbusRtuClient.cs`:

```csharp
using System.Buffers.Binary;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Protocol;

/// <summary>
/// Executes a single Modbus RTU read transaction over a transport. Performs no
/// retries and no scheduling; <c>ChannelWorker</c> owns both of those policies.
/// </summary>
public sealed class ModbusRtuClient(ISerialTransport transport, TimeSpan responseTimeout)
{
    private const int HeaderLength = 3;
    private const int CrcLength = 2;
    private const int ExceptionFrameLength = 5;

    public ushort[] ReadRegisters(
        byte slaveId,
        FunctionCode functionCode,
        ushort startAddress,
        ushort quantity)
    {
        if (functionCode is not (FunctionCode.ReadHoldingRegisters or FunctionCode.ReadInputRegisters))
        {
            throw new ArgumentOutOfRangeException(
                nameof(functionCode),
                functionCode,
                "ReadRegisters supports only ReadHoldingRegisters and ReadInputRegisters.");
        }

        byte[] payload = Transact(slaveId, functionCode, startAddress, quantity);

        if (payload.Length != quantity * 2)
        {
            throw new ModbusFramingException(
                $"Expected {quantity * 2} data bytes, received {payload.Length}.");
        }

        ushort[] registers = new ushort[quantity];

        for (int i = 0; i < quantity; i++)
        {
            registers[i] = BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(i * 2, 2));
        }

        return registers;
    }

    public bool[] ReadBits(
        byte slaveId,
        FunctionCode functionCode,
        ushort startAddress,
        ushort quantity)
    {
        if (!functionCode.IsBitFunction())
        {
            throw new ArgumentOutOfRangeException(
                nameof(functionCode),
                functionCode,
                "ReadBits supports only ReadCoils and ReadDiscreteInputs.");
        }

        byte[] payload = Transact(slaveId, functionCode, startAddress, quantity);
        int expectedBytes = (quantity + 7) / 8;

        if (payload.Length != expectedBytes)
        {
            throw new ModbusFramingException(
                $"Expected {expectedBytes} data bytes, received {payload.Length}.");
        }

        bool[] bits = new bool[quantity];

        for (int i = 0; i < quantity; i++)
        {
            bits[i] = (payload[i / 8] & (1 << (i % 8))) != 0;
        }

        return bits;
    }

    private byte[] Transact(
        byte slaveId,
        FunctionCode functionCode,
        ushort startAddress,
        ushort quantity)
    {
        transport.DiscardBuffers();
        transport.Write(RtuFramer.BuildReadRequest(slaveId, functionCode, startAddress, quantity));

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

    private byte[] ReadExactly(int count)
    {
        byte[] buffer = new byte[count];
        int total = 0;

        while (total < count)
        {
            int read = transport.Read(buffer, total, count - total, responseTimeout);

            if (read <= 0)
            {
                throw new ModbusTimeoutException(
                    $"Received {total} of {count} expected bytes before the timeout elapsed.");
            }

            total += read;
        }

        return buffer;
    }
}
```

- [ ] **Step 4: Run the tests to verify they pass**

Run: `dotnet test --filter ModbusRtuClientTests`
Expected: PASS, 7 tests.

- [ ] **Step 5: Commit**

```bash
git add src/EsModbus.Core/Protocol/ModbusRtuClient.cs tests/EsModbus.Core.Tests/Protocol/ModbusRtuClientTests.cs
git commit -m "feat: add Modbus RTU read client over the transport seam"
```

---

### Task 6: Value types and the profile model

**Files:**
- Create: `src/EsModbus.Core/Values/TagValue.cs`
- Create: `src/EsModbus.Core/Profiles/DeviceProfile.cs`
- Create: `src/EsModbus.Core/Profiles/TagLayout.cs`
- Test: `tests/EsModbus.Core.Tests/Profiles/TagLayoutTests.cs`

**Interfaces:**
- Consumes: `FunctionCode` (Task 3).
- Produces:
  - `enum ModbusDataType { Bool, Int16, UInt16, Int32, UInt32, Float32, String }`
  - `enum WordOrder { HighWordFirst, LowWordFirst }` — applies to 32-bit types only
  - `enum TagQuality { Good, Bad, Stale, Uncertain }`
  - `enum TagAccess { ReadOnly, ReadWrite, WriteOnly }`
  - `readonly record struct TagSample(double Value, string? Text, TagQuality Quality, DateTimeOffset TimestampUtc)`
  - `sealed class PollGroupDefinition { string Name; int IntervalMs; }`
  - `sealed class TagDefinition` — every field from spec §4.1
  - `sealed class DeviceProfile` — `SchemaVersion`, `Id`, `Name`, `Vendor`, `Version`, `MaxRegistersPerRequest`, `PollGroups`, `Tags`
  - `static int TagLayout.RegisterCount(TagDefinition tag)`
  - `static ushort TagLayout.EndAddressExclusive(TagDefinition tag)`

Numeric values, including booleans as 0 or 1, live in `TagSample.Value`. `Text` is non-null only for `String` tags. This keeps the grid, the trend buffer and the CSV writer uniform.

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Profiles/TagLayoutTests.cs`:

```csharp
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Values;

namespace EsModbus.Core.Tests.Profiles;

public class TagLayoutTests
{
    [Theory]
    [InlineData(ModbusDataType.Bool, 1)]
    [InlineData(ModbusDataType.Int16, 1)]
    [InlineData(ModbusDataType.UInt16, 1)]
    [InlineData(ModbusDataType.Int32, 2)]
    [InlineData(ModbusDataType.UInt32, 2)]
    [InlineData(ModbusDataType.Float32, 2)]
    public void RegisterCountMatchesTheDataTypeWidth(ModbusDataType dataType, int expected)
    {
        var tag = new TagDefinition { Name = "t", DataType = dataType };

        Assert.Equal(expected, TagLayout.RegisterCount(tag));
    }

    [Fact]
    public void RegisterCountForAStringIsHalfItsLengthRoundedUp()
    {
        var tag = new TagDefinition
        {
            Name = "serial",
            DataType = ModbusDataType.String,
            StringLength = 9,
        };

        Assert.Equal(5, TagLayout.RegisterCount(tag));
    }

    [Fact]
    public void EndAddressExclusiveIsAddressPlusRegisterCount()
    {
        var tag = new TagDefinition
        {
            Name = "energy",
            Address = 100,
            DataType = ModbusDataType.UInt32,
        };

        Assert.Equal(102, TagLayout.EndAddressExclusive(tag));
    }

    [Fact]
    public void ADefaultTagIsAReadOnlyBigEndianHoldingRegisterWithUnitScale()
    {
        var tag = new TagDefinition { Name = "t" };

        Assert.Equal(FunctionCode.ReadHoldingRegisters, tag.FunctionCode);
        Assert.Equal(WordOrder.HighWordFirst, tag.WordOrder);
        Assert.Equal(TagAccess.ReadOnly, tag.Access);
        Assert.Equal(1.0, tag.Scale);
        Assert.Equal(0.0, tag.Offset);
        Assert.Null(tag.BitIndex);
    }

    [Fact]
    public void ADefaultProfileIsSchemaVersionOneAndAllowsTheProtocolMaximum()
    {
        var profile = new DeviceProfile { Id = "p", Name = "P" };

        Assert.Equal(1, profile.SchemaVersion);
        Assert.Equal(125, profile.MaxRegistersPerRequest);
        Assert.Empty(profile.Tags);
        Assert.Empty(profile.PollGroups);
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --filter TagLayoutTests`
Expected: FAIL, `TagDefinition` does not exist.

- [ ] **Step 3: Write the value types**

`src/EsModbus.Core/Values/TagValue.cs`:

```csharp
namespace EsModbus.Core.Values;

public enum ModbusDataType
{
    Bool,
    Int16,
    UInt16,
    Int32,
    UInt32,
    Float32,
    String,
}

/// <summary>Register order within a 32-bit value. Vendors disagree, so it is per tag.</summary>
public enum WordOrder
{
    HighWordFirst,
    LowWordFirst,
}

public enum TagQuality
{
    Good,
    Bad,
    Stale,
    Uncertain,
}

public enum TagAccess
{
    ReadOnly,
    ReadWrite,
    WriteOnly,
}

/// <summary>
/// One decoded reading. Numeric values, including booleans as 0 or 1, live in
/// <see cref="Value"/>; <see cref="Text"/> is populated only for string tags.
/// </summary>
public readonly record struct TagSample(
    double Value,
    string? Text,
    TagQuality Quality,
    DateTimeOffset TimestampUtc)
{
    public static TagSample Bad(DateTimeOffset timestampUtc) =>
        new(double.NaN, null, TagQuality.Bad, timestampUtc);
}
```

- [ ] **Step 4: Write the profile model**

`src/EsModbus.Core/Profiles/DeviceProfile.cs`:

```csharp
using EsModbus.Core.Protocol;
using EsModbus.Core.Values;

namespace EsModbus.Core.Profiles;

/// <summary>A named set of tags polled together at one interval.</summary>
public sealed class PollGroupDefinition
{
    public required string Name { get; set; }

    public int IntervalMs { get; set; } = 1000;
}

public sealed class TagDefinition
{
    public required string Name { get; set; }

    public string Description { get; set; } = string.Empty;

    public string Unit { get; set; } = string.Empty;

    public FunctionCode FunctionCode { get; set; } = FunctionCode.ReadHoldingRegisters;

    /// <summary>Zero-based PDU offset. 40001 is 0, 40010 is 9.</summary>
    public ushort Address { get; set; }

    public ModbusDataType DataType { get; set; } = ModbusDataType.UInt16;

    public WordOrder WordOrder { get; set; } = WordOrder.HighWordFirst;

    /// <summary>Selects one bit from a packed status word. Null means the whole value.</summary>
    public int? BitIndex { get; set; }

    /// <summary>Character count for <see cref="ModbusDataType.String"/> tags.</summary>
    public int StringLength { get; set; }

    public double Scale { get; set; } = 1.0;

    public double Offset { get; set; }

    /// <summary>Persisted in Phase 1, enforced in Phase 2.</summary>
    public TagAccess Access { get; set; } = TagAccess.ReadOnly;

    /// <summary>Persisted in Phase 1, enforced in Phase 2.</summary>
    public double? Min { get; set; }

    /// <summary>Persisted in Phase 1, enforced in Phase 2.</summary>
    public double? Max { get; set; }

    /// <summary>Persisted in Phase 1, enforced in Phase 2.</summary>
    public Dictionary<int, string>? EnumMap { get; set; }

    public string PollGroup { get; set; } = "default";
}

public sealed class DeviceProfile
{
    public int SchemaVersion { get; set; } = 1;

    public required string Id { get; set; }

    public required string Name { get; set; }

    public string Vendor { get; set; } = string.Empty;

    public string Version { get; set; } = string.Empty;

    /// <summary>
    /// The protocol allows 125 registers per read, but many devices answer with an
    /// exception well below that, so it is per profile.
    /// </summary>
    public int MaxRegistersPerRequest { get; set; } = 125;

    public List<PollGroupDefinition> PollGroups { get; set; } = [];

    public List<TagDefinition> Tags { get; set; } = [];
}
```

- [ ] **Step 5: Write the layout helper**

`src/EsModbus.Core/Profiles/TagLayout.cs`:

```csharp
using EsModbus.Core.Values;

namespace EsModbus.Core.Profiles;

/// <summary>How many registers a tag occupies, and where it ends.</summary>
public static class TagLayout
{
    public static int RegisterCount(TagDefinition tag) => tag.DataType switch
    {
        ModbusDataType.Bool => 1,
        ModbusDataType.Int16 => 1,
        ModbusDataType.UInt16 => 1,
        ModbusDataType.Int32 => 2,
        ModbusDataType.UInt32 => 2,
        ModbusDataType.Float32 => 2,
        ModbusDataType.String => (tag.StringLength + 1) / 2,
        _ => throw new ArgumentOutOfRangeException(nameof(tag), tag.DataType, "Unknown data type."),
    };

    public static ushort EndAddressExclusive(TagDefinition tag) =>
        (ushort)(tag.Address + RegisterCount(tag));
}
```

- [ ] **Step 6: Run the tests to verify they pass**

Run: `dotnet test --filter TagLayoutTests`
Expected: PASS, 10 tests.

- [ ] **Step 7: Commit**

```bash
git add src/EsModbus.Core/Values src/EsModbus.Core/Profiles tests/EsModbus.Core.Tests/Profiles
git commit -m "feat: add tag value types and the device profile model"
```

---

### Task 7: Tag value decoding

**Files:**
- Create: `src/EsModbus.Core/Values/TagValueDecoder.cs`
- Test: `tests/EsModbus.Core.Tests/Values/TagValueDecoderTests.cs`

**Interfaces:**
- Consumes: `TagDefinition`, `TagLayout` (Task 6).
- Produces:
  - `static TagSample TagValueDecoder.DecodeRegisters(TagDefinition tag, ushort[] registers, int offset, DateTimeOffset timestampUtc)`
  - `static TagSample TagValueDecoder.DecodeBit(TagDefinition tag, bool[] bits, int offset, DateTimeOffset timestampUtc)`

Order of operations for registers: assemble the raw words honouring `WordOrder`, reinterpret per `DataType`, apply `BitIndex` if set, then apply `Scale` and `Offset`. Scaling is skipped for `String` and for bit-selected values, where it is meaningless.

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Values/TagValueDecoderTests.cs`:

```csharp
using EsModbus.Core.Profiles;
using EsModbus.Core.Values;

namespace EsModbus.Core.Tests.Values;

public class TagValueDecoderTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch;

    [Fact]
    public void UInt16DecodesDirectly()
    {
        var tag = new TagDefinition { Name = "t", DataType = ModbusDataType.UInt16 };

        TagSample sample = TagValueDecoder.DecodeRegisters(tag, [0xFFFF], 0, At);

        Assert.Equal(65535, sample.Value);
        Assert.Equal(TagQuality.Good, sample.Quality);
    }

    [Fact]
    public void Int16DecodesAsSigned()
    {
        var tag = new TagDefinition { Name = "t", DataType = ModbusDataType.Int16 };

        Assert.Equal(-1, TagValueDecoder.DecodeRegisters(tag, [0xFFFF], 0, At).Value);
    }

    [Fact]
    public void UInt32HighWordFirstCombinesInRegisterOrder()
    {
        var tag = new TagDefinition
        {
            Name = "t",
            DataType = ModbusDataType.UInt32,
            WordOrder = WordOrder.HighWordFirst,
        };

        Assert.Equal(0x00010002u, TagValueDecoder.DecodeRegisters(tag, [0x0001, 0x0002], 0, At).Value);
    }

    [Fact]
    public void UInt32LowWordFirstSwapsTheWords()
    {
        var tag = new TagDefinition
        {
            Name = "t",
            DataType = ModbusDataType.UInt32,
            WordOrder = WordOrder.LowWordFirst,
        };

        Assert.Equal(0x00020001u, TagValueDecoder.DecodeRegisters(tag, [0x0001, 0x0002], 0, At).Value);
    }

    [Fact]
    public void Float32DecodesIeee754()
    {
        var tag = new TagDefinition { Name = "t", DataType = ModbusDataType.Float32 };

        // 0x42480000 is 50.0f
        TagSample sample = TagValueDecoder.DecodeRegisters(tag, [0x4248, 0x0000], 0, At);

        Assert.Equal(50.0, sample.Value, 5);
    }

    [Fact]
    public void ScaleAndOffsetAreApplied()
    {
        var tag = new TagDefinition
        {
            Name = "temperature",
            DataType = ModbusDataType.Int16,
            Scale = 0.01,
            Offset = -5.0,
        };

        // 1234 * 0.01 - 5.0
        Assert.Equal(7.34, TagValueDecoder.DecodeRegisters(tag, [1234], 0, At).Value, 5);
    }

    [Fact]
    public void BitIndexSelectsOneBitOfAStatusWordAndIgnoresScaling()
    {
        var tag = new TagDefinition
        {
            Name = "fault",
            DataType = ModbusDataType.UInt16,
            BitIndex = 3,
            Scale = 100.0,
        };

        Assert.Equal(1, TagValueDecoder.DecodeRegisters(tag, [0b0000_1000], 0, At).Value);
        Assert.Equal(0, TagValueDecoder.DecodeRegisters(tag, [0b0000_0100], 0, At).Value);
    }

    [Fact]
    public void StringDecodesHighByteFirstAndTrimsPadding()
    {
        var tag = new TagDefinition
        {
            Name = "model",
            DataType = ModbusDataType.String,
            StringLength = 4,
        };

        // "AB" then "C\0"
        TagSample sample = TagValueDecoder.DecodeRegisters(tag, [0x4142, 0x4300], 0, At);

        Assert.Equal("ABC", sample.Text);
        Assert.Equal(TagQuality.Good, sample.Quality);
    }

    [Fact]
    public void OffsetSelectsTheRightWindowOfALargerRead()
    {
        var tag = new TagDefinition { Name = "t", DataType = ModbusDataType.UInt16 };

        Assert.Equal(0x0003, TagValueDecoder.DecodeRegisters(tag, [0x0001, 0x0002, 0x0003], 2, At).Value);
    }

    [Fact]
    public void DecodeBitReadsFromTheBitArray()
    {
        var tag = new TagDefinition { Name = "run", DataType = ModbusDataType.Bool };

        Assert.Equal(1, TagValueDecoder.DecodeBit(tag, [false, true], 1, At).Value);
        Assert.Equal(0, TagValueDecoder.DecodeBit(tag, [false, true], 0, At).Value);
    }

    [Fact]
    public void DecodeRegistersThrowsWhenTheWindowIsTooShort()
    {
        var tag = new TagDefinition { Name = "t", DataType = ModbusDataType.UInt32 };

        Assert.Throws<ArgumentException>(
            () => TagValueDecoder.DecodeRegisters(tag, [0x0001], 0, At));
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --filter TagValueDecoderTests`
Expected: FAIL, `TagValueDecoder` does not exist.

- [ ] **Step 3: Write the implementation**

`src/EsModbus.Core/Values/TagValueDecoder.cs`:

```csharp
using System.Text;
using EsModbus.Core.Profiles;

namespace EsModbus.Core.Values;

/// <summary>
/// Turns raw register words into engineering values: word order, then data type,
/// then optional bit selection, then scale and offset.
/// </summary>
public static class TagValueDecoder
{
    public static TagSample DecodeRegisters(
        TagDefinition tag,
        ushort[] registers,
        int offset,
        DateTimeOffset timestampUtc)
    {
        int needed = TagLayout.RegisterCount(tag);

        if (offset < 0 || offset + needed > registers.Length)
        {
            throw new ArgumentException(
                $"Tag '{tag.Name}' needs {needed} registers at offset {offset}, " +
                $"but only {registers.Length} were supplied.",
                nameof(registers));
        }

        if (tag.DataType == ModbusDataType.String)
        {
            return new TagSample(
                double.NaN,
                DecodeString(tag, registers, offset),
                TagQuality.Good,
                timestampUtc);
        }

        double raw = DecodeNumeric(tag, registers, offset);

        if (tag.BitIndex is int bitIndex)
        {
            // A selected bit is already the final answer; scaling it is meaningless.
            long bits = (long)raw;
            double bit = (bits & (1L << bitIndex)) != 0 ? 1 : 0;
            return new TagSample(bit, null, TagQuality.Good, timestampUtc);
        }

        return new TagSample(raw * tag.Scale + tag.Offset, null, TagQuality.Good, timestampUtc);
    }

    public static TagSample DecodeBit(
        TagDefinition tag,
        bool[] bits,
        int offset,
        DateTimeOffset timestampUtc)
    {
        if (offset < 0 || offset >= bits.Length)
        {
            throw new ArgumentException(
                $"Tag '{tag.Name}' reads bit {offset} of only {bits.Length} bits.",
                nameof(bits));
        }

        return new TagSample(bits[offset] ? 1 : 0, null, TagQuality.Good, timestampUtc);
    }

    private static double DecodeNumeric(TagDefinition tag, ushort[] registers, int offset)
    {
        switch (tag.DataType)
        {
            case ModbusDataType.Bool:
            case ModbusDataType.UInt16:
                return registers[offset];

            case ModbusDataType.Int16:
                return (short)registers[offset];

            case ModbusDataType.Int32:
                return (int)Combine(tag, registers, offset);

            case ModbusDataType.UInt32:
                return Combine(tag, registers, offset);

            case ModbusDataType.Float32:
                return BitConverter.UInt32BitsToSingle(Combine(tag, registers, offset));

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(tag), tag.DataType, "Unknown data type.");
        }
    }

    private static uint Combine(TagDefinition tag, ushort[] registers, int offset)
    {
        ushort first = registers[offset];
        ushort second = registers[offset + 1];

        return tag.WordOrder == WordOrder.HighWordFirst
            ? (uint)((first << 16) | second)
            : (uint)((second << 16) | first);
    }

    private static string DecodeString(TagDefinition tag, ushort[] registers, int offset)
    {
        int count = TagLayout.RegisterCount(tag);
        byte[] bytes = new byte[count * 2];

        for (int i = 0; i < count; i++)
        {
            bytes[i * 2] = (byte)(registers[offset + i] >> 8);
            bytes[(i * 2) + 1] = (byte)(registers[offset + i] & 0xFF);
        }

        return Encoding.ASCII
            .GetString(bytes, 0, Math.Min(tag.StringLength, bytes.Length))
            .TrimEnd('\0', ' ');
    }
}
```

- [ ] **Step 4: Run the tests to verify they pass**

Run: `dotnet test --filter TagValueDecoderTests`
Expected: PASS, 11 tests.

- [ ] **Step 5: Commit**

```bash
git add src/EsModbus.Core/Values/TagValueDecoder.cs tests/EsModbus.Core.Tests/Values
git commit -m "feat: decode register words into engineering values"
```

---

### Task 8: Profile persistence

**Files:**
- Create: `src/EsModbus.Core/Storage/JsonStore.cs`
- Create: `src/EsModbus.Core/Storage/StorageLocations.cs`
- Create: `src/EsModbus.Core/Profiles/ProfileStore.cs`
- Test: `tests/EsModbus.Core.Tests/Profiles/ProfileStoreTests.cs`

**Interfaces:**
- Consumes: `DeviceProfile` (Task 6).
- Produces:
  - `static class JsonStore` with `JsonSerializerOptions Options`, `void Write<T>(string path, T value)`, `T Read<T>(string path)`
  - `sealed class StoreLoadException(string path, Exception inner) : Exception` exposing `string Path`
  - `static class StorageLocations` with `string DefaultRoot { get; }` returning `%AppData%\EsModbus`, plus `ProfilesDirectory(root)`, `WorkspacesDirectory(root)`, `LogsDirectory(root)`
  - `sealed class ProfileStore(string profilesDirectory)` with `IReadOnlyList<DeviceProfile> LoadAll()`, `DeviceProfile Load(string id)`, `void Save(DeviceProfile profile)`, `void Delete(string id)`, `IReadOnlyList<StoreLoadException> LastErrors { get; }`

`LoadAll` never throws on a bad file. It skips it, records the failure in `LastErrors`, and returns everything that did parse, because one corrupt profile must not stop the application from starting. `Load` of a specific id does throw, because the caller asked for that one.

Enums serialize as strings so the files stay readable and survive re-ordering.

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Profiles/ProfileStoreTests.cs`:

```csharp
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Storage;
using EsModbus.Core.Values;

namespace EsModbus.Core.Tests.Profiles;

public sealed class ProfileStoreTests : IDisposable
{
    private readonly string directory =
        Path.Combine(Path.GetTempPath(), "esmodbus-tests", Guid.NewGuid().ToString("N"));

    private static DeviceProfile SampleProfile() => new()
    {
        Id = "acme-meter",
        Name = "Acme Meter",
        Vendor = "Acme",
        Version = "1.0",
        MaxRegistersPerRequest = 32,
        PollGroups = [new PollGroupDefinition { Name = "fast", IntervalMs = 500 }],
        Tags =
        [
            new TagDefinition
            {
                Name = "voltage",
                Unit = "V",
                FunctionCode = FunctionCode.ReadInputRegisters,
                Address = 10,
                DataType = ModbusDataType.Float32,
                WordOrder = WordOrder.LowWordFirst,
                Scale = 0.1,
                PollGroup = "fast",
            },
        ],
    };

    [Fact]
    public void SaveThenLoadRoundTripsEveryField()
    {
        var store = new ProfileStore(directory);
        store.Save(SampleProfile());

        DeviceProfile loaded = store.Load("acme-meter");

        Assert.Equal(1, loaded.SchemaVersion);
        Assert.Equal("Acme Meter", loaded.Name);
        Assert.Equal(32, loaded.MaxRegistersPerRequest);
        Assert.Equal(500, Assert.Single(loaded.PollGroups).IntervalMs);

        TagDefinition tag = Assert.Single(loaded.Tags);
        Assert.Equal("voltage", tag.Name);
        Assert.Equal(FunctionCode.ReadInputRegisters, tag.FunctionCode);
        Assert.Equal(ModbusDataType.Float32, tag.DataType);
        Assert.Equal(WordOrder.LowWordFirst, tag.WordOrder);
        Assert.Equal(0.1, tag.Scale);
    }

    [Fact]
    public void EnumsArePersistedAsReadableStrings()
    {
        var store = new ProfileStore(directory);
        store.Save(SampleProfile());

        string json = File.ReadAllText(Path.Combine(directory, "acme-meter.json"));

        Assert.Contains("\"ReadInputRegisters\"", json);
        Assert.Contains("\"Float32\"", json);
    }

    [Fact]
    public void LoadAllReturnsEveryProfile()
    {
        var store = new ProfileStore(directory);
        store.Save(SampleProfile());
        store.Save(new DeviceProfile { Id = "second", Name = "Second" });

        Assert.Equal(2, store.LoadAll().Count);
    }

    [Fact]
    public void LoadAllSkipsACorruptFileAndRecordsItsPath()
    {
        var store = new ProfileStore(directory);
        store.Save(SampleProfile());
        File.WriteAllText(Path.Combine(directory, "broken.json"), "{ this is not json");

        IReadOnlyList<DeviceProfile> profiles = store.LoadAll();

        Assert.Single(profiles);
        StoreLoadException error = Assert.Single(store.LastErrors);
        Assert.Contains("broken.json", error.Path);
    }

    [Fact]
    public void LoadOfANamedProfileThrowsWhenTheFileIsCorrupt()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "broken.json"), "{ this is not json");
        var store = new ProfileStore(directory);

        var error = Assert.Throws<StoreLoadException>(() => store.Load("broken"));

        Assert.Contains("broken.json", error.Path);
    }

    [Fact]
    public void LoadAllReturnsEmptyWhenTheDirectoryDoesNotExist()
    {
        var store = new ProfileStore(Path.Combine(directory, "missing"));

        Assert.Empty(store.LoadAll());
    }

    [Fact]
    public void DeleteRemovesTheFile()
    {
        var store = new ProfileStore(directory);
        store.Save(SampleProfile());

        store.Delete("acme-meter");

        Assert.Empty(store.LoadAll());
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --filter ProfileStoreTests`
Expected: FAIL, `ProfileStore` does not exist.

- [ ] **Step 3: Write the JSON store and locations**

`src/EsModbus.Core/Storage/JsonStore.cs`:

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EsModbus.Core.Storage;

/// <summary>Raised when a persisted file exists but cannot be read or parsed.</summary>
public sealed class StoreLoadException(string path, Exception inner)
    : Exception($"Could not load '{path}': {inner.Message}", inner)
{
    public string Path { get; } = path;
}

public static class JsonStore
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static void Write<T>(string path, T value)
    {
        string? directory = Path.GetDirectoryName(path);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // Write to a sibling first so a crash mid-write cannot destroy a good file.
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(value, Options));
        File.Move(temporary, path, overwrite: true);
    }

    public static T Read<T>(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options)
                ?? throw new InvalidDataException("File parsed to null.");
        }
        catch (Exception exception) when (exception is not StoreLoadException)
        {
            throw new StoreLoadException(path, exception);
        }
    }
}
```

`src/EsModbus.Core/Storage/StorageLocations.cs`:

```csharp
namespace EsModbus.Core.Storage;

public static class StorageLocations
{
    public static string DefaultRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "EsModbus");

    public static string ProfilesDirectory(string root) => Path.Combine(root, "profiles");

    public static string WorkspacesDirectory(string root) => Path.Combine(root, "workspaces");

    public static string LogsDirectory(string root) => Path.Combine(root, "logs");
}
```

- [ ] **Step 4: Write the profile store**

`src/EsModbus.Core/Profiles/ProfileStore.cs`:

```csharp
using EsModbus.Core.Storage;

namespace EsModbus.Core.Profiles;

public sealed class ProfileStore(string profilesDirectory)
{
    private readonly List<StoreLoadException> errors = [];

    /// <summary>Failures from the most recent <see cref="LoadAll"/>.</summary>
    public IReadOnlyList<StoreLoadException> LastErrors => errors;

    public IReadOnlyList<DeviceProfile> LoadAll()
    {
        errors.Clear();

        if (!Directory.Exists(profilesDirectory))
        {
            return [];
        }

        List<DeviceProfile> profiles = [];

        foreach (string path in Directory.EnumerateFiles(profilesDirectory, "*.json"))
        {
            try
            {
                profiles.Add(JsonStore.Read<DeviceProfile>(path));
            }
            catch (StoreLoadException exception)
            {
                // One unreadable profile must not stop the application from starting.
                errors.Add(exception);
            }
        }

        return profiles;
    }

    public DeviceProfile Load(string id) => JsonStore.Read<DeviceProfile>(PathFor(id));

    public void Save(DeviceProfile profile) => JsonStore.Write(PathFor(profile.Id), profile);

    public void Delete(string id) => File.Delete(PathFor(id));

    private string PathFor(string id) => Path.Combine(profilesDirectory, id + ".json");
}
```

- [ ] **Step 5: Run the tests to verify they pass**

Run: `dotnet test --filter ProfileStoreTests`
Expected: PASS, 7 tests.

- [ ] **Step 6: Commit**

```bash
git add src/EsModbus.Core/Storage src/EsModbus.Core/Profiles/ProfileStore.cs tests/EsModbus.Core.Tests/Profiles/ProfileStoreTests.cs
git commit -m "feat: persist device profiles as versioned JSON"
```

---

### Task 9: CSV profile import

**Files:**
- Create: `src/EsModbus.Core/Profiles/CsvProfileImporter.cs`
- Test: `tests/EsModbus.Core.Tests/Profiles/CsvProfileImporterTests.cs`

Vendors ship register maps as spreadsheets with arbitrary column names, so the importer takes an explicit column mapping. The wizard in Task 21 collects that mapping; this task is the engine underneath it.

**Interfaces:**
- Consumes: `TagDefinition`, `DeviceProfile` (Task 6).
- Produces:
  - `sealed class CsvColumnMap` with nullable `string?` properties `Name`, `Description`, `Unit`, `FunctionCode`, `Address`, `DataType`, `WordOrder`, `BitIndex`, `Scale`, `Offset`, `Access`, `PollGroup`, `StringLength`. `Name` and `Address` are required; the rest fall back to `TagDefinition` defaults.
  - `sealed record CsvImportRowError(int LineNumber, string Message)`
  - `sealed record CsvImportResult(IReadOnlyList<TagDefinition> Tags, IReadOnlyList<CsvImportRowError> Errors)`
  - `static IReadOnlyList<string> CsvProfileImporter.ReadHeaders(TextReader reader)`
  - `static CsvImportResult CsvProfileImporter.Import(TextReader reader, CsvColumnMap map)`

A malformed row is skipped and reported, never fatal — a 300-row vendor sheet with two bad rows must still import 298 tags.

The parser handles quoted fields containing commas, and accepts `,` or `;` as the delimiter by sniffing the header line, because Turkish-locale Excel exports use semicolons.

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Profiles/CsvProfileImporterTests.cs`:

```csharp
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Values;

namespace EsModbus.Core.Tests.Profiles;

public class CsvProfileImporterTests
{
    private static CsvImportResult Import(string csv, CsvColumnMap map) =>
        CsvProfileImporter.Import(new StringReader(csv), map);

    private static readonly CsvColumnMap FullMap = new()
    {
        Name = "Tag",
        Unit = "Unit",
        FunctionCode = "FC",
        Address = "Addr",
        DataType = "Type",
        Scale = "Scale",
        PollGroup = "Group",
    };

    [Fact]
    public void ReadHeadersReturnsTheColumnNames()
    {
        IReadOnlyList<string> headers =
            CsvProfileImporter.ReadHeaders(new StringReader("Tag,Addr,Type\nx,1,UInt16\n"));

        Assert.Equal(["Tag", "Addr", "Type"], headers);
    }

    [Fact]
    public void ReadHeadersDetectsSemicolonDelimitedFiles()
    {
        IReadOnlyList<string> headers =
            CsvProfileImporter.ReadHeaders(new StringReader("Tag;Addr;Type\n"));

        Assert.Equal(["Tag", "Addr", "Type"], headers);
    }

    [Fact]
    public void ImportMapsEveryColumnItIsGiven()
    {
        const string csv = """
            Tag,Unit,FC,Addr,Type,Scale,Group
            voltage,V,ReadInputRegisters,10,Float32,0.1,fast
            """;

        CsvImportResult result = Import(csv, FullMap);

        Assert.Empty(result.Errors);
        TagDefinition tag = Assert.Single(result.Tags);
        Assert.Equal("voltage", tag.Name);
        Assert.Equal("V", tag.Unit);
        Assert.Equal(FunctionCode.ReadInputRegisters, tag.FunctionCode);
        Assert.Equal(10, tag.Address);
        Assert.Equal(ModbusDataType.Float32, tag.DataType);
        Assert.Equal(0.1, tag.Scale);
        Assert.Equal("fast", tag.PollGroup);
    }

    [Fact]
    public void UnmappedColumnsFallBackToTagDefaults()
    {
        const string csv = """
            Tag,Addr
            voltage,10
            """;

        CsvImportResult result = Import(csv, new CsvColumnMap { Name = "Tag", Address = "Addr" });

        TagDefinition tag = Assert.Single(result.Tags);
        Assert.Equal(FunctionCode.ReadHoldingRegisters, tag.FunctionCode);
        Assert.Equal(ModbusDataType.UInt16, tag.DataType);
        Assert.Equal(1.0, tag.Scale);
        Assert.Equal("default", tag.PollGroup);
    }

    [Fact]
    public void QuotedFieldsMayContainTheDelimiter()
    {
        const string csv = """
            Tag,Desc,Addr
            voltage,"Phase A, line to neutral",10
            """;

        CsvImportResult result = Import(
            csv,
            new CsvColumnMap { Name = "Tag", Description = "Desc", Address = "Addr" });

        Assert.Equal("Phase A, line to neutral", Assert.Single(result.Tags).Description);
    }

    [Fact]
    public void ABadRowIsSkippedAndReportedWhileGoodRowsStillImport()
    {
        const string csv = """
            Tag,Addr
            good_one,10
            bad_address,not-a-number
            good_two,11
            """;

        CsvImportResult result = Import(csv, new CsvColumnMap { Name = "Tag", Address = "Addr" });

        Assert.Equal(2, result.Tags.Count);
        CsvImportRowError error = Assert.Single(result.Errors);
        Assert.Equal(3, error.LineNumber);
        Assert.Contains("Addr", error.Message);
    }

    [Fact]
    public void ARowWithAnEmptyNameIsReported()
    {
        const string csv = """
            Tag,Addr
            ,10
            """;

        CsvImportResult result = Import(csv, new CsvColumnMap { Name = "Tag", Address = "Addr" });

        Assert.Empty(result.Tags);
        Assert.Single(result.Errors);
    }

    [Fact]
    public void AMissingMappedColumnThrowsBecauseTheMappingItselfIsWrong()
    {
        const string csv = """
            Tag,Addr
            voltage,10
            """;

        Assert.Throws<InvalidOperationException>(
            () => Import(csv, new CsvColumnMap { Name = "Tag", Address = "NoSuchColumn" }));
    }

    [Fact]
    public void BlankLinesAreIgnored()
    {
        const string csv = "Tag,Addr\nvoltage,10\n\n\ncurrent,11\n";

        CsvImportResult result = Import(csv, new CsvColumnMap { Name = "Tag", Address = "Addr" });

        Assert.Equal(2, result.Tags.Count);
        Assert.Empty(result.Errors);
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --filter CsvProfileImporterTests`
Expected: FAIL, `CsvProfileImporter` does not exist.

- [ ] **Step 3: Write the implementation**

`src/EsModbus.Core/Profiles/CsvProfileImporter.cs`:

```csharp
using System.Globalization;
using System.Text;
using EsModbus.Core.Protocol;
using EsModbus.Core.Values;

namespace EsModbus.Core.Profiles;

/// <summary>Which spreadsheet column supplies which tag field. Null means "use the default".</summary>
public sealed class CsvColumnMap
{
    public required string Name { get; init; }

    public required string Address { get; init; }

    public string? Description { get; init; }

    public string? Unit { get; init; }

    public string? FunctionCode { get; init; }

    public string? DataType { get; init; }

    public string? WordOrder { get; init; }

    public string? BitIndex { get; init; }

    public string? Scale { get; init; }

    public string? Offset { get; init; }

    public string? Access { get; init; }

    public string? PollGroup { get; init; }

    public string? StringLength { get; init; }
}

public sealed record CsvImportRowError(int LineNumber, string Message);

public sealed record CsvImportResult(
    IReadOnlyList<TagDefinition> Tags,
    IReadOnlyList<CsvImportRowError> Errors);

public static class CsvProfileImporter
{
    public static IReadOnlyList<string> ReadHeaders(TextReader reader)
    {
        string? header = ReadNonBlankLine(reader);

        return header is null ? [] : SplitLine(header, DetectDelimiter(header));
    }

    public static CsvImportResult Import(TextReader reader, CsvColumnMap map)
    {
        string? headerLine = ReadNonBlankLine(reader);

        if (headerLine is null)
        {
            return new CsvImportResult([], []);
        }

        char delimiter = DetectDelimiter(headerLine);
        IReadOnlyList<string> headers = SplitLine(headerLine, delimiter);
        Dictionary<string, int> index = BuildIndex(headers, map);

        List<TagDefinition> tags = [];
        List<CsvImportRowError> errors = [];
        int lineNumber = 1;

        while (reader.ReadLine() is { } line)
        {
            lineNumber++;

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            IReadOnlyList<string> fields = SplitLine(line, delimiter);

            try
            {
                tags.Add(BuildTag(map, index, fields));
            }
            catch (Exception exception)
            {
                // One malformed row must not lose the other 299.
                errors.Add(new CsvImportRowError(lineNumber, exception.Message));
            }
        }

        return new CsvImportResult(tags, errors);
    }

    private static Dictionary<string, int> BuildIndex(
        IReadOnlyList<string> headers,
        CsvColumnMap map)
    {
        Dictionary<string, int> byHeader = new(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < headers.Count; i++)
        {
            byHeader[headers[i]] = i;
        }

        Dictionary<string, int> index = new(StringComparer.OrdinalIgnoreCase);

        foreach (string? column in new[]
        {
            map.Name, map.Address, map.Description, map.Unit, map.FunctionCode,
            map.DataType, map.WordOrder, map.BitIndex, map.Scale, map.Offset,
            map.Access, map.PollGroup, map.StringLength,
        })
        {
            if (column is null)
            {
                continue;
            }

            if (!byHeader.TryGetValue(column, out int position))
            {
                throw new InvalidOperationException(
                    $"Mapped column '{column}' is not present in the file.");
            }

            index[column] = position;
        }

        return index;
    }

    private static TagDefinition BuildTag(
        CsvColumnMap map,
        Dictionary<string, int> index,
        IReadOnlyList<string> fields)
    {
        string name = Required(map.Name, index, fields);

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new FormatException($"Column '{map.Name}' is empty.");
        }

        var tag = new TagDefinition
        {
            Name = name.Trim(),
            Address = ParseUInt16(map.Address, index, fields),
        };

        if (Optional(map.Description, index, fields) is { } description)
        {
            tag.Description = description;
        }

        if (Optional(map.Unit, index, fields) is { } unit)
        {
            tag.Unit = unit;
        }

        if (Optional(map.FunctionCode, index, fields) is { Length: > 0 } functionCode)
        {
            tag.FunctionCode = ParseEnum<FunctionCode>(map.FunctionCode!, functionCode);
        }

        if (Optional(map.DataType, index, fields) is { Length: > 0 } dataType)
        {
            tag.DataType = ParseEnum<ModbusDataType>(map.DataType!, dataType);
        }

        if (Optional(map.WordOrder, index, fields) is { Length: > 0 } wordOrder)
        {
            tag.WordOrder = ParseEnum<WordOrder>(map.WordOrder!, wordOrder);
        }

        if (Optional(map.Access, index, fields) is { Length: > 0 } access)
        {
            tag.Access = ParseEnum<TagAccess>(map.Access!, access);
        }

        if (Optional(map.BitIndex, index, fields) is { Length: > 0 } bitIndex)
        {
            tag.BitIndex = ParseInt32(map.BitIndex!, bitIndex);
        }

        if (Optional(map.StringLength, index, fields) is { Length: > 0 } stringLength)
        {
            tag.StringLength = ParseInt32(map.StringLength!, stringLength);
        }

        if (Optional(map.Scale, index, fields) is { Length: > 0 } scale)
        {
            tag.Scale = ParseDouble(map.Scale!, scale);
        }

        if (Optional(map.Offset, index, fields) is { Length: > 0 } offset)
        {
            tag.Offset = ParseDouble(map.Offset!, offset);
        }

        if (Optional(map.PollGroup, index, fields) is { Length: > 0 } pollGroup)
        {
            tag.PollGroup = pollGroup;
        }

        return tag;
    }

    private static string Required(
        string column,
        Dictionary<string, int> index,
        IReadOnlyList<string> fields)
    {
        int position = index[column];

        if (position >= fields.Count)
        {
            throw new FormatException($"Row has no value for column '{column}'.");
        }

        return fields[position];
    }

    private static string? Optional(
        string? column,
        Dictionary<string, int> index,
        IReadOnlyList<string> fields)
    {
        if (column is null || !index.TryGetValue(column, out int position) || position >= fields.Count)
        {
            return null;
        }

        return fields[position].Trim();
    }

    private static ushort ParseUInt16(
        string column,
        Dictionary<string, int> index,
        IReadOnlyList<string> fields)
    {
        string raw = Required(column, index, fields).Trim();

        return ushort.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort value)
            ? value
            : throw new FormatException($"Column '{column}' value '{raw}' is not a register address.");
    }

    private static int ParseInt32(string column, string raw) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : throw new FormatException($"Column '{column}' value '{raw}' is not an integer.");

    private static double ParseDouble(string column, string raw) =>
        double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : throw new FormatException($"Column '{column}' value '{raw}' is not a number.");

    private static TEnum ParseEnum<TEnum>(string column, string raw)
        where TEnum : struct, Enum =>
        Enum.TryParse(raw, ignoreCase: true, out TEnum value)
            ? value
            : throw new FormatException($"Column '{column}' value '{raw}' is not a valid {typeof(TEnum).Name}.");

    private static string? ReadNonBlankLine(TextReader reader)
    {
        while (reader.ReadLine() is { } line)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                return line;
            }
        }

        return null;
    }

    /// <summary>Turkish-locale Excel exports are semicolon delimited.</summary>
    private static char DetectDelimiter(string headerLine) =>
        headerLine.Count(c => c == ';') > headerLine.Count(c => c == ',') ? ';' : ',';

    private static List<string> SplitLine(string line, char delimiter)
    {
        List<string> fields = [];
        StringBuilder current = new();
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];

            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (c == '"')
            {
                inQuotes = true;
            }
            else if (c == delimiter)
            {
                fields.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        fields.Add(current.ToString());
        return fields;
    }
}
```

- [ ] **Step 4: Run the tests to verify they pass**

Run: `dotnet test --filter CsvProfileImporterTests`
Expected: PASS, 9 tests.

- [ ] **Step 5: Commit**

```bash
git add src/EsModbus.Core/Profiles/CsvProfileImporter.cs tests/EsModbus.Core.Tests/Profiles/CsvProfileImporterTests.cs
git commit -m "feat: import vendor register maps from CSV with column mapping"
```

---

### Task 10: Workspace model and persistence

**Files:**
- Create: `src/EsModbus.Core/Workspaces/Workspace.cs`
- Create: `src/EsModbus.Core/Workspaces/WorkspaceStore.cs`
- Test: `tests/EsModbus.Core.Tests/Workspaces/WorkspaceStoreTests.cs`

**Interfaces:**
- Consumes: `JsonStore`, `StoreLoadException` (Task 8), `SerialSettings` (Task 4), `DeviceProfile` (Task 6).
- Produces:
  - `sealed class DeviceInstance` — `Id`, `DisplayName`, `ProfileId`, `byte SlaveId`, `bool Enabled`, `Dictionary<string, int> PollIntervalOverridesMs`
  - `int DeviceInstance.IntervalMsFor(PollGroupDefinition group)` — the override when present, otherwise the group default
  - `sealed class ChannelConfig` — `Id`, `SerialSettings Serial`, `int ResponseTimeoutMs`, `int RetryCount`, `int? InterFrameDelayMsOverride`, `bool Enabled`, `List<DeviceInstance> Devices`
  - `TimeSpan ChannelConfig.InterFrameDelay()` — the override when set, otherwise `Serial.InterFrameDelay()`
  - `sealed class Workspace` — `SchemaVersion`, `Name`, `List<ChannelConfig> Channels`
  - `sealed class WorkspaceStore(string workspacesDirectory)` — `IReadOnlyList<string> ListNames()`, `Workspace Load(string name)`, `void Save(Workspace workspace)`, `bool Exists(string name)`

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Workspaces/WorkspaceStoreTests.cs`:

```csharp
using System.IO.Ports;
using EsModbus.Core.Profiles;
using EsModbus.Core.Storage;
using EsModbus.Core.Transport;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Tests.Workspaces;

public sealed class WorkspaceStoreTests : IDisposable
{
    private readonly string directory =
        Path.Combine(Path.GetTempPath(), "esmodbus-tests", Guid.NewGuid().ToString("N"));

    private static Workspace SampleWorkspace() => new()
    {
        Name = "site-a",
        Channels =
        [
            new ChannelConfig
            {
                Id = "bus-1",
                Serial = new SerialSettings
                {
                    PortName = "COM3",
                    BaudRate = 19200,
                    Parity = Parity.Even,
                },
                ResponseTimeoutMs = 800,
                RetryCount = 2,
                Devices =
                [
                    new DeviceInstance
                    {
                        Id = "meter-1",
                        DisplayName = "Meter 1",
                        ProfileId = "acme-meter",
                        SlaveId = 7,
                        PollIntervalOverridesMs = { ["fast"] = 250 },
                    },
                ],
            },
        ],
    };

    [Fact]
    public void SaveThenLoadRoundTripsEveryField()
    {
        var store = new WorkspaceStore(directory);
        store.Save(SampleWorkspace());

        Workspace loaded = store.Load("site-a");

        Assert.Equal(1, loaded.SchemaVersion);
        ChannelConfig channel = Assert.Single(loaded.Channels);
        Assert.Equal("COM3", channel.Serial.PortName);
        Assert.Equal(19200, channel.Serial.BaudRate);
        Assert.Equal(Parity.Even, channel.Serial.Parity);
        Assert.Equal(800, channel.ResponseTimeoutMs);
        Assert.Equal(2, channel.RetryCount);

        DeviceInstance device = Assert.Single(channel.Devices);
        Assert.Equal((byte)7, device.SlaveId);
        Assert.True(device.Enabled);
        Assert.Equal(250, device.PollIntervalOverridesMs["fast"]);
    }

    [Fact]
    public void ListNamesReturnsEverySavedWorkspace()
    {
        var store = new WorkspaceStore(directory);
        store.Save(SampleWorkspace());
        store.Save(new Workspace { Name = "site-b" });

        Assert.Equal(["site-a", "site-b"], store.ListNames().OrderBy(n => n));
    }

    [Fact]
    public void ListNamesReturnsEmptyWhenTheDirectoryDoesNotExist()
    {
        Assert.Empty(new WorkspaceStore(Path.Combine(directory, "missing")).ListNames());
    }

    [Fact]
    public void LoadThrowsStoreLoadExceptionOnACorruptFile()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "broken.json"), "{ not json");

        Assert.Throws<StoreLoadException>(() => new WorkspaceStore(directory).Load("broken"));
    }

    [Fact]
    public void IntervalForUsesTheOverrideWhenPresentAndTheGroupDefaultOtherwise()
    {
        var device = new DeviceInstance
        {
            Id = "d",
            DisplayName = "D",
            ProfileId = "p",
            SlaveId = 1,
            PollIntervalOverridesMs = { ["fast"] = 250 },
        };

        Assert.Equal(250, device.IntervalMsFor(new PollGroupDefinition { Name = "fast", IntervalMs = 1000 }));
        Assert.Equal(1000, device.IntervalMsFor(new PollGroupDefinition { Name = "slow", IntervalMs = 1000 }));
    }

    [Fact]
    public void InterFrameDelayFallsBackToTheBaudRateDerivedValue()
    {
        var channel = new ChannelConfig
        {
            Id = "c",
            Serial = new SerialSettings { BaudRate = 9600, DataBits = 8, StopBits = StopBits.One },
        };

        Assert.Equal(channel.Serial.InterFrameDelay(), channel.InterFrameDelay());
    }

    [Fact]
    public void InterFrameDelayHonoursAnExplicitOverride()
    {
        var channel = new ChannelConfig
        {
            Id = "c",
            Serial = new SerialSettings { BaudRate = 9600 },
            InterFrameDelayMsOverride = 20,
        };

        Assert.Equal(TimeSpan.FromMilliseconds(20), channel.InterFrameDelay());
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --filter WorkspaceStoreTests`
Expected: FAIL, `Workspace` does not exist.

- [ ] **Step 3: Write the model**

`src/EsModbus.Core/Workspaces/Workspace.cs`:

```csharp
using EsModbus.Core.Profiles;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Workspaces;

/// <summary>One physical slave on a bus, bound to the profile that describes it.</summary>
public sealed class DeviceInstance
{
    public required string Id { get; set; }

    public required string DisplayName { get; set; }

    public required string ProfileId { get; set; }

    public required byte SlaveId { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Per-poll-group interval overrides. The same device type is polled at
    /// different rates at different sites.
    /// </summary>
    public Dictionary<string, int> PollIntervalOverridesMs { get; set; } = [];

    public int IntervalMsFor(PollGroupDefinition group) =>
        PollIntervalOverridesMs.TryGetValue(group.Name, out int interval)
            ? interval
            : group.IntervalMs;
}

/// <summary>One COM port and everything on it.</summary>
public sealed class ChannelConfig
{
    public required string Id { get; set; }

    public required SerialSettings Serial { get; set; }

    public int ResponseTimeoutMs { get; set; } = 1000;

    public int RetryCount { get; set; } = 3;

    /// <summary>Null means derive 3.5 character times from the serial settings.</summary>
    public int? InterFrameDelayMsOverride { get; set; }

    public bool Enabled { get; set; } = true;

    public List<DeviceInstance> Devices { get; set; } = [];

    public TimeSpan InterFrameDelay() =>
        InterFrameDelayMsOverride is int milliseconds
            ? TimeSpan.FromMilliseconds(milliseconds)
            : Serial.InterFrameDelay();
}

/// <summary>What is wired up at this site.</summary>
public sealed class Workspace
{
    public int SchemaVersion { get; set; } = 1;

    public required string Name { get; set; }

    public List<ChannelConfig> Channels { get; set; } = [];
}
```

- [ ] **Step 4: Write the store**

`src/EsModbus.Core/Workspaces/WorkspaceStore.cs`:

```csharp
using EsModbus.Core.Storage;

namespace EsModbus.Core.Workspaces;

public sealed class WorkspaceStore(string workspacesDirectory)
{
    public IReadOnlyList<string> ListNames() =>
        Directory.Exists(workspacesDirectory)
            ? [.. Directory.EnumerateFiles(workspacesDirectory, "*.json")
                .Select(Path.GetFileNameWithoutExtension)
                .OfType<string>()]
            : [];

    public bool Exists(string name) => File.Exists(PathFor(name));

    public Workspace Load(string name) => JsonStore.Read<Workspace>(PathFor(name));

    public void Save(Workspace workspace) => JsonStore.Write(PathFor(workspace.Name), workspace);

    private string PathFor(string name) => Path.Combine(workspacesDirectory, name + ".json");
}
```

- [ ] **Step 5: Run the tests to verify they pass**

Run: `dotnet test --filter WorkspaceStoreTests`
Expected: PASS, 7 tests.

- [ ] **Step 6: Commit**

```bash
git add src/EsModbus.Core/Workspaces tests/EsModbus.Core.Tests/Workspaces
git commit -m "feat: add workspace model with channel and device instance persistence"
```

---

### Task 11: Poll group building

**Files:**
- Create: `src/EsModbus.Core/Engine/PollRequest.cs`
- Create: `src/EsModbus.Core/Engine/PollGroupBuilder.cs`
- Test: `tests/EsModbus.Core.Tests/Engine/PollGroupBuilderTests.cs`

Turning fifty scattered tags into three register reads is what makes a bus usable. This is the highest-value pure function in the engine.

**Interfaces:**
- Consumes: `TagDefinition`, `DeviceProfile`, `TagLayout` (Task 6), `DeviceInstance` (Task 10), `FunctionCode` (Task 3).
- Produces:
  - `sealed record PollRequest(byte SlaveId, FunctionCode FunctionCode, ushort StartAddress, ushort Quantity, IReadOnlyList<PollRequestTag> Tags)`
  - `sealed record PollRequestTag(TagDefinition Tag, int RegisterOffset)` — the tag's offset within this request's window
  - `static IReadOnlyList<PollRequest> PollGroupBuilder.Build(DeviceInstance device, DeviceProfile profile, string pollGroupName)`

Rules, in order: select tags in the named poll group; partition by function code; sort by address; merge tags whose spans touch or overlap; split a run whenever it would exceed `profile.MaxRegistersPerRequest`; never merge across a gap, because reading unmapped registers between two islands makes many devices return an illegal-address exception.

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Engine/PollGroupBuilderTests.cs`:

```csharp
using EsModbus.Core.Engine;
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Values;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Tests.Engine;

public class PollGroupBuilderTests
{
    private static DeviceInstance Device() => new()
    {
        Id = "d1",
        DisplayName = "D1",
        ProfileId = "p",
        SlaveId = 7,
    };

    private static DeviceProfile Profile(int maxRegisters, params TagDefinition[] tags) => new()
    {
        Id = "p",
        Name = "P",
        MaxRegistersPerRequest = maxRegisters,
        PollGroups = [new PollGroupDefinition { Name = "default", IntervalMs = 1000 }],
        Tags = [.. tags],
    };

    private static TagDefinition Tag(
        string name,
        ushort address,
        ModbusDataType type = ModbusDataType.UInt16,
        FunctionCode functionCode = FunctionCode.ReadHoldingRegisters,
        string group = "default") =>
        new()
        {
            Name = name,
            Address = address,
            DataType = type,
            FunctionCode = functionCode,
            PollGroup = group,
        };

    [Fact]
    public void ContiguousTagsMergeIntoOneRequest()
    {
        DeviceProfile profile = Profile(125, Tag("a", 0), Tag("b", 1), Tag("c", 2));

        PollRequest request = Assert.Single(PollGroupBuilder.Build(Device(), profile, "default"));

        Assert.Equal((byte)7, request.SlaveId);
        Assert.Equal(FunctionCode.ReadHoldingRegisters, request.FunctionCode);
        Assert.Equal(0, request.StartAddress);
        Assert.Equal(3, request.Quantity);
        Assert.Equal(3, request.Tags.Count);
        Assert.Equal([0, 1, 2], request.Tags.Select(t => t.RegisterOffset));
    }

    [Fact]
    public void AGapSplitsTheRequestBecauseUnmappedRegistersProvokeExceptions()
    {
        DeviceProfile profile = Profile(125, Tag("a", 0), Tag("b", 1), Tag("c", 50));

        IReadOnlyList<PollRequest> requests = PollGroupBuilder.Build(Device(), profile, "default");

        Assert.Equal(2, requests.Count);
        Assert.Equal(0, requests[0].StartAddress);
        Assert.Equal(2, requests[0].Quantity);
        Assert.Equal(50, requests[1].StartAddress);
        Assert.Equal(1, requests[1].Quantity);
    }

    [Fact]
    public void MaxRegistersPerRequestSplitsALongRun()
    {
        TagDefinition[] tags = [.. Enumerable.Range(0, 10).Select(i => Tag($"t{i}", (ushort)i))];
        DeviceProfile profile = Profile(4, tags);

        IReadOnlyList<PollRequest> requests = PollGroupBuilder.Build(Device(), profile, "default");

        Assert.Equal(3, requests.Count);
        Assert.Equal(4, requests[0].Quantity);
        Assert.Equal(4, requests[1].Quantity);
        Assert.Equal(2, requests[2].Quantity);
        Assert.Equal(8, requests[2].StartAddress);
    }

    [Fact]
    public void DifferentFunctionCodesNeverShareARequest()
    {
        DeviceProfile profile = Profile(
            125,
            Tag("h", 0),
            Tag("i", 0, functionCode: FunctionCode.ReadInputRegisters));

        IReadOnlyList<PollRequest> requests = PollGroupBuilder.Build(Device(), profile, "default");

        Assert.Equal(2, requests.Count);
        Assert.Contains(requests, r => r.FunctionCode == FunctionCode.ReadHoldingRegisters);
        Assert.Contains(requests, r => r.FunctionCode == FunctionCode.ReadInputRegisters);
    }

    [Fact]
    public void MultiRegisterTagsExtendTheSpanAndReportTheirOffset()
    {
        DeviceProfile profile = Profile(
            125,
            Tag("energy", 0, ModbusDataType.UInt32),
            Tag("power", 2));

        PollRequest request = Assert.Single(PollGroupBuilder.Build(Device(), profile, "default"));

        Assert.Equal(3, request.Quantity);
        Assert.Equal(0, request.Tags[0].RegisterOffset);
        Assert.Equal(2, request.Tags[1].RegisterOffset);
    }

    [Fact]
    public void OverlappingTagsShareRegistersWithoutInflatingTheQuantity()
    {
        // Two bit tags reading different bits of the same status word.
        var low = Tag("fault", 5);
        low.BitIndex = 0;
        var high = Tag("warning", 5);
        high.BitIndex = 1;

        PollRequest request = Assert.Single(
            PollGroupBuilder.Build(Device(), Profile(125, low, high), "default"));

        Assert.Equal(5, request.StartAddress);
        Assert.Equal(1, request.Quantity);
        Assert.Equal(2, request.Tags.Count);
    }

    [Fact]
    public void OnlyTagsInTheNamedGroupAreIncluded()
    {
        DeviceProfile profile = Profile(
            125,
            Tag("fast_one", 0, group: "fast"),
            Tag("slow_one", 1, group: "slow"));

        PollRequest request = Assert.Single(PollGroupBuilder.Build(Device(), profile, "fast"));

        Assert.Equal("fast_one", Assert.Single(request.Tags).Tag.Name);
    }

    [Fact]
    public void AnEmptyGroupProducesNoRequests()
    {
        Assert.Empty(PollGroupBuilder.Build(Device(), Profile(125, Tag("a", 0)), "nonexistent"));
    }

    [Fact]
    public void ATagWiderThanTheRequestLimitThrowsBecauseItCanNeverBeRead()
    {
        var wide = Tag("blob", 0, ModbusDataType.String);
        wide.StringLength = 20;

        Assert.Throws<InvalidOperationException>(
            () => PollGroupBuilder.Build(Device(), Profile(4, wide), "default"));
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --filter PollGroupBuilderTests`
Expected: FAIL, `PollGroupBuilder` does not exist.

- [ ] **Step 3: Write the request records**

`src/EsModbus.Core/Engine/PollRequest.cs`:

```csharp
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;

namespace EsModbus.Core.Engine;

/// <summary>A tag and where its data sits inside the enclosing request's window.</summary>
public sealed record PollRequestTag(TagDefinition Tag, int RegisterOffset);

/// <summary>One wire transaction covering a contiguous span of registers or bits.</summary>
public sealed record PollRequest(
    byte SlaveId,
    FunctionCode FunctionCode,
    ushort StartAddress,
    ushort Quantity,
    IReadOnlyList<PollRequestTag> Tags);
```

- [ ] **Step 4: Write the builder**

`src/EsModbus.Core/Engine/PollGroupBuilder.cs`:

```csharp
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Engine;

/// <summary>
/// Merges a poll group's tags into the fewest wire transactions. Tags are merged
/// only across touching or overlapping spans: reading unmapped registers between
/// two islands makes many devices answer with an illegal-address exception.
/// </summary>
public static class PollGroupBuilder
{
    public static IReadOnlyList<PollRequest> Build(
        DeviceInstance device,
        DeviceProfile profile,
        string pollGroupName)
    {
        List<PollRequest> requests = [];

        IEnumerable<IGrouping<FunctionCode, TagDefinition>> byFunction = profile.Tags
            .Where(tag => tag.PollGroup == pollGroupName)
            .GroupBy(tag => tag.FunctionCode);

        foreach (IGrouping<FunctionCode, TagDefinition> group in byFunction)
        {
            requests.AddRange(BuildForFunction(device, profile, group.Key, [.. group]));
        }

        return requests;
    }

    private static List<PollRequest> BuildForFunction(
        DeviceInstance device,
        DeviceProfile profile,
        FunctionCode functionCode,
        List<TagDefinition> tags)
    {
        tags.Sort((left, right) => left.Address.CompareTo(right.Address));

        List<PollRequest> requests = [];
        List<TagDefinition> run = [];
        int runStart = 0;
        int runEnd = 0;

        foreach (TagDefinition tag in tags)
        {
            int width = TagLayout.RegisterCount(tag);

            if (width > profile.MaxRegistersPerRequest)
            {
                throw new InvalidOperationException(
                    $"Tag '{tag.Name}' spans {width} registers but profile '{profile.Id}' " +
                    $"limits a request to {profile.MaxRegistersPerRequest}.");
            }

            int tagEnd = tag.Address + width;
            bool wouldOverflow = tagEnd - runStart > profile.MaxRegistersPerRequest;
            bool hasGap = tag.Address > runEnd;

            if (run.Count > 0 && (hasGap || wouldOverflow))
            {
                requests.Add(Emit(device, functionCode, runStart, runEnd, run));
                run = [];
            }

            if (run.Count == 0)
            {
                runStart = tag.Address;
                runEnd = tagEnd;
            }
            else
            {
                runEnd = Math.Max(runEnd, tagEnd);
            }

            run.Add(tag);
        }

        if (run.Count > 0)
        {
            requests.Add(Emit(device, functionCode, runStart, runEnd, run));
        }

        return requests;
    }

    private static PollRequest Emit(
        DeviceInstance device,
        FunctionCode functionCode,
        int start,
        int end,
        List<TagDefinition> tags) =>
        new(
            device.SlaveId,
            functionCode,
            (ushort)start,
            (ushort)(end - start),
            [.. tags.Select(tag => new PollRequestTag(tag, tag.Address - start))]);
}
```

- [ ] **Step 5: Run the tests to verify they pass**

Run: `dotnet test --filter PollGroupBuilderTests`
Expected: PASS, 9 tests.

- [ ] **Step 6: Commit**

```bash
git add src/EsModbus.Core/Engine tests/EsModbus.Core.Tests/Engine
git commit -m "feat: merge poll group tags into contiguous register requests"
```

---

### Task 12: Tag cache and change notification

**Files:**
- Create: `src/EsModbus.Core/Engine/TagKey.cs`
- Create: `src/EsModbus.Core/Engine/TagCache.cs`
- Test: `tests/EsModbus.Core.Tests/Engine/TagCacheTests.cs`

**Interfaces:**
- Consumes: `TagSample`, `TagQuality` (Task 6).
- Produces:
  - `readonly record struct TagKey(string DeviceInstanceId, string TagName)`
  - `sealed class TagChangedEventArgs(IReadOnlyList<TagKey> Keys) : EventArgs`
  - `sealed class TagCache` with `void Update(TagKey key, TagSample sample)`, `void UpdateMany(IEnumerable<KeyValuePair<TagKey, TagSample>> samples)`, `void MarkBad(IEnumerable<TagKey> keys, DateTimeOffset utcNow)`, `bool TryGet(TagKey key, out TagSample sample)`, `IReadOnlyList<TagKey> Keys { get; }`, `int MarkStaleOlderThan(TimeSpan maxAge, DateTimeOffset utcNow)`, `event EventHandler<TagChangedEventArgs>? Changed`

The cache is written from channel worker threads and read from the UI thread, so every operation takes a lock and `Keys` returns a snapshot. `Changed` fires once per batch rather than once per tag; this is the coalescing point that keeps a fast bus from saturating the WPF render thread.

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Engine/TagCacheTests.cs`:

```csharp
using EsModbus.Core.Engine;
using EsModbus.Core.Values;

namespace EsModbus.Core.Tests.Engine;

public class TagCacheTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch;

    private static TagSample Good(double value, DateTimeOffset when) =>
        new(value, null, TagQuality.Good, when);

    [Fact]
    public void UpdateThenTryGetReturnsTheSample()
    {
        var cache = new TagCache();
        var key = new TagKey("d1", "voltage");

        cache.Update(key, Good(230.5, At));

        Assert.True(cache.TryGet(key, out TagSample sample));
        Assert.Equal(230.5, sample.Value);
        Assert.Equal(TagQuality.Good, sample.Quality);
    }

    [Fact]
    public void TryGetReturnsFalseForAnUnknownKey()
    {
        Assert.False(new TagCache().TryGet(new TagKey("d1", "missing"), out _));
    }

    [Fact]
    public void UpdateManyRaisesChangedOnceForTheWholeBatch()
    {
        var cache = new TagCache();
        int raised = 0;
        int reported = 0;

        cache.Changed += (_, e) =>
        {
            raised++;
            reported += e.Keys.Count;
        };

        cache.UpdateMany(
        [
            new(new TagKey("d1", "a"), Good(1, At)),
            new(new TagKey("d1", "b"), Good(2, At)),
            new(new TagKey("d1", "c"), Good(3, At)),
        ]);

        Assert.Equal(1, raised);
        Assert.Equal(3, reported);
    }

    [Fact]
    public void MarkBadPreservesTheLastValueButDowngradesQuality()
    {
        var cache = new TagCache();
        var key = new TagKey("d1", "voltage");
        cache.Update(key, Good(230.5, At));

        cache.MarkBad([key], At.AddSeconds(5));

        Assert.True(cache.TryGet(key, out TagSample sample));
        Assert.Equal(230.5, sample.Value);
        Assert.Equal(TagQuality.Bad, sample.Quality);
        Assert.Equal(At.AddSeconds(5), sample.TimestampUtc);
    }

    [Fact]
    public void MarkBadOnAnUnknownKeyCreatesABadEntry()
    {
        var cache = new TagCache();
        var key = new TagKey("d1", "never-read");

        cache.MarkBad([key], At);

        Assert.True(cache.TryGet(key, out TagSample sample));
        Assert.Equal(TagQuality.Bad, sample.Quality);
        Assert.True(double.IsNaN(sample.Value));
    }

    [Fact]
    public void MarkStaleOlderThanDowngradesOnlyGoodSamplesPastTheAge()
    {
        var cache = new TagCache();
        cache.Update(new TagKey("d1", "fresh"), Good(1, At.AddSeconds(9)));
        cache.Update(new TagKey("d1", "old"), Good(2, At));

        int changed = cache.MarkStaleOlderThan(TimeSpan.FromSeconds(5), At.AddSeconds(10));

        Assert.Equal(1, changed);
        Assert.True(cache.TryGet(new TagKey("d1", "old"), out TagSample stale));
        Assert.Equal(TagQuality.Stale, stale.Quality);
        Assert.Equal(2, stale.Value);
        Assert.True(cache.TryGet(new TagKey("d1", "fresh"), out TagSample fresh));
        Assert.Equal(TagQuality.Good, fresh.Quality);
    }

    [Fact]
    public void MarkStaleOlderThanLeavesBadSamplesAlone()
    {
        var cache = new TagCache();
        var key = new TagKey("d1", "broken");
        cache.MarkBad([key], At);

        Assert.Equal(0, cache.MarkStaleOlderThan(TimeSpan.FromSeconds(1), At.AddSeconds(10)));
        cache.TryGet(key, out TagSample sample);
        Assert.Equal(TagQuality.Bad, sample.Quality);
    }

    [Fact]
    public void KeysReturnsASnapshotThatLaterUpdatesDoNotMutate()
    {
        var cache = new TagCache();
        cache.Update(new TagKey("d1", "a"), Good(1, At));

        IReadOnlyList<TagKey> snapshot = cache.Keys;
        cache.Update(new TagKey("d1", "b"), Good(2, At));

        Assert.Single(snapshot);
        Assert.Equal(2, cache.Keys.Count);
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --filter TagCacheTests`
Expected: FAIL, `TagCache` does not exist.

- [ ] **Step 3: Write the key and event args**

`src/EsModbus.Core/Engine/TagKey.cs`:

```csharp
namespace EsModbus.Core.Engine;

/// <summary>Identifies one tag on one device instance.</summary>
public readonly record struct TagKey(string DeviceInstanceId, string TagName)
{
    public override string ToString() => $"{DeviceInstanceId}/{TagName}";
}

public sealed class TagChangedEventArgs(IReadOnlyList<TagKey> keys) : EventArgs
{
    public IReadOnlyList<TagKey> Keys { get; } = keys;
}
```

- [ ] **Step 4: Write the cache**

`src/EsModbus.Core/Engine/TagCache.cs`:

```csharp
using EsModbus.Core.Values;

namespace EsModbus.Core.Engine;

/// <summary>
/// Current value and quality for every tag. Written by channel worker threads,
/// read by the UI thread, so every operation is locked. <see cref="Changed"/>
/// fires once per batch rather than once per tag.
/// </summary>
public sealed class TagCache
{
    private readonly object gate = new();
    private readonly Dictionary<TagKey, TagSample> samples = [];

    public event EventHandler<TagChangedEventArgs>? Changed;

    public IReadOnlyList<TagKey> Keys
    {
        get
        {
            lock (gate)
            {
                return [.. samples.Keys];
            }
        }
    }

    public void Update(TagKey key, TagSample sample) => UpdateMany([new(key, sample)]);

    public void UpdateMany(IEnumerable<KeyValuePair<TagKey, TagSample>> updates)
    {
        List<TagKey> touched = [];

        lock (gate)
        {
            foreach ((TagKey key, TagSample sample) in updates)
            {
                samples[key] = sample;
                touched.Add(key);
            }
        }

        Raise(touched);
    }

    /// <summary>
    /// Keeps the last known value but downgrades quality, so the UI can show what
    /// the value was while making clear it is no longer trustworthy.
    /// </summary>
    public void MarkBad(IEnumerable<TagKey> keys, DateTimeOffset utcNow)
    {
        List<TagKey> touched = [];

        lock (gate)
        {
            foreach (TagKey key in keys)
            {
                samples[key] = samples.TryGetValue(key, out TagSample previous)
                    ? previous with { Quality = TagQuality.Bad, TimestampUtc = utcNow }
                    : TagSample.Bad(utcNow);

                touched.Add(key);
            }
        }

        Raise(touched);
    }

    public int MarkStaleOlderThan(TimeSpan maxAge, DateTimeOffset utcNow)
    {
        List<TagKey> touched = [];

        lock (gate)
        {
            foreach ((TagKey key, TagSample sample) in samples.ToList())
            {
                if (sample.Quality == TagQuality.Good && utcNow - sample.TimestampUtc > maxAge)
                {
                    samples[key] = sample with { Quality = TagQuality.Stale };
                    touched.Add(key);
                }
            }
        }

        Raise(touched);
        return touched.Count;
    }

    public bool TryGet(TagKey key, out TagSample sample)
    {
        lock (gate)
        {
            return samples.TryGetValue(key, out sample);
        }
    }

    private void Raise(List<TagKey> touched)
    {
        if (touched.Count > 0)
        {
            Changed?.Invoke(this, new TagChangedEventArgs(touched));
        }
    }
}
```

- [ ] **Step 5: Run the tests to verify they pass**

Run: `dotnet test --filter TagCacheTests`
Expected: PASS, 8 tests.

- [ ] **Step 6: Commit**

```bash
git add src/EsModbus.Core/Engine/TagKey.cs src/EsModbus.Core/Engine/TagCache.cs tests/EsModbus.Core.Tests/Engine/TagCacheTests.cs
git commit -m "feat: add tag cache with quality tracking and batched change events"
```

---

### Task 13: Channel and device statistics

**Files:**
- Create: `src/EsModbus.Core/Diagnostics/ChannelStats.cs`
- Test: `tests/EsModbus.Core.Tests/Diagnostics/ChannelStatsTests.cs`

Cheap to collect now, and the complete data source for Phase 4's diagnosis views.

**Interfaces:**
- Consumes: nothing.
- Produces:
  - `readonly record struct StatsSnapshot(long Transactions, long Successes, long Timeouts, long CrcErrors, long ExceptionResponses, long FramingErrors)` with `double SuccessRate { get; }` returning 0 when `Transactions` is 0
  - `sealed class ChannelStats` with `void RecordSuccess(byte slaveId)`, `void RecordTimeout(byte slaveId)`, `void RecordCrcError(byte slaveId)`, `void RecordExceptionResponse(byte slaveId)`, `void RecordFramingError(byte slaveId)`, `StatsSnapshot Channel { get; }`, `IReadOnlyDictionary<byte, StatsSnapshot> PerSlave()`, `void Reset()`

Every counter is incremented from the worker thread and read from the UI thread, so all access is locked.

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Diagnostics/ChannelStatsTests.cs`:

```csharp
using EsModbus.Core.Diagnostics;

namespace EsModbus.Core.Tests.Diagnostics;

public class ChannelStatsTests
{
    [Fact]
    public void EachRecordCallCountsOneTransaction()
    {
        var stats = new ChannelStats();

        stats.RecordSuccess(1);
        stats.RecordTimeout(1);
        stats.RecordCrcError(1);
        stats.RecordExceptionResponse(1);
        stats.RecordFramingError(1);

        StatsSnapshot snapshot = stats.Channel;
        Assert.Equal(5, snapshot.Transactions);
        Assert.Equal(1, snapshot.Successes);
        Assert.Equal(1, snapshot.Timeouts);
        Assert.Equal(1, snapshot.CrcErrors);
        Assert.Equal(1, snapshot.ExceptionResponses);
        Assert.Equal(1, snapshot.FramingErrors);
    }

    [Fact]
    public void SuccessRateIsSuccessesOverTransactions()
    {
        var stats = new ChannelStats();
        stats.RecordSuccess(1);
        stats.RecordSuccess(1);
        stats.RecordSuccess(1);
        stats.RecordTimeout(1);

        Assert.Equal(0.75, stats.Channel.SuccessRate, 5);
    }

    [Fact]
    public void SuccessRateIsZeroBeforeAnyTransaction()
    {
        Assert.Equal(0.0, new ChannelStats().Channel.SuccessRate);
    }

    [Fact]
    public void PerSlaveKeepsSeparateCountersAndSumsToTheChannel()
    {
        var stats = new ChannelStats();
        stats.RecordSuccess(1);
        stats.RecordSuccess(1);
        stats.RecordTimeout(2);

        IReadOnlyDictionary<byte, StatsSnapshot> perSlave = stats.PerSlave();

        Assert.Equal(2, perSlave[1].Successes);
        Assert.Equal(0, perSlave[1].Timeouts);
        Assert.Equal(1, perSlave[2].Timeouts);
        Assert.Equal(3, stats.Channel.Transactions);
    }

    [Fact]
    public void ResetClearsChannelAndPerSlaveCounters()
    {
        var stats = new ChannelStats();
        stats.RecordSuccess(1);

        stats.Reset();

        Assert.Equal(0, stats.Channel.Transactions);
        Assert.Empty(stats.PerSlave());
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --filter ChannelStatsTests`
Expected: FAIL, `ChannelStats` does not exist.

- [ ] **Step 3: Write the implementation**

`src/EsModbus.Core/Diagnostics/ChannelStats.cs`:

```csharp
namespace EsModbus.Core.Diagnostics;

public readonly record struct StatsSnapshot(
    long Transactions,
    long Successes,
    long Timeouts,
    long CrcErrors,
    long ExceptionResponses,
    long FramingErrors)
{
    public double SuccessRate => Transactions == 0 ? 0.0 : (double)Successes / Transactions;
}

/// <summary>
/// Per-channel and per-slave transaction counters. Written by the worker thread,
/// read by the UI thread. Phase 4's diagnosis views read nothing else.
/// </summary>
public sealed class ChannelStats
{
    private sealed class Counters
    {
        public long Transactions;
        public long Successes;
        public long Timeouts;
        public long CrcErrors;
        public long ExceptionResponses;
        public long FramingErrors;

        public StatsSnapshot Snapshot() => new(
            Transactions, Successes, Timeouts, CrcErrors, ExceptionResponses, FramingErrors);
    }

    private readonly object gate = new();
    private readonly Counters channel = new();
    private readonly Dictionary<byte, Counters> perSlave = [];

    public StatsSnapshot Channel
    {
        get
        {
            lock (gate)
            {
                return channel.Snapshot();
            }
        }
    }

    public void RecordSuccess(byte slaveId) => Record(slaveId, c => c.Successes++);

    public void RecordTimeout(byte slaveId) => Record(slaveId, c => c.Timeouts++);

    public void RecordCrcError(byte slaveId) => Record(slaveId, c => c.CrcErrors++);

    public void RecordExceptionResponse(byte slaveId) => Record(slaveId, c => c.ExceptionResponses++);

    public void RecordFramingError(byte slaveId) => Record(slaveId, c => c.FramingErrors++);

    public IReadOnlyDictionary<byte, StatsSnapshot> PerSlave()
    {
        lock (gate)
        {
            return perSlave.ToDictionary(pair => pair.Key, pair => pair.Value.Snapshot());
        }
    }

    public void Reset()
    {
        lock (gate)
        {
            channel.Transactions = 0;
            channel.Successes = 0;
            channel.Timeouts = 0;
            channel.CrcErrors = 0;
            channel.ExceptionResponses = 0;
            channel.FramingErrors = 0;
            perSlave.Clear();
        }
    }

    private void Record(byte slaveId, Action<Counters> increment)
    {
        lock (gate)
        {
            if (!perSlave.TryGetValue(slaveId, out Counters? slave))
            {
                slave = new Counters();
                perSlave[slaveId] = slave;
            }

            channel.Transactions++;
            slave.Transactions++;
            increment(channel);
            increment(slave);
        }
    }
}
```

- [ ] **Step 4: Run the tests to verify they pass**

Run: `dotnet test --filter ChannelStatsTests`
Expected: PASS, 5 tests.

- [ ] **Step 5: Commit**

```bash
git add src/EsModbus.Core/Diagnostics tests/EsModbus.Core.Tests/Diagnostics
git commit -m "feat: count per-channel and per-slave transaction outcomes"
```

---

### Task 14: Clock and poll scheduler

**Files:**
- Create: `src/EsModbus.Core/Time/IClock.cs`
- Create: `src/EsModbus.Core/Engine/PollScheduler.cs`
- Test: `tests/EsModbus.Core.Tests/Time/FakeClock.cs`
- Test: `tests/EsModbus.Core.Tests/Engine/PollSchedulerTests.cs`

**Interfaces:**
- Consumes: nothing.
- Produces:
  - `interface IClock { DateTimeOffset UtcNow { get; } }`
  - `sealed class SystemClock : IClock`
  - `sealed class FakeClock(DateTimeOffset start) : IClock` with `void Advance(TimeSpan by)` — test project
  - `sealed class PollScheduler(IClock clock, TimeSpan maxBackoff)` with `void Register(string key, TimeSpan interval)`, `void Unregister(string key)`, `IReadOnlyList<string> TakeDue()`, `void ReportSuccess(string key)`, `void ReportFailure(string key)`, `TimeSpan TimeUntilNextDue()`, `IReadOnlyList<string> Keys { get; }`

A newly registered key is due immediately, so a fresh channel starts polling without waiting one interval. `TakeDue` reschedules each key it returns. `ReportFailure` doubles that key's backoff multiplier and pushes its next due time out, capped at `maxBackoff`; `ReportSuccess` resets the multiplier to one. Back-off applies per key, so one dead register block does not slow down the rest of the device.

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Engine/PollSchedulerTests.cs`:

```csharp
using EsModbus.Core.Engine;
using EsModbus.Core.Tests.Time;

namespace EsModbus.Core.Tests.Engine;

public class PollSchedulerTests
{
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(60);

    private static (PollScheduler Scheduler, FakeClock Clock) Create()
    {
        var clock = new FakeClock(DateTimeOffset.UnixEpoch);
        return (new PollScheduler(clock, MaxBackoff), clock);
    }

    [Fact]
    public void ANewlyRegisteredKeyIsDueImmediately()
    {
        (PollScheduler scheduler, _) = Create();
        scheduler.Register("a", TimeSpan.FromSeconds(1));

        Assert.Equal(["a"], scheduler.TakeDue());
    }

    [Fact]
    public void TakeDueDoesNotReturnTheSameKeyTwiceWithoutTimePassing()
    {
        (PollScheduler scheduler, _) = Create();
        scheduler.Register("a", TimeSpan.FromSeconds(1));

        scheduler.TakeDue();

        Assert.Empty(scheduler.TakeDue());
    }

    [Fact]
    public void TheKeyIsDueAgainAfterItsInterval()
    {
        (PollScheduler scheduler, FakeClock clock) = Create();
        scheduler.Register("a", TimeSpan.FromSeconds(1));
        scheduler.TakeDue();

        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(["a"], scheduler.TakeDue());
    }

    [Fact]
    public void OnlyDueKeysAreReturned()
    {
        (PollScheduler scheduler, FakeClock clock) = Create();
        scheduler.Register("fast", TimeSpan.FromSeconds(1));
        scheduler.Register("slow", TimeSpan.FromSeconds(10));
        scheduler.TakeDue();

        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(["fast"], scheduler.TakeDue());
    }

    [Fact]
    public void ReportFailureDoublesTheDelayBeforeTheNextPoll()
    {
        (PollScheduler scheduler, FakeClock clock) = Create();
        scheduler.Register("a", TimeSpan.FromSeconds(1));
        scheduler.TakeDue();
        scheduler.ReportFailure("a");

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(scheduler.TakeDue());

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(["a"], scheduler.TakeDue());
    }

    [Fact]
    public void RepeatedFailuresBackOffExponentially()
    {
        (PollScheduler scheduler, FakeClock clock) = Create();
        scheduler.Register("a", TimeSpan.FromSeconds(1));
        scheduler.TakeDue();
        scheduler.ReportFailure("a");
        scheduler.ReportFailure("a");

        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Empty(scheduler.TakeDue());

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(["a"], scheduler.TakeDue());
    }

    [Fact]
    public void BackoffIsCappedAtMaxBackoff()
    {
        var clock = new FakeClock(DateTimeOffset.UnixEpoch);
        var scheduler = new PollScheduler(clock, TimeSpan.FromSeconds(5));
        scheduler.Register("a", TimeSpan.FromSeconds(1));
        scheduler.TakeDue();

        for (int i = 0; i < 10; i++)
        {
            scheduler.ReportFailure("a");
        }

        clock.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(["a"], scheduler.TakeDue());
    }

    [Fact]
    public void ReportSuccessClearsTheBackoff()
    {
        (PollScheduler scheduler, FakeClock clock) = Create();
        scheduler.Register("a", TimeSpan.FromSeconds(1));
        scheduler.TakeDue();
        scheduler.ReportFailure("a");
        scheduler.ReportFailure("a");
        scheduler.ReportSuccess("a");

        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(["a"], scheduler.TakeDue());
    }

    [Fact]
    public void BackoffOnOneKeyDoesNotDelayAnother()
    {
        (PollScheduler scheduler, FakeClock clock) = Create();
        scheduler.Register("bad", TimeSpan.FromSeconds(1));
        scheduler.Register("good", TimeSpan.FromSeconds(1));
        scheduler.TakeDue();
        scheduler.ReportFailure("bad");

        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(["good"], scheduler.TakeDue());
    }

    [Fact]
    public void TimeUntilNextDueReportsTheShortestWait()
    {
        (PollScheduler scheduler, FakeClock clock) = Create();
        scheduler.Register("fast", TimeSpan.FromSeconds(1));
        scheduler.Register("slow", TimeSpan.FromSeconds(10));
        scheduler.TakeDue();

        Assert.Equal(TimeSpan.FromSeconds(1), scheduler.TimeUntilNextDue());

        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(TimeSpan.Zero, scheduler.TimeUntilNextDue());
    }

    [Fact]
    public void TimeUntilNextDueIsInfiniteWhenNothingIsRegistered()
    {
        (PollScheduler scheduler, _) = Create();

        Assert.Equal(Timeout.InfiniteTimeSpan, scheduler.TimeUntilNextDue());
    }

    [Fact]
    public void UnregisterRemovesTheKey()
    {
        (PollScheduler scheduler, _) = Create();
        scheduler.Register("a", TimeSpan.FromSeconds(1));

        scheduler.Unregister("a");

        Assert.Empty(scheduler.Keys);
        Assert.Empty(scheduler.TakeDue());
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --filter PollSchedulerTests`
Expected: FAIL, `PollScheduler` does not exist.

- [ ] **Step 3: Write the clock**

`src/EsModbus.Core/Time/IClock.cs`:

```csharp
namespace EsModbus.Core.Time;

/// <summary>Injected so scheduling is testable without any test waiting in real time.</summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
```

`tests/EsModbus.Core.Tests/Time/FakeClock.cs`:

```csharp
using EsModbus.Core.Time;

namespace EsModbus.Core.Tests.Time;

public sealed class FakeClock(DateTimeOffset start) : IClock
{
    public DateTimeOffset UtcNow { get; private set; } = start;

    public void Advance(TimeSpan by) => UtcNow += by;
}
```

- [ ] **Step 4: Write the scheduler**

`src/EsModbus.Core/Engine/PollScheduler.cs`:

```csharp
using EsModbus.Core.Time;

namespace EsModbus.Core.Engine;

/// <summary>
/// Decides which poll groups are due. Back-off is per key, so one dead register
/// block does not slow down the rest of the device.
/// </summary>
public sealed class PollScheduler(IClock clock, TimeSpan maxBackoff)
{
    private sealed class Entry(TimeSpan interval, DateTimeOffset nextDue)
    {
        public TimeSpan Interval { get; } = interval;

        public DateTimeOffset NextDue { get; set; } = nextDue;

        public int BackoffMultiplier { get; set; } = 1;
    }

    private readonly object gate = new();
    private readonly Dictionary<string, Entry> entries = [];

    public IReadOnlyList<string> Keys
    {
        get
        {
            lock (gate)
            {
                return [.. entries.Keys];
            }
        }
    }

    /// <summary>A new key is due at once, so a fresh channel starts polling immediately.</summary>
    public void Register(string key, TimeSpan interval)
    {
        lock (gate)
        {
            entries[key] = new Entry(interval, clock.UtcNow);
        }
    }

    public void Unregister(string key)
    {
        lock (gate)
        {
            entries.Remove(key);
        }
    }

    public IReadOnlyList<string> TakeDue()
    {
        DateTimeOffset now = clock.UtcNow;
        List<string> due = [];

        lock (gate)
        {
            foreach ((string key, Entry entry) in entries)
            {
                if (entry.NextDue <= now)
                {
                    due.Add(key);
                    entry.NextDue = now + EffectiveInterval(entry);
                }
            }
        }

        return due;
    }

    public void ReportSuccess(string key)
    {
        lock (gate)
        {
            if (entries.TryGetValue(key, out Entry? entry))
            {
                entry.BackoffMultiplier = 1;
            }
        }
    }

    public void ReportFailure(string key)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(key, out Entry? entry))
            {
                return;
            }

            entry.BackoffMultiplier *= 2;
            entry.NextDue = clock.UtcNow + EffectiveInterval(entry);
        }
    }

    public TimeSpan TimeUntilNextDue()
    {
        DateTimeOffset now = clock.UtcNow;

        lock (gate)
        {
            if (entries.Count == 0)
            {
                return Timeout.InfiniteTimeSpan;
            }

            TimeSpan shortest = entries.Values.Min(entry => entry.NextDue - now);
            return shortest < TimeSpan.Zero ? TimeSpan.Zero : shortest;
        }
    }

    private TimeSpan EffectiveInterval(Entry entry)
    {
        TimeSpan scaled = entry.Interval * entry.BackoffMultiplier;
        return scaled > maxBackoff ? maxBackoff : scaled;
    }
}
```

- [ ] **Step 5: Run the tests to verify they pass**

Run: `dotnet test --filter PollSchedulerTests`
Expected: PASS, 12 tests.

- [ ] **Step 6: Commit**

```bash
git add src/EsModbus.Core/Time src/EsModbus.Core/Engine/PollScheduler.cs tests/EsModbus.Core.Tests/Time tests/EsModbus.Core.Tests/Engine/PollSchedulerTests.cs
git commit -m "feat: add injectable clock and per-group poll scheduler with back-off"
```

---

### Task 15: Channel worker

**Files:**
- Create: `src/EsModbus.Core/Engine/ChannelState.cs`
- Create: `src/EsModbus.Core/Engine/ChannelWorker.cs`
- Test: `tests/EsModbus.Core.Tests/Engine/ChannelWorkerTests.cs`

The transaction loop. One instance owns one COM port on one thread, because RS-485 is half-duplex.

**Interfaces:**
- Consumes: `ChannelConfig`, `DeviceInstance` (Task 10), `DeviceProfile` (Task 6), `PollGroupBuilder`, `PollRequest` (Task 11), `TagCache`, `TagKey` (Task 12), `ChannelStats` (Task 13), `PollScheduler`, `IClock` (Task 14), `ModbusRtuClient` (Task 5), `ISerialTransport` (Task 4), `TagValueDecoder` (Task 7).
- Produces:
  - `enum ChannelState { Stopped, Connecting, Connected, Disconnected }`
  - `sealed class ChannelStateChangedEventArgs(ChannelState state, string? reason) : EventArgs`
  - `sealed class ChannelWorker : IDisposable` — constructor `(ChannelConfig config, IReadOnlyDictionary<string, DeviceProfile> profiles, Func<ISerialTransport> transportFactory, TagCache cache, ChannelStats stats, IClock clock, Action<TimeSpan>? sleep = null)`
  - `ChannelState State { get; }`, `event EventHandler<ChannelStateChangedEventArgs>? StateChanged`
  - `void Start()`, `void Stop()`, `void Dispose()`
  - `bool RunOnce()` — executes at most one scheduler tick; returns true when work was done. `Start` runs this on a background thread; tests call it directly.
  - `IReadOnlyList<TagKey> TagKeys { get; }` — every tag this channel owns

`sleep` is injected so tests do not wait out inter-frame delays in real time.

Retry policy: timeouts, CRC errors and framing errors are retried up to `config.RetryCount`. An exception response is **not** retried — the slave has told us the request is invalid, and repeating it is pure bus noise. An `IOException` means the port vanished: the worker closes it, marks every tag on the channel `Bad`, and enters `Disconnected` with a reconnect backoff doubling from one second to thirty.

> **Deliberate deviation from spec §5.** The spec describes a priority-ordered transaction queue so Phase 2 writes can preempt polls. Phase 1 issues no writes, so a priority queue would have exactly one producer and nothing to prioritise — dead abstraction that cannot be tested against its actual purpose. `RunOnce` instead drains `PollScheduler.TakeDue()` directly. The seam that matters is preserved: `RunOnce` is the single point where work is selected, so Phase 2 adds a write queue consulted before `TakeDue()` without touching `Execute`, the retry policy or the reconnect logic. Revisit this when Phase 2 is specified, not before.

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Engine/ChannelWorkerTests.cs`:

```csharp
using EsModbus.Core.Diagnostics;
using EsModbus.Core.Engine;
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Tests.Time;
using EsModbus.Core.Tests.Transport;
using EsModbus.Core.Transport;
using EsModbus.Core.Values;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Tests.Engine;

public class ChannelWorkerTests
{
    private static readonly TagKey VoltageKey = new("meter-1", "voltage");

    private static DeviceProfile Profile() => new()
    {
        Id = "p",
        Name = "P",
        PollGroups = [new PollGroupDefinition { Name = "default", IntervalMs = 1000 }],
        Tags =
        [
            new TagDefinition
            {
                Name = "voltage",
                Address = 0,
                DataType = ModbusDataType.UInt16,
                FunctionCode = FunctionCode.ReadHoldingRegisters,
                Scale = 0.1,
            },
        ],
    };

    private static ChannelConfig Config(int retryCount = 3) => new()
    {
        Id = "bus-1",
        Serial = new SerialSettings { PortName = "COM9" },
        RetryCount = retryCount,
        Devices =
        [
            new DeviceInstance
            {
                Id = "meter-1",
                DisplayName = "Meter 1",
                ProfileId = "p",
                SlaveId = 1,
            },
        ],
    };

    private sealed class Harness
    {
        public FakeClock Clock { get; } = new(DateTimeOffset.UnixEpoch);

        public TagCache Cache { get; } = new();

        public ChannelStats Stats { get; } = new();

        public List<FakeSerialTransport> Transports { get; } = [];

        public ChannelWorker Create(ChannelConfig config)
        {
            return new ChannelWorker(
                config,
                new Dictionary<string, DeviceProfile> { ["p"] = Profile() },
                () =>
                {
                    var transport = new FakeSerialTransport();
                    Transports.Add(transport);
                    return transport;
                },
                Cache,
                Stats,
                Clock,
                sleep: _ => { });
        }
    }

    /// <summary>Slave 1, function 3, one register holding 2305 (230.5 V after scaling).</summary>
    private static byte[] GoodResponse() =>
        ModbusCrc.Append([0x01, 0x03, 0x02, 0x09, 0x01]);

    [Fact]
    public void ASuccessfulPollDecodesAndCachesTheValue()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config());
        worker.RunOnce(); // connects
        harness.Transports[0].EnqueueResponse(GoodResponse());

        worker.RunOnce();

        Assert.True(harness.Cache.TryGet(VoltageKey, out TagSample sample));
        Assert.Equal(230.5, sample.Value, 5);
        Assert.Equal(TagQuality.Good, sample.Quality);
        Assert.Equal(1, harness.Stats.Channel.Successes);
    }

    [Fact]
    public void ConnectingTransitionsToConnected()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config());
        Assert.Equal(ChannelState.Stopped, worker.State);

        worker.RunOnce();

        Assert.Equal(ChannelState.Connected, worker.State);
        Assert.Equal(1, harness.Transports[0].OpenCount);
    }

    [Fact]
    public void ATimeoutIsRetriedUpToTheRetryCountThenMarksTagsBad()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config(retryCount: 2));
        worker.RunOnce();
        harness.Transports[0].EnqueueTimeout();
        harness.Transports[0].EnqueueTimeout();

        worker.RunOnce();

        Assert.Equal(2, harness.Transports[0].Written.Count);
        Assert.Equal(2, harness.Stats.Channel.Timeouts);
        Assert.True(harness.Cache.TryGet(VoltageKey, out TagSample sample));
        Assert.Equal(TagQuality.Bad, sample.Quality);
    }

    [Fact]
    public void ARetryThatSucceedsLeavesTheTagGood()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config(retryCount: 3));
        worker.RunOnce();
        harness.Transports[0].EnqueueTimeout();
        harness.Transports[0].EnqueueResponse(GoodResponse());

        worker.RunOnce();

        Assert.True(harness.Cache.TryGet(VoltageKey, out TagSample sample));
        Assert.Equal(TagQuality.Good, sample.Quality);
        Assert.Equal(1, harness.Stats.Channel.Timeouts);
        Assert.Equal(1, harness.Stats.Channel.Successes);
    }

    [Fact]
    public void AnExceptionResponseIsNotRetriedBecauseTheRequestItselfIsRejected()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config(retryCount: 3));
        worker.RunOnce();
        harness.Transports[0].EnqueueResponse(ModbusCrc.Append([0x01, 0x83, 0x02]));

        worker.RunOnce();

        Assert.Single(harness.Transports[0].Written);
        Assert.Equal(1, harness.Stats.Channel.ExceptionResponses);
        Assert.True(harness.Cache.TryGet(VoltageKey, out TagSample sample));
        Assert.Equal(TagQuality.Bad, sample.Quality);
    }

    [Fact]
    public void ACrcErrorIsCountedAndRetried()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config(retryCount: 2));
        worker.RunOnce();
        byte[] corrupt = GoodResponse();
        corrupt[^1] ^= 0xFF;
        harness.Transports[0].EnqueueResponse(corrupt);
        harness.Transports[0].EnqueueResponse(GoodResponse());

        worker.RunOnce();

        Assert.Equal(1, harness.Stats.Channel.CrcErrors);
        Assert.Equal(1, harness.Stats.Channel.Successes);
    }

    [Fact]
    public void PortLossMarksEveryTagBadAndEntersDisconnected()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config());
        worker.RunOnce();
        harness.Transports[0].EnqueuePortLoss();

        worker.RunOnce();

        Assert.Equal(ChannelState.Disconnected, worker.State);
        Assert.True(harness.Cache.TryGet(VoltageKey, out TagSample sample));
        Assert.Equal(TagQuality.Bad, sample.Quality);
    }

    [Fact]
    public void ReconnectIsAttemptedOnceTheBackoffHasElapsed()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config());
        worker.RunOnce();
        harness.Transports[0].EnqueuePortLoss();
        worker.RunOnce();

        // Too soon: still backing off.
        worker.RunOnce();
        Assert.Single(harness.Transports);

        harness.Clock.Advance(TimeSpan.FromSeconds(2));
        worker.RunOnce();

        Assert.Equal(2, harness.Transports.Count);
        Assert.Equal(ChannelState.Connected, worker.State);
    }

    [Fact]
    public void StateChangedFiresOnEveryTransition()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config());
        List<ChannelState> observed = [];
        worker.StateChanged += (_, e) => observed.Add(e.State);

        worker.RunOnce();
        harness.Transports[0].EnqueuePortLoss();
        worker.RunOnce();

        Assert.Contains(ChannelState.Connected, observed);
        Assert.Contains(ChannelState.Disconnected, observed);
    }

    [Fact]
    public void ADisabledDeviceIsNeverPolled()
    {
        ChannelConfig config = Config();
        config.Devices[0].Enabled = false;
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(config);

        worker.RunOnce();
        worker.RunOnce();

        Assert.Empty(harness.Transports[0].Written);
        Assert.Empty(worker.TagKeys);
    }

    [Fact]
    public void TagKeysListsEveryTagOnTheChannel()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(Config());

        Assert.Equal([VoltageKey], worker.TagKeys);
    }

    [Fact]
    public void AMissingProfileLeavesTheDeviceUnpolledRatherThanCrashing()
    {
        ChannelConfig config = Config();
        config.Devices[0].ProfileId = "no-such-profile";
        var harness = new Harness();
        using ChannelWorker worker = harness.Create(config);

        worker.RunOnce();
        worker.RunOnce();

        Assert.Empty(worker.TagKeys);
        Assert.Empty(harness.Transports[0].Written);
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --filter ChannelWorkerTests`
Expected: FAIL, `ChannelWorker` does not exist.

- [ ] **Step 3: Write the state types**

`src/EsModbus.Core/Engine/ChannelState.cs`:

```csharp
namespace EsModbus.Core.Engine;

public enum ChannelState
{
    Stopped,
    Connecting,
    Connected,
    Disconnected,
}

public sealed class ChannelStateChangedEventArgs(ChannelState state, string? reason) : EventArgs
{
    public ChannelState State { get; } = state;

    public string? Reason { get; } = reason;
}
```

- [ ] **Step 4: Write the worker**

`src/EsModbus.Core/Engine/ChannelWorker.cs`:

```csharp
using EsModbus.Core.Diagnostics;
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Time;
using EsModbus.Core.Transport;
using EsModbus.Core.Values;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Engine;

/// <summary>
/// Owns one COM port on one thread and runs one transaction at a time, because
/// RS-485 is half-duplex and concurrent transactions on a bus are collisions
/// rather than races that locking could resolve.
/// </summary>
public sealed class ChannelWorker : IDisposable
{
    private sealed record ScheduledGroup(
        DeviceInstance Device,
        IReadOnlyList<PollRequest> Requests,
        IReadOnlyList<TagKey> TagKeys);

    private static readonly TimeSpan MinReconnectDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxReconnectDelay = TimeSpan.FromSeconds(30);

    private readonly ChannelConfig config;
    private readonly Func<ISerialTransport> transportFactory;
    private readonly TagCache cache;
    private readonly ChannelStats stats;
    private readonly IClock clock;
    private readonly Action<TimeSpan> sleep;
    private readonly PollScheduler scheduler;
    private readonly Dictionary<string, ScheduledGroup> groups = [];
    private readonly List<TagKey> tagKeys = [];
    private readonly TimeSpan interFrameDelay;
    private readonly TimeSpan responseTimeout;

    private ISerialTransport? transport;
    private ModbusRtuClient? client;
    private CancellationTokenSource? cancellation;
    private Thread? thread;
    private TimeSpan reconnectDelay = MinReconnectDelay;
    private DateTimeOffset nextConnectAttempt = DateTimeOffset.MinValue;

    public ChannelWorker(
        ChannelConfig config,
        IReadOnlyDictionary<string, DeviceProfile> profiles,
        Func<ISerialTransport> transportFactory,
        TagCache cache,
        ChannelStats stats,
        IClock clock,
        Action<TimeSpan>? sleep = null)
    {
        this.config = config;
        this.transportFactory = transportFactory;
        this.cache = cache;
        this.stats = stats;
        this.clock = clock;
        this.sleep = sleep ?? Thread.Sleep;

        interFrameDelay = config.InterFrameDelay();
        responseTimeout = TimeSpan.FromMilliseconds(config.ResponseTimeoutMs);
        scheduler = new PollScheduler(clock, MaxReconnectDelay);

        BuildSchedule(profiles);
    }

    public ChannelState State { get; private set; } = ChannelState.Stopped;

    public event EventHandler<ChannelStateChangedEventArgs>? StateChanged;

    public IReadOnlyList<TagKey> TagKeys => tagKeys;

    public void Start()
    {
        if (thread is not null)
        {
            return;
        }

        cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;

        thread = new Thread(() =>
        {
            while (!token.IsCancellationRequested)
            {
                if (!RunOnce())
                {
                    TimeSpan wait = scheduler.TimeUntilNextDue();
                    sleep(wait == Timeout.InfiniteTimeSpan || wait > MinReconnectDelay
                        ? MinReconnectDelay
                        : wait);
                }
            }
        })
        {
            IsBackground = true,
            Name = $"esmodbus-{config.Id}",
        };

        thread.Start();
    }

    public void Stop()
    {
        cancellation?.Cancel();
        thread?.Join(TimeSpan.FromSeconds(2));
        thread = null;
        cancellation?.Dispose();
        cancellation = null;

        CloseTransport();
        SetState(ChannelState.Stopped, "Stopped by request.");
    }

    /// <summary>
    /// Executes at most one scheduler tick. Returns true when work was done.
    /// <see cref="Start"/> calls this in a loop; tests call it directly.
    /// </summary>
    public bool RunOnce()
    {
        if (transport is null || !transport.IsOpen)
        {
            return TryConnect();
        }

        IReadOnlyList<string> due = scheduler.TakeDue();

        if (due.Count == 0)
        {
            return false;
        }

        foreach (string key in due)
        {
            if (!groups.TryGetValue(key, out ScheduledGroup? group))
            {
                continue;
            }

            if (!PollGroup(key, group))
            {
                // The port vanished; abandon the rest of this tick.
                return true;
            }
        }

        return true;
    }

    public void Dispose()
    {
        Stop();
        transport?.Dispose();
    }

    private void BuildSchedule(IReadOnlyDictionary<string, DeviceProfile> profiles)
    {
        foreach (DeviceInstance device in config.Devices.Where(d => d.Enabled))
        {
            if (!profiles.TryGetValue(device.ProfileId, out DeviceProfile? profile))
            {
                // A workspace referencing a deleted profile must not crash the channel.
                continue;
            }

            foreach (PollGroupDefinition pollGroup in profile.PollGroups)
            {
                IReadOnlyList<PollRequest> requests =
                    PollGroupBuilder.Build(device, profile, pollGroup.Name);

                if (requests.Count == 0)
                {
                    continue;
                }

                List<TagKey> keys =
                [
                    .. requests
                        .SelectMany(request => request.Tags)
                        .Select(entry => new TagKey(device.Id, entry.Tag.Name)),
                ];

                string key = $"{device.Id}|{pollGroup.Name}";
                groups[key] = new ScheduledGroup(device, requests, keys);
                tagKeys.AddRange(keys);

                scheduler.Register(key, TimeSpan.FromMilliseconds(device.IntervalMsFor(pollGroup)));
            }
        }
    }

    private bool TryConnect()
    {
        if (clock.UtcNow < nextConnectAttempt)
        {
            return false;
        }

        SetState(ChannelState.Connecting, $"Opening {config.Serial.PortName}.");

        try
        {
            transport = transportFactory();
            transport.Open();
            client = new ModbusRtuClient(transport, responseTimeout);
            reconnectDelay = MinReconnectDelay;
            SetState(ChannelState.Connected, null);
            return true;
        }
        catch (Exception exception)
        {
            CloseTransport();
            ScheduleReconnect();
            SetState(ChannelState.Disconnected, exception.Message);
            return false;
        }
    }

    private bool PollGroup(string schedulerKey, ScheduledGroup group)
    {
        bool allSucceeded = true;

        foreach (PollRequest request in group.Requests)
        {
            TransactionOutcome outcome = ExecuteWithRetries(request, group.Device.Id);

            if (outcome == TransactionOutcome.PortLost)
            {
                return false;
            }

            if (outcome == TransactionOutcome.Failed)
            {
                allSucceeded = false;
                cache.MarkBad(
                    request.Tags.Select(entry => new TagKey(group.Device.Id, entry.Tag.Name)),
                    clock.UtcNow);
            }
        }

        if (allSucceeded)
        {
            scheduler.ReportSuccess(schedulerKey);
        }
        else
        {
            scheduler.ReportFailure(schedulerKey);
        }

        return true;
    }

    private enum TransactionOutcome
    {
        Succeeded,
        Failed,
        PortLost,
    }

    private TransactionOutcome ExecuteWithRetries(PollRequest request, string deviceId)
    {
        for (int attempt = 0; attempt < Math.Max(1, config.RetryCount); attempt++)
        {
            try
            {
                Execute(request, deviceId);
                stats.RecordSuccess(request.SlaveId);
                return TransactionOutcome.Succeeded;
            }
            catch (ModbusExceptionResponseException)
            {
                // The slave rejected the request itself. Repeating it is pure bus noise.
                stats.RecordExceptionResponse(request.SlaveId);
                return TransactionOutcome.Failed;
            }
            catch (ModbusTimeoutException)
            {
                stats.RecordTimeout(request.SlaveId);
            }
            catch (ModbusCrcException)
            {
                stats.RecordCrcError(request.SlaveId);
            }
            catch (ModbusFramingException)
            {
                stats.RecordFramingError(request.SlaveId);
            }
            catch (IOException exception)
            {
                HandlePortLoss(exception);
                return TransactionOutcome.PortLost;
            }
        }

        return TransactionOutcome.Failed;
    }

    private void Execute(PollRequest request, string deviceId)
    {
        ModbusRtuClient active = client
            ?? throw new IOException("Channel has no open client.");

        DateTimeOffset now = clock.UtcNow;
        List<KeyValuePair<TagKey, TagSample>> updates = [];

        if (request.FunctionCode.IsBitFunction())
        {
            bool[] bits = active.ReadBits(
                request.SlaveId, request.FunctionCode, request.StartAddress, request.Quantity);

            foreach (PollRequestTag entry in request.Tags)
            {
                updates.Add(new(
                    new TagKey(deviceId, entry.Tag.Name),
                    TagValueDecoder.DecodeBit(entry.Tag, bits, entry.RegisterOffset, now)));
            }
        }
        else
        {
            ushort[] registers = active.ReadRegisters(
                request.SlaveId, request.FunctionCode, request.StartAddress, request.Quantity);

            foreach (PollRequestTag entry in request.Tags)
            {
                updates.Add(new(
                    new TagKey(deviceId, entry.Tag.Name),
                    TagValueDecoder.DecodeRegisters(entry.Tag, registers, entry.RegisterOffset, now)));
            }
        }

        cache.UpdateMany(updates);

        // RTU requires 3.5 character times of silence between frames. Skipping this
        // produces intermittent, unreproducible corruption on busy buses.
        sleep(interFrameDelay);
    }

    private void HandlePortLoss(Exception exception)
    {
        CloseTransport();
        cache.MarkBad(tagKeys, clock.UtcNow);
        ScheduleReconnect();
        SetState(ChannelState.Disconnected, exception.Message);
    }

    private void ScheduleReconnect()
    {
        nextConnectAttempt = clock.UtcNow + reconnectDelay;
        reconnectDelay = reconnectDelay * 2 > MaxReconnectDelay
            ? MaxReconnectDelay
            : reconnectDelay * 2;
    }

    private void CloseTransport()
    {
        transport?.Dispose();
        transport = null;
        client = null;
    }

    private void SetState(ChannelState state, string? reason)
    {
        if (State == state)
        {
            return;
        }

        State = state;
        StateChanged?.Invoke(this, new ChannelStateChangedEventArgs(state, reason));
    }
}
```

- [ ] **Step 5: Run the tests to verify they pass**

Run: `dotnet test --filter ChannelWorkerTests`
Expected: PASS, 12 tests.

- [ ] **Step 6: Run the whole suite to confirm nothing regressed**

Run: `dotnet test`
Expected: PASS, all tests.

- [ ] **Step 7: Commit**

```bash
git add src/EsModbus.Core/Engine/ChannelState.cs src/EsModbus.Core/Engine/ChannelWorker.cs tests/EsModbus.Core.Tests/Engine/ChannelWorkerTests.cs
git commit -m "feat: add channel worker with retry, back-off and reconnect policy"
```

---

### Task 16: Trend buffer

**Files:**
- Create: `src/EsModbus.Core/Historian/TrendBuffer.cs`
- Test: `tests/EsModbus.Core.Tests/Historian/TrendBufferTests.cs`

The archive is CSV, which supports no fast time-range queries, so charts read this instead. Nothing here survives a restart, by design.

**Interfaces:**
- Consumes: `TagKey` (Task 12), `TagSample` (Task 6).
- Produces:
  - `sealed class TrendBuffer(TimeSpan window, int maxSamplesPerTag)` with `void Add(TagKey key, TagSample sample)`, `IReadOnlyList<TagSample> GetSeries(TagKey key)`, `void Prune(DateTimeOffset utcNow)`, `void Clear()`, `int TagCount { get; }`

Two limits, both enforced: samples older than `window` are dropped, and no tag keeps more than `maxSamplesPerTag`. The second is what stops a 50 ms poll group from consuming a gigabyte over a long shift.

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Historian/TrendBufferTests.cs`:

```csharp
using EsModbus.Core.Engine;
using EsModbus.Core.Historian;
using EsModbus.Core.Values;

namespace EsModbus.Core.Tests.Historian;

public class TrendBufferTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch;
    private static readonly TagKey Key = new("d1", "voltage");

    private static TagSample Sample(double value, DateTimeOffset when) =>
        new(value, null, TagQuality.Good, when);

    [Fact]
    public void SamplesComeBackInInsertionOrder()
    {
        var buffer = new TrendBuffer(TimeSpan.FromMinutes(60), 1000);
        buffer.Add(Key, Sample(1, At));
        buffer.Add(Key, Sample(2, At.AddSeconds(1)));

        Assert.Equal([1, 2], buffer.GetSeries(Key).Select(s => s.Value));
    }

    [Fact]
    public void AnUnknownTagReturnsAnEmptySeries()
    {
        Assert.Empty(new TrendBuffer(TimeSpan.FromMinutes(60), 1000).GetSeries(Key));
    }

    [Fact]
    public void SamplesOlderThanTheWindowAreDroppedOnAdd()
    {
        var buffer = new TrendBuffer(TimeSpan.FromSeconds(10), 1000);
        buffer.Add(Key, Sample(1, At));
        buffer.Add(Key, Sample(2, At.AddSeconds(20)));

        Assert.Equal([2], buffer.GetSeries(Key).Select(s => s.Value));
    }

    [Fact]
    public void TheSampleCapEvictsTheOldestFirst()
    {
        var buffer = new TrendBuffer(TimeSpan.FromHours(1), maxSamplesPerTag: 3);

        for (int i = 0; i < 5; i++)
        {
            buffer.Add(Key, Sample(i, At.AddSeconds(i)));
        }

        Assert.Equal([2, 3, 4], buffer.GetSeries(Key).Select(s => s.Value));
    }

    [Fact]
    public void PruneDropsExpiredSamplesForEveryTag()
    {
        var buffer = new TrendBuffer(TimeSpan.FromSeconds(10), 1000);
        buffer.Add(Key, Sample(1, At));
        buffer.Add(new TagKey("d2", "current"), Sample(2, At));

        buffer.Prune(At.AddSeconds(30));

        Assert.Empty(buffer.GetSeries(Key));
        Assert.Empty(buffer.GetSeries(new TagKey("d2", "current")));
    }

    [Fact]
    public void ClearDropsEverything()
    {
        var buffer = new TrendBuffer(TimeSpan.FromMinutes(60), 1000);
        buffer.Add(Key, Sample(1, At));

        buffer.Clear();

        Assert.Equal(0, buffer.TagCount);
    }

    [Fact]
    public void GetSeriesReturnsASnapshotUnaffectedByLaterAdds()
    {
        var buffer = new TrendBuffer(TimeSpan.FromMinutes(60), 1000);
        buffer.Add(Key, Sample(1, At));

        IReadOnlyList<TagSample> snapshot = buffer.GetSeries(Key);
        buffer.Add(Key, Sample(2, At.AddSeconds(1)));

        Assert.Single(snapshot);
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --filter TrendBufferTests`
Expected: FAIL, `TrendBuffer` does not exist.

- [ ] **Step 3: Write the implementation**

`src/EsModbus.Core/Historian/TrendBuffer.cs`:

```csharp
using EsModbus.Core.Engine;
using EsModbus.Core.Values;

namespace EsModbus.Core.Historian;

/// <summary>
/// In-memory ring of recent samples per tag, the data source for trend charts.
/// Bounded twice: by age and by count, so a fast poll group cannot exhaust memory
/// over a long shift. Nothing here survives a restart.
/// </summary>
public sealed class TrendBuffer(TimeSpan window, int maxSamplesPerTag)
{
    private readonly object gate = new();
    private readonly Dictionary<TagKey, Queue<TagSample>> series = [];

    public int TagCount
    {
        get
        {
            lock (gate)
            {
                return series.Count;
            }
        }
    }

    public void Add(TagKey key, TagSample sample)
    {
        lock (gate)
        {
            if (!series.TryGetValue(key, out Queue<TagSample>? queue))
            {
                queue = new Queue<TagSample>();
                series[key] = queue;
            }

            queue.Enqueue(sample);
            Trim(queue, sample.TimestampUtc);
        }
    }

    public IReadOnlyList<TagSample> GetSeries(TagKey key)
    {
        lock (gate)
        {
            return series.TryGetValue(key, out Queue<TagSample>? queue) ? [.. queue] : [];
        }
    }

    public void Prune(DateTimeOffset utcNow)
    {
        lock (gate)
        {
            foreach (Queue<TagSample> queue in series.Values)
            {
                Trim(queue, utcNow);
            }
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            series.Clear();
        }
    }

    private void Trim(Queue<TagSample> queue, DateTimeOffset utcNow)
    {
        while (queue.Count > 0 && utcNow - queue.Peek().TimestampUtc > window)
        {
            queue.Dequeue();
        }

        while (queue.Count > maxSamplesPerTag)
        {
            queue.Dequeue();
        }
    }
}
```

- [ ] **Step 4: Run the tests to verify they pass**

Run: `dotnet test --filter TrendBufferTests`
Expected: PASS, 7 tests.

- [ ] **Step 5: Commit**

```bash
git add src/EsModbus.Core/Historian/TrendBuffer.cs tests/EsModbus.Core.Tests/Historian/TrendBufferTests.cs
git commit -m "feat: add bounded in-memory trend buffer"
```

---

### Task 17: CSV historian and wide export

**Files:**
- Create: `src/EsModbus.Core/Historian/IHistorian.cs`
- Create: `src/EsModbus.Core/Historian/CsvHistorian.cs`
- Create: `src/EsModbus.Core/Historian/WideCsvExporter.cs`
- Test: `tests/EsModbus.Core.Tests/Historian/CsvHistorianTests.cs`

**Interfaces:**
- Consumes: `TagKey` (Task 12), `TagSample` (Task 6), `IClock` (Task 14), `TagCache` (Task 12).
- Produces:
  - `interface IHistorian : IDisposable { void Record(TagKey key, TagSample sample); void Flush(); }`
  - `sealed class CsvHistorianOptions { double Deadband = 0; TimeSpan HeartbeatInterval = TimeSpan.FromMinutes(5); }`
  - `sealed class CsvHistorian(string logsDirectory, string workspaceName, IClock clock, CsvHistorianOptions options) : IHistorian`
  - `static void WideCsvExporter.Export(string path, TagCache cache, IEnumerable<TagKey> keys, DateTimeOffset utcNow)`

The archive is narrow — `timestamp,device,tag,value,quality` — because narrow form tolerates a tag set that changes between sessions and wide form does not. One file per day, named `<workspace>/<yyyyMMdd>.csv`, header written once on creation.

A sample is written when it differs from the last written value by more than `Deadband`, when its quality changed, or when `HeartbeatInterval` has elapsed since that tag was last written. The heartbeat is what lets a reader tell "still running, nothing changed" from "stopped".

Wide export is on demand only: `timestamp` plus one column per tag, for Excel.

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Historian/CsvHistorianTests.cs`:

```csharp
using EsModbus.Core.Engine;
using EsModbus.Core.Historian;
using EsModbus.Core.Tests.Time;
using EsModbus.Core.Values;

namespace EsModbus.Core.Tests.Historian;

public sealed class CsvHistorianTests : IDisposable
{
    private static readonly DateTimeOffset At =
        new(2026, 8, 4, 12, 0, 0, TimeSpan.Zero);

    private static readonly TagKey Key = new("meter-1", "voltage");

    private readonly string root =
        Path.Combine(Path.GetTempPath(), "esmodbus-tests", Guid.NewGuid().ToString("N"));

    private readonly FakeClock clock = new(At);

    private CsvHistorian Create(CsvHistorianOptions? options = null) =>
        new(root, "site-a", clock, options ?? new CsvHistorianOptions());

    private string[] ReadLines(string day = "20260804") =>
        File.ReadAllLines(Path.Combine(root, "site-a", $"{day}.csv"));

    private static TagSample Good(double value, DateTimeOffset when) =>
        new(value, null, TagQuality.Good, when);

    [Fact]
    public void TheFirstRecordWritesAHeaderAndOneNarrowRow()
    {
        using (CsvHistorian historian = Create())
        {
            historian.Record(Key, Good(230.5, At));
            historian.Flush();
        }

        string[] lines = ReadLines();
        Assert.Equal("timestamp,device,tag,value,quality", lines[0]);
        Assert.Contains("meter-1,voltage,230.5,Good", lines[1]);
    }

    [Fact]
    public void TimestampsAreWrittenAsRoundTrippableUtc()
    {
        using (CsvHistorian historian = Create())
        {
            historian.Record(Key, Good(1, At));
            historian.Flush();
        }

        Assert.StartsWith("2026-08-04T12:00:00", ReadLines()[1]);
    }

    [Fact]
    public void AnUnchangedValueIsNotRewritten()
    {
        using (CsvHistorian historian = Create())
        {
            historian.Record(Key, Good(230.5, At));
            clock.Advance(TimeSpan.FromSeconds(1));
            historian.Record(Key, Good(230.5, clock.UtcNow));
            historian.Flush();
        }

        Assert.Equal(2, ReadLines().Length);
    }

    [Fact]
    public void AChangeSmallerThanTheDeadbandIsSuppressed()
    {
        var options = new CsvHistorianOptions { Deadband = 1.0 };

        using (CsvHistorian historian = Create(options))
        {
            historian.Record(Key, Good(230.0, At));
            clock.Advance(TimeSpan.FromSeconds(1));
            historian.Record(Key, Good(230.5, clock.UtcNow));
            clock.Advance(TimeSpan.FromSeconds(1));
            historian.Record(Key, Good(232.0, clock.UtcNow));
            historian.Flush();
        }

        string[] lines = ReadLines();
        Assert.Equal(3, lines.Length);
        Assert.Contains("232", lines[2]);
    }

    [Fact]
    public void AQualityChangeIsAlwaysWrittenEvenAtTheSameValue()
    {
        using (CsvHistorian historian = Create())
        {
            historian.Record(Key, Good(230.5, At));
            clock.Advance(TimeSpan.FromSeconds(1));
            historian.Record(Key, new TagSample(230.5, null, TagQuality.Bad, clock.UtcNow));
            historian.Flush();
        }

        string[] lines = ReadLines();
        Assert.Equal(3, lines.Length);
        Assert.Contains("Bad", lines[2]);
    }

    [Fact]
    public void TheHeartbeatWritesAnUnchangedValueOnceTheIntervalElapses()
    {
        var options = new CsvHistorianOptions { HeartbeatInterval = TimeSpan.FromMinutes(5) };

        using (CsvHistorian historian = Create(options))
        {
            historian.Record(Key, Good(230.5, At));
            clock.Advance(TimeSpan.FromMinutes(4));
            historian.Record(Key, Good(230.5, clock.UtcNow));
            clock.Advance(TimeSpan.FromMinutes(2));
            historian.Record(Key, Good(230.5, clock.UtcNow));
            historian.Flush();
        }

        Assert.Equal(3, ReadLines().Length);
    }

    [Fact]
    public void CrossingMidnightStartsANewDailyFile()
    {
        using (CsvHistorian historian = Create())
        {
            historian.Record(Key, Good(1, At));
            clock.Advance(TimeSpan.FromHours(13));
            historian.Record(Key, Good(2, clock.UtcNow));
            historian.Flush();
        }

        Assert.Equal(2, ReadLines("20260804").Length);
        Assert.Equal(2, ReadLines("20260805").Length);
    }

    [Fact]
    public void StringValuesAreQuotedAndEmbeddedQuotesDoubled()
    {
        using (CsvHistorian historian = Create())
        {
            historian.Record(
                new TagKey("meter-1", "model"),
                new TagSample(double.NaN, "AC\"ME", TagQuality.Good, At));
            historian.Flush();
        }

        Assert.Contains("\"AC\"\"ME\"", ReadLines()[1]);
    }

    [Fact]
    public void WideExportWritesOneColumnPerTag()
    {
        var cache = new TagCache();
        cache.Update(new TagKey("meter-1", "voltage"), Good(230.5, At));
        cache.Update(new TagKey("meter-1", "current"), Good(4.2, At));
        string path = Path.Combine(root, "export.csv");

        WideCsvExporter.Export(
            path,
            cache,
            [new TagKey("meter-1", "voltage"), new TagKey("meter-1", "current")],
            At);

        string[] lines = File.ReadAllLines(path);
        Assert.Equal("timestamp,meter-1/voltage,meter-1/current", lines[0]);
        Assert.Contains("230.5,4.2", lines[1]);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --filter CsvHistorianTests`
Expected: FAIL, `CsvHistorian` does not exist.

- [ ] **Step 3: Write the interface**

`src/EsModbus.Core/Historian/IHistorian.cs`:

```csharp
using EsModbus.Core.Engine;
using EsModbus.Core.Values;

namespace EsModbus.Core.Historian;

/// <summary>
/// The archive seam. Phase 1 ships a CSV implementation; substituting SQLite
/// later requires no change above this interface.
/// </summary>
public interface IHistorian : IDisposable
{
    void Record(TagKey key, TagSample sample);

    void Flush();
}
```

- [ ] **Step 4: Write the CSV historian**

`src/EsModbus.Core/Historian/CsvHistorian.cs`:

```csharp
using System.Globalization;
using EsModbus.Core.Engine;
using EsModbus.Core.Time;
using EsModbus.Core.Values;

namespace EsModbus.Core.Historian;

public sealed class CsvHistorianOptions
{
    /// <summary>A change no larger than this is not written. Zero writes every change.</summary>
    public double Deadband { get; set; }

    /// <summary>
    /// An unchanged tag is written this often anyway, so a reader can tell
    /// "still running, nothing changed" from "stopped".
    /// </summary>
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>
/// Appends to one narrow CSV per day. Narrow form tolerates a tag set that
/// changes between sessions; wide form does not.
/// </summary>
public sealed class CsvHistorian(
    string logsDirectory,
    string workspaceName,
    IClock clock,
    CsvHistorianOptions options) : IHistorian
{
    private const string Header = "timestamp,device,tag,value,quality";

    private readonly record struct LastWrite(double Value, TagQuality Quality, DateTimeOffset When);

    private readonly object gate = new();
    private readonly Dictionary<TagKey, LastWrite> lastWrites = [];

    private StreamWriter? writer;
    private string? openDay;

    public void Record(TagKey key, TagSample sample)
    {
        lock (gate)
        {
            if (!ShouldWrite(key, sample))
            {
                return;
            }

            StreamWriter target = WriterFor(clock.UtcNow);
            target.Write(sample.TimestampUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            target.Write(',');
            target.Write(Escape(key.DeviceInstanceId));
            target.Write(',');
            target.Write(Escape(key.TagName));
            target.Write(',');
            target.Write(sample.Text is null
                ? sample.Value.ToString("R", CultureInfo.InvariantCulture)
                : Escape(sample.Text));
            target.Write(',');
            target.Write(sample.Quality);
            target.Write('\n');

            lastWrites[key] = new LastWrite(sample.Value, sample.Quality, clock.UtcNow);
        }
    }

    public void Flush()
    {
        lock (gate)
        {
            writer?.Flush();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            writer?.Flush();
            writer?.Dispose();
            writer = null;
            openDay = null;
        }
    }

    private bool ShouldWrite(TagKey key, TagSample sample)
    {
        if (!lastWrites.TryGetValue(key, out LastWrite previous))
        {
            return true;
        }

        if (previous.Quality != sample.Quality)
        {
            return true;
        }

        if (clock.UtcNow - previous.When >= options.HeartbeatInterval)
        {
            return true;
        }

        if (sample.Text is not null)
        {
            return true;
        }

        double change = Math.Abs(sample.Value - previous.Value);
        return double.IsNaN(change) || change > options.Deadband;
    }

    private StreamWriter WriterFor(DateTimeOffset utcNow)
    {
        string day = utcNow.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

        if (writer is not null && openDay == day)
        {
            return writer;
        }

        writer?.Flush();
        writer?.Dispose();

        string directory = Path.Combine(logsDirectory, workspaceName);
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, day + ".csv");
        bool isNew = !File.Exists(path);

        writer = new StreamWriter(path, append: true);
        openDay = day;

        if (isNew)
        {
            writer.Write(Header);
            writer.Write('\n');
        }

        return writer;
    }

    internal static string Escape(string value)
    {
        if (!value.Contains(',') && !value.Contains('"') && !value.Contains('\n'))
        {
            return value;
        }

        return '"' + value.Replace("\"", "\"\"") + '"';
    }
}
```

- [ ] **Step 5: Write the wide exporter**

`src/EsModbus.Core/Historian/WideCsvExporter.cs`:

```csharp
using System.Globalization;
using System.Text;
using EsModbus.Core.Engine;
using EsModbus.Core.Values;

namespace EsModbus.Core.Historian;

/// <summary>
/// One row: the current value of every requested tag, one column each. For Excel,
/// on demand only — the archive stays narrow.
/// </summary>
public static class WideCsvExporter
{
    public static void Export(
        string path,
        TagCache cache,
        IEnumerable<TagKey> keys,
        DateTimeOffset utcNow)
    {
        TagKey[] ordered = [.. keys];
        StringBuilder builder = new();

        builder.Append("timestamp");

        foreach (TagKey key in ordered)
        {
            builder.Append(',').Append(CsvHistorian.Escape(key.ToString()));
        }

        builder.Append('\n');
        builder.Append(utcNow.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));

        foreach (TagKey key in ordered)
        {
            builder.Append(',');

            if (!cache.TryGet(key, out TagSample sample))
            {
                continue;
            }

            builder.Append(sample.Text is null
                ? sample.Value.ToString("R", CultureInfo.InvariantCulture)
                : CsvHistorian.Escape(sample.Text));
        }

        builder.Append('\n');

        string? directory = Path.GetDirectoryName(path);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, builder.ToString());
    }
}
```

- [ ] **Step 6: Expose the escape helper to the exporter**

`CsvHistorian.Escape` is `internal`, and `WideCsvExporter` is in the same assembly, so no change is needed. Confirm the test project can still build: it does not call `Escape` directly.

- [ ] **Step 7: Run the tests to verify they pass**

Run: `dotnet test --filter CsvHistorianTests`
Expected: PASS, 9 tests.

- [ ] **Step 8: Commit**

```bash
git add src/EsModbus.Core/Historian tests/EsModbus.Core.Tests/Historian/CsvHistorianTests.cs
git commit -m "feat: add narrow CSV historian with deadband, heartbeat and wide export"
```

---

### Task 18: Engine host

**Files:**
- Create: `src/EsModbus.Core/Engine/EngineHost.cs`
- Test: `tests/EsModbus.Core.Tests/Engine/EngineHostTests.cs`

One object the UI talks to. It owns every `ChannelWorker` for a workspace, wires the cache to the historian and trend buffer, and coalesces change notifications at 10 Hz so a fast bus cannot saturate the WPF render thread.

**Interfaces:**
- Consumes: everything from Tasks 4–17.
- Produces:
  - `sealed class EngineHostOptions { TimeSpan UiFlushInterval = TimeSpan.FromMilliseconds(100); TimeSpan TrendWindow = TimeSpan.FromMinutes(60); int MaxTrendSamplesPerTag = 5000; TimeSpan StaleAfter = TimeSpan.FromSeconds(30); }`
  - `sealed class EngineHost : IDisposable` — constructor `(Workspace workspace, IReadOnlyDictionary<string, DeviceProfile> profiles, IHistorian historian, IClock clock, EngineHostOptions options, Func<ChannelConfig, ISerialTransport>? transportFactory = null)`
  - `TagCache Cache { get; }`, `TrendBuffer Trend { get; }`
  - `IReadOnlyList<ChannelHandle> Channels { get; }` where `sealed record ChannelHandle(string Id, ChannelWorker Worker, ChannelStats Stats)`
  - `void Start()`, `void Stop()`
  - `event EventHandler<TagChangedEventArgs>? TagsChanged` — raised at most once per `UiFlushInterval`
  - `void PumpNotifications()` — flushes any pending coalesced batch; called by the UI timer and directly by tests

`transportFactory` defaults to constructing a `SerialPortTransport` from the channel's `SerialSettings`; tests inject fakes.

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Engine/EngineHostTests.cs`:

```csharp
using EsModbus.Core.Engine;
using EsModbus.Core.Historian;
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Tests.Time;
using EsModbus.Core.Tests.Transport;
using EsModbus.Core.Transport;
using EsModbus.Core.Values;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Tests.Engine;

public class EngineHostTests
{
    private static readonly TagKey Key = new("meter-1", "voltage");

    private sealed class RecordingHistorian : IHistorian
    {
        public List<(TagKey Key, TagSample Sample)> Records { get; } = [];

        public void Record(TagKey key, TagSample sample) => Records.Add((key, sample));

        public void Flush()
        {
        }

        public void Dispose()
        {
        }
    }

    private static DeviceProfile Profile() => new()
    {
        Id = "p",
        Name = "P",
        PollGroups = [new PollGroupDefinition { Name = "default", IntervalMs = 1000 }],
        Tags = [new TagDefinition { Name = "voltage", Address = 0, DataType = ModbusDataType.UInt16 }],
    };

    private static Workspace Workspace(int channels = 1) => new()
    {
        Name = "site-a",
        Channels =
        [
            .. Enumerable.Range(1, channels).Select(i => new ChannelConfig
            {
                Id = $"bus-{i}",
                Serial = new SerialSettings { PortName = $"COM{i}" },
                Devices =
                [
                    new DeviceInstance
                    {
                        Id = i == 1 ? "meter-1" : $"meter-{i}",
                        DisplayName = $"Meter {i}",
                        ProfileId = "p",
                        SlaveId = (byte)i,
                    },
                ],
            }),
        ],
    };

    [Fact]
    public void OneChannelHandleIsCreatedPerConfiguredChannel()
    {
        using EngineHost host = CreateHost(Workspace(channels: 3), out _, out _);

        Assert.Equal(["bus-1", "bus-2", "bus-3"], host.Channels.Select(c => c.Id));
    }

    [Fact]
    public void EachChannelGetsItsOwnStatsObject()
    {
        using EngineHost host = CreateHost(Workspace(channels: 2), out _, out _);

        Assert.NotSame(host.Channels[0].Stats, host.Channels[1].Stats);
    }

    [Fact]
    public void ACacheUpdateReachesTheHistorianAndTheTrendBuffer()
    {
        using EngineHost host = CreateHost(Workspace(), out RecordingHistorian historian, out _);

        host.Cache.Update(Key, new TagSample(230.5, null, TagQuality.Good, DateTimeOffset.UnixEpoch));

        Assert.Single(historian.Records);
        Assert.Single(host.Trend.GetSeries(Key));
    }

    [Fact]
    public void TagsChangedIsCoalescedAndOnlyFiresWhenPumped()
    {
        using EngineHost host = CreateHost(Workspace(), out _, out FakeClock clock);
        int raised = 0;
        int reported = 0;
        host.TagsChanged += (_, e) =>
        {
            raised++;
            reported += e.Keys.Count;
        };

        host.Cache.Update(Key, new TagSample(1, null, TagQuality.Good, clock.UtcNow));
        host.Cache.Update(Key, new TagSample(2, null, TagQuality.Good, clock.UtcNow));

        Assert.Equal(0, raised);

        clock.Advance(TimeSpan.FromMilliseconds(100));
        host.PumpNotifications();

        Assert.Equal(1, raised);
        Assert.Equal(1, reported); // the same key twice collapses to one entry
    }

    [Fact]
    public void PumpingBeforeTheFlushIntervalDoesNotFire()
    {
        using EngineHost host = CreateHost(Workspace(), out _, out FakeClock clock);
        int raised = 0;
        host.TagsChanged += (_, _) => raised++;

        host.Cache.Update(Key, new TagSample(1, null, TagQuality.Good, clock.UtcNow));
        clock.Advance(TimeSpan.FromMilliseconds(10));
        host.PumpNotifications();

        Assert.Equal(0, raised);
    }

    [Fact]
    public void PumpingWithNothingPendingDoesNotFire()
    {
        using EngineHost host = CreateHost(Workspace(), out _, out FakeClock clock);
        int raised = 0;
        host.TagsChanged += (_, _) => raised++;

        clock.Advance(TimeSpan.FromSeconds(1));
        host.PumpNotifications();

        Assert.Equal(0, raised);
    }

    [Fact]
    public void PumpMarksTagsStaleOnceTheyPassTheStaleAge()
    {
        using EngineHost host = CreateHost(Workspace(), out _, out FakeClock clock);
        host.Cache.Update(Key, new TagSample(1, null, TagQuality.Good, clock.UtcNow));

        clock.Advance(TimeSpan.FromSeconds(31));
        host.PumpNotifications();

        Assert.True(host.Cache.TryGet(Key, out TagSample sample));
        Assert.Equal(TagQuality.Stale, sample.Quality);
    }

    private static EngineHost CreateHost(
        Workspace workspace,
        out RecordingHistorian historian,
        out FakeClock clock)
    {
        historian = new RecordingHistorian();
        clock = new FakeClock(DateTimeOffset.UnixEpoch);

        return new EngineHost(
            workspace,
            new Dictionary<string, DeviceProfile> { ["p"] = Profile() },
            historian,
            clock,
            new EngineHostOptions(),
            _ => new FakeSerialTransport());
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --filter EngineHostTests`
Expected: FAIL, `EngineHost` does not exist.

- [ ] **Step 3: Write the implementation**

`src/EsModbus.Core/Engine/EngineHost.cs`:

```csharp
using EsModbus.Core.Diagnostics;
using EsModbus.Core.Historian;
using EsModbus.Core.Profiles;
using EsModbus.Core.Time;
using EsModbus.Core.Transport;
using EsModbus.Core.Values;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Engine;

public sealed class EngineHostOptions
{
    /// <summary>
    /// Change notifications are batched to this rate. Two hundred tags at 115200
    /// baud would otherwise saturate the WPF render thread.
    /// </summary>
    public TimeSpan UiFlushInterval { get; set; } = TimeSpan.FromMilliseconds(100);

    public TimeSpan TrendWindow { get; set; } = TimeSpan.FromMinutes(60);

    public int MaxTrendSamplesPerTag { get; set; } = 5000;

    /// <summary>A Good sample older than this is downgraded to Stale.</summary>
    public TimeSpan StaleAfter { get; set; } = TimeSpan.FromSeconds(30);
}

public sealed record ChannelHandle(string Id, ChannelWorker Worker, ChannelStats Stats);

/// <summary>
/// Everything the UI talks to: one worker per channel, the shared tag cache, the
/// historian and the trend buffer, plus coalesced change notification.
/// </summary>
public sealed class EngineHost : IDisposable
{
    private readonly IHistorian historian;
    private readonly IClock clock;
    private readonly EngineHostOptions options;
    private readonly List<ChannelHandle> channels = [];
    private readonly object gate = new();
    private readonly HashSet<TagKey> pending = [];

    private DateTimeOffset lastFlush;

    public EngineHost(
        Workspace workspace,
        IReadOnlyDictionary<string, DeviceProfile> profiles,
        IHistorian historian,
        IClock clock,
        EngineHostOptions options,
        Func<ChannelConfig, ISerialTransport>? transportFactory = null)
    {
        this.historian = historian;
        this.clock = clock;
        this.options = options;

        Cache = new TagCache();
        Trend = new TrendBuffer(options.TrendWindow, options.MaxTrendSamplesPerTag);
        lastFlush = clock.UtcNow;

        Cache.Changed += OnCacheChanged;

        Func<ChannelConfig, ISerialTransport> factory =
            transportFactory ?? (config => new SerialPortTransport(config.Serial));

        foreach (ChannelConfig config in workspace.Channels.Where(c => c.Enabled))
        {
            var stats = new ChannelStats();
            var worker = new ChannelWorker(
                config, profiles, () => factory(config), Cache, stats, clock);

            channels.Add(new ChannelHandle(config.Id, worker, stats));
        }
    }

    public TagCache Cache { get; }

    public TrendBuffer Trend { get; }

    public IReadOnlyList<ChannelHandle> Channels => channels;

    public event EventHandler<TagChangedEventArgs>? TagsChanged;

    public void Start()
    {
        foreach (ChannelHandle handle in channels)
        {
            handle.Worker.Start();
        }
    }

    public void Stop()
    {
        foreach (ChannelHandle handle in channels)
        {
            handle.Worker.Stop();
        }

        historian.Flush();
    }

    /// <summary>
    /// Flushes any pending coalesced batch and ages out stale tags. The UI timer
    /// calls this; tests call it directly.
    /// </summary>
    public void PumpNotifications()
    {
        DateTimeOffset now = clock.UtcNow;
        Cache.MarkStaleOlderThan(options.StaleAfter, now);

        TagKey[] batch;

        lock (gate)
        {
            if (pending.Count == 0 || now - lastFlush < options.UiFlushInterval)
            {
                return;
            }

            batch = [.. pending];
            pending.Clear();
            lastFlush = now;
        }

        TagsChanged?.Invoke(this, new TagChangedEventArgs(batch));
    }

    public void Dispose()
    {
        Cache.Changed -= OnCacheChanged;
        Stop();

        foreach (ChannelHandle handle in channels)
        {
            handle.Worker.Dispose();
        }

        historian.Dispose();
    }

    private void OnCacheChanged(object? sender, TagChangedEventArgs e)
    {
        foreach (TagKey key in e.Keys)
        {
            if (Cache.TryGet(key, out TagSample sample))
            {
                historian.Record(key, sample);
                Trend.Add(key, sample);
            }
        }

        lock (gate)
        {
            foreach (TagKey key in e.Keys)
            {
                pending.Add(key);
            }
        }
    }
}
```

- [ ] **Step 4: Run the tests to verify they pass**

Run: `dotnet test --filter EngineHostTests`
Expected: PASS, 7 tests.

- [ ] **Step 5: Run the whole suite**

Run: `dotnet test`
Expected: PASS, all tests. The Core is now feature-complete for Phase 1.

- [ ] **Step 6: Commit**

```bash
git add src/EsModbus.Core/Engine/EngineHost.cs tests/EsModbus.Core.Tests/Engine/EngineHostTests.cs
git commit -m "feat: add engine host wiring workers, cache, historian and trend buffer"
```

---

## WPF tasks

Views are verified by running the application, not by an automated UI test. Each remaining task therefore ends with a concrete manual checklist rather than an assertion. Logic that can be tested stays in `EsModbus.Core` and is covered by the tasks above; view models stay thin enough that this is honest rather than an excuse.

---

### Task 19: Application settings and WPF bootstrap

**Files:**
- Create: `src/EsModbus.Core/Storage/AppSettings.cs`
- Create: `src/EsModbus.App/AppServices.cs`
- Modify: `src/EsModbus.App/App.xaml`, `src/EsModbus.App/App.xaml.cs`
- Test: `tests/EsModbus.Core.Tests/Storage/AppSettingsStoreTests.cs`

**Interfaces:**
- Consumes: `JsonStore`, `StorageLocations` (Task 8), `EngineHostOptions` (Task 18), `CsvHistorianOptions` (Task 17).
- Produces:
  - `sealed class AppSettings` — `int SchemaVersion = 1`, `string? LastWorkspaceName`, `bool StartWithWindows`, `bool ConnectOnStartup = true`, `int TrendWindowMinutes = 60`, `int StaleAfterSeconds = 30`, `double HistorianDeadband = 0`, `int HeartbeatMinutes = 5`
  - `sealed class AppSettingsStore(string root)` — `AppSettings Load()`, `void Save(AppSettings settings)`. `Load` returns defaults when the file is missing or corrupt, because a bad settings file must never prevent startup.
  - `sealed class AppServices` in the App project — the composition root, holding `string Root`, `AppSettingsStore Settings`, `ProfileStore Profiles`, `WorkspaceStore Workspaces`, and `EngineHost? Engine`, plus `void OpenWorkspace(string name)` and `void CloseWorkspace()`

- [ ] **Step 1: Write the failing test**

`tests/EsModbus.Core.Tests/Storage/AppSettingsStoreTests.cs`:

```csharp
using EsModbus.Core.Storage;

namespace EsModbus.Core.Tests.Storage;

public sealed class AppSettingsStoreTests : IDisposable
{
    private readonly string root =
        Path.Combine(Path.GetTempPath(), "esmodbus-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void LoadReturnsDefaultsWhenNoFileExists()
    {
        AppSettings settings = new AppSettingsStore(root).Load();

        Assert.Equal(1, settings.SchemaVersion);
        Assert.Null(settings.LastWorkspaceName);
        Assert.False(settings.StartWithWindows);
        Assert.True(settings.ConnectOnStartup);
        Assert.Equal(60, settings.TrendWindowMinutes);
    }

    [Fact]
    public void SaveThenLoadRoundTrips()
    {
        var store = new AppSettingsStore(root);

        store.Save(new AppSettings
        {
            LastWorkspaceName = "site-a",
            StartWithWindows = true,
            TrendWindowMinutes = 15,
            HistorianDeadband = 0.5,
        });

        AppSettings loaded = store.Load();
        Assert.Equal("site-a", loaded.LastWorkspaceName);
        Assert.True(loaded.StartWithWindows);
        Assert.Equal(15, loaded.TrendWindowMinutes);
        Assert.Equal(0.5, loaded.HistorianDeadband);
    }

    [Fact]
    public void LoadReturnsDefaultsWhenTheFileIsCorruptBecauseStartupMustNotFail()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "settings.json"), "{ not json");

        Assert.Null(new AppSettingsStore(root).Load().LastWorkspaceName);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
```

- [ ] **Step 2: Run the test to verify it fails**

Run: `dotnet test --filter AppSettingsStoreTests`
Expected: FAIL, `AppSettings` does not exist.

- [ ] **Step 3: Write the settings model and store**

`src/EsModbus.Core/Storage/AppSettings.cs`:

```csharp
namespace EsModbus.Core.Storage;

public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;

    public string? LastWorkspaceName { get; set; }

    public bool StartWithWindows { get; set; }

    public bool ConnectOnStartup { get; set; } = true;

    public int TrendWindowMinutes { get; set; } = 60;

    public int StaleAfterSeconds { get; set; } = 30;

    public double HistorianDeadband { get; set; }

    public int HeartbeatMinutes { get; set; } = 5;
}

public sealed class AppSettingsStore(string root)
{
    private string Path => System.IO.Path.Combine(root, "settings.json");

    /// <summary>A corrupt settings file must never prevent the application from starting.</summary>
    public AppSettings Load()
    {
        if (!File.Exists(Path))
        {
            return new AppSettings();
        }

        try
        {
            return JsonStore.Read<AppSettings>(Path);
        }
        catch (StoreLoadException)
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings) => JsonStore.Write(Path, settings);
}
```

- [ ] **Step 4: Run the test to verify it passes**

Run: `dotnet test --filter AppSettingsStoreTests`
Expected: PASS, 3 tests.

- [ ] **Step 5: Add the App project's packages**

```bash
dotnet add src/EsModbus.App package CommunityToolkit.Mvvm
dotnet add src/EsModbus.App package ScottPlot.WPF
```

- [ ] **Step 6: Write the composition root**

`src/EsModbus.App/AppServices.cs`:

```csharp
using EsModbus.Core.Engine;
using EsModbus.Core.Historian;
using EsModbus.Core.Profiles;
using EsModbus.Core.Storage;
using EsModbus.Core.Time;
using EsModbus.Core.Workspaces;

namespace EsModbus.App;

/// <summary>Single composition root. Everything the views need hangs off this.</summary>
public sealed class AppServices : IDisposable
{
    public AppServices(string? root = null)
    {
        Root = root ?? StorageLocations.DefaultRoot;
        Settings = new AppSettingsStore(Root);
        Profiles = new ProfileStore(StorageLocations.ProfilesDirectory(Root));
        Workspaces = new WorkspaceStore(StorageLocations.WorkspacesDirectory(Root));
        Clock = new SystemClock();
    }

    public string Root { get; }

    public IClock Clock { get; }

    public AppSettingsStore Settings { get; }

    public ProfileStore Profiles { get; }

    public WorkspaceStore Workspaces { get; }

    public Workspace? CurrentWorkspace { get; private set; }

    public EngineHost? Engine { get; private set; }

    public event EventHandler? WorkspaceChanged;

    public void OpenWorkspace(string name)
    {
        CloseWorkspace();

        AppSettings settings = Settings.Load();
        Workspace workspace = Workspaces.Load(name);

        Dictionary<string, DeviceProfile> profiles =
            Profiles.LoadAll().ToDictionary(profile => profile.Id);

        var historian = new CsvHistorian(
            StorageLocations.LogsDirectory(Root),
            workspace.Name,
            Clock,
            new CsvHistorianOptions
            {
                Deadband = settings.HistorianDeadband,
                HeartbeatInterval = TimeSpan.FromMinutes(settings.HeartbeatMinutes),
            });

        CurrentWorkspace = workspace;
        Engine = new EngineHost(
            workspace,
            profiles,
            historian,
            Clock,
            new EngineHostOptions
            {
                TrendWindow = TimeSpan.FromMinutes(settings.TrendWindowMinutes),
                StaleAfter = TimeSpan.FromSeconds(settings.StaleAfterSeconds),
            });

        settings.LastWorkspaceName = name;
        Settings.Save(settings);

        WorkspaceChanged?.Invoke(this, EventArgs.Empty);
    }

    public void CloseWorkspace()
    {
        Engine?.Dispose();
        Engine = null;
        CurrentWorkspace = null;
        WorkspaceChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() => CloseWorkspace();
}
```

- [ ] **Step 7: Wire it into the application lifetime**

`src/EsModbus.App/App.xaml.cs`:

```csharp
using System.Windows;

namespace EsModbus.App;

public partial class App : Application
{
    public static AppServices Services { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Services = new AppServices();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Services.Dispose();
        base.OnExit(e);
    }
}
```

- [ ] **Step 8: Build and run**

Run: `dotnet build`
Expected: build succeeds.

Run: `dotnet run --project src/EsModbus.App`
Expected: the default WPF window opens and closes cleanly. Confirm `%AppData%\EsModbus\settings.json` does **not** yet exist, since nothing has saved settings.

- [ ] **Step 9: Commit**

```bash
git add src/EsModbus.Core/Storage/AppSettings.cs src/EsModbus.App tests/EsModbus.Core.Tests/Storage/AppSettingsStoreTests.cs
git commit -m "feat: add application settings and WPF composition root"
```

---

### Task 20: Main window, workspace tree and live values grid

**Files:**
- Create: `src/EsModbus.App/ViewModels/ObservableTag.cs`
- Create: `src/EsModbus.App/ViewModels/MainViewModel.cs`
- Create: `src/EsModbus.App/Converters/QualityBrushConverter.cs`
- Modify: `src/EsModbus.App/MainWindow.xaml`, `src/EsModbus.App/MainWindow.xaml.cs`

This is the task that makes the application do its job: pick a workspace, see values move.

**Interfaces:**
- Consumes: `AppServices` (Task 19), `EngineHost`, `TagKey`, `TagCache` (Tasks 12, 18).
- Produces:
  - `sealed partial class ObservableTag : ObservableObject` — `TagKey Key`, `string DeviceName`, `string TagName`, `string Unit`, observable `string DisplayValue`, `TagQuality Quality`, `DateTimeOffset TimestampUtc`; `void Refresh(TagSample sample)`
  - `sealed partial class MainViewModel : ObservableObject` — `ObservableCollection<string> WorkspaceNames`, `string? SelectedWorkspaceName`, `ObservableCollection<ChannelNode> Channels`, `ObservableCollection<ObservableTag> Tags`, commands `OpenWorkspaceCommand`, `StartCommand`, `StopCommand`, `ExportWideCsvCommand`
  - `sealed class ChannelNode` — `string Id`, `ChannelState State`, `ObservableCollection<DeviceNode> Devices`; `sealed class DeviceNode` — `string Id`, `string DisplayName`, `byte SlaveId`

A `DispatcherTimer` at 100 ms calls `EngineHost.PumpNotifications()`; the `TagsChanged` handler updates only the rows named in the batch. Nothing rebuilds the whole grid on every poll.

- [ ] **Step 1: Write the tag row view model**

`src/EsModbus.App/ViewModels/ObservableTag.cs`:

```csharp
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using EsModbus.Core.Engine;
using EsModbus.Core.Values;

namespace EsModbus.App.ViewModels;

public sealed partial class ObservableTag(
    TagKey key,
    string deviceName,
    string tagName,
    string unit) : ObservableObject
{
    [ObservableProperty]
    private string displayValue = "—";

    [ObservableProperty]
    private TagQuality quality = TagQuality.Bad;

    [ObservableProperty]
    private DateTimeOffset timestampUtc;

    public TagKey Key { get; } = key;

    public string DeviceName { get; } = deviceName;

    public string TagName { get; } = tagName;

    public string Unit { get; } = unit;

    public void Refresh(TagSample sample)
    {
        DisplayValue = sample.Text
            ?? (double.IsNaN(sample.Value)
                ? "—"
                : sample.Value.ToString("0.###", CultureInfo.CurrentCulture));

        Quality = sample.Quality;
        TimestampUtc = sample.TimestampUtc;
    }
}
```

- [ ] **Step 2: Write the main view model**

`src/EsModbus.App/ViewModels/MainViewModel.cs`:

```csharp
using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EsModbus.Core.Engine;
using EsModbus.Core.Historian;
using EsModbus.Core.Profiles;
using EsModbus.Core.Values;
using EsModbus.Core.Workspaces;

namespace EsModbus.App.ViewModels;

public sealed class DeviceNode(string id, string displayName, byte slaveId)
{
    public string Id { get; } = id;

    public string DisplayName { get; } = displayName;

    public byte SlaveId { get; } = slaveId;
}

public sealed partial class ChannelNode(string id) : ObservableObject
{
    [ObservableProperty]
    private ChannelState state = ChannelState.Stopped;

    public string Id { get; } = id;

    public ObservableCollection<DeviceNode> Devices { get; } = [];
}

public sealed partial class MainViewModel : ObservableObject
{
    private readonly AppServices services;
    private readonly Dictionary<TagKey, ObservableTag> rows = [];
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };

    /// <summary>
    /// Captured on the UI thread at construction. Resolving Dispatcher.CurrentDispatcher
    /// inside a worker-thread callback would return that worker's dispatcher, so the
    /// marshal would silently do nothing and the UI update would throw.
    /// </summary>
    private readonly Dispatcher uiDispatcher = Dispatcher.CurrentDispatcher;

    [ObservableProperty]
    private string? selectedWorkspaceName;

    [ObservableProperty]
    private bool isRunning;

    public MainViewModel(AppServices services)
    {
        this.services = services;

        foreach (string name in services.Workspaces.ListNames())
        {
            WorkspaceNames.Add(name);
        }

        SelectedWorkspaceName = services.Settings.Load().LastWorkspaceName;

        timer.Tick += (_, _) => services.Engine?.PumpNotifications();
    }

    public ObservableCollection<string> WorkspaceNames { get; } = [];

    public ObservableCollection<ChannelNode> Channels { get; } = [];

    public ObservableCollection<ObservableTag> Tags { get; } = [];

    [RelayCommand]
    public void OpenWorkspace()
    {
        if (SelectedWorkspaceName is null)
        {
            return;
        }

        Stop();
        services.OpenWorkspace(SelectedWorkspaceName);
        BuildTree();
        BuildRows();

        services.Engine!.TagsChanged += OnTagsChanged;

        foreach (ChannelHandle handle in services.Engine.Channels)
        {
            ChannelNode node = Channels.First(c => c.Id == handle.Id);

            // BeginInvoke, not Invoke: Invoke would block the polling thread until
            // the UI thread drains its queue.
            handle.Worker.StateChanged += (_, e) =>
                uiDispatcher.BeginInvoke(() => node.State = e.State);
        }
    }

    [RelayCommand]
    public void Start()
    {
        if (services.Engine is null)
        {
            return;
        }

        services.Engine.Start();
        timer.Start();
        IsRunning = true;
    }

    [RelayCommand]
    public void Stop()
    {
        timer.Stop();
        services.Engine?.Stop();
        IsRunning = false;
    }

    [RelayCommand]
    public void ExportWideCsv()
    {
        if (services.Engine is null || services.CurrentWorkspace is null)
        {
            return;
        }

        string path = Path.Combine(
            services.Root,
            "exports",
            $"{services.CurrentWorkspace.Name}-{DateTime.Now:yyyyMMdd-HHmmss}.csv");

        WideCsvExporter.Export(
            path, services.Engine.Cache, rows.Keys, services.Clock.UtcNow);
    }

    private void BuildTree()
    {
        Channels.Clear();

        foreach (ChannelConfig config in services.CurrentWorkspace!.Channels)
        {
            var node = new ChannelNode(config.Id);

            foreach (DeviceInstance device in config.Devices)
            {
                node.Devices.Add(new DeviceNode(device.Id, device.DisplayName, device.SlaveId));
            }

            Channels.Add(node);
        }
    }

    private void BuildRows()
    {
        Tags.Clear();
        rows.Clear();

        Dictionary<string, DeviceProfile> profiles =
            services.Profiles.LoadAll().ToDictionary(profile => profile.Id);

        foreach (ChannelConfig config in services.CurrentWorkspace!.Channels)
        {
            foreach (DeviceInstance device in config.Devices.Where(d => d.Enabled))
            {
                if (!profiles.TryGetValue(device.ProfileId, out DeviceProfile? profile))
                {
                    continue;
                }

                foreach (TagDefinition tag in profile.Tags)
                {
                    var key = new TagKey(device.Id, tag.Name);
                    var row = new ObservableTag(key, device.DisplayName, tag.Name, tag.Unit);
                    rows[key] = row;
                    Tags.Add(row);
                }
            }
        }
    }

    private void OnTagsChanged(object? sender, TagChangedEventArgs e)
    {
        // Only the rows in this batch are touched; the grid is never rebuilt.
        foreach (TagKey key in e.Keys)
        {
            if (rows.TryGetValue(key, out ObservableTag? row)
                && services.Engine!.Cache.TryGet(key, out TagSample sample))
            {
                row.Refresh(sample);
            }
        }
    }
}
```

- [ ] **Step 3: Write the quality colour converter**

`src/EsModbus.App/Converters/QualityBrushConverter.cs`:

```csharp
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using EsModbus.Core.Values;

namespace EsModbus.App.Converters;

/// <summary>
/// A stale value shown in confident black is worse than a blank one, so quality
/// drives the row colour directly.
/// </summary>
public sealed class QualityBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value switch
        {
            TagQuality.Good => Brushes.Black,
            TagQuality.Stale => Brushes.Gray,
            TagQuality.Uncertain => Brushes.DarkGoldenrod,
            _ => Brushes.Firebrick,
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
```

- [ ] **Step 4: Write the main window**

`src/EsModbus.App/MainWindow.xaml`:

```xml
<Window x:Class="EsModbus.App.MainWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:converters="clr-namespace:EsModbus.App.Converters"
        Title="esmodbus" Height="720" Width="1180">
    <Window.Resources>
        <converters:QualityBrushConverter x:Key="QualityBrush" />
    </Window.Resources>
    <DockPanel>
        <ToolBar DockPanel.Dock="Top">
            <ComboBox Width="180"
                      ItemsSource="{Binding WorkspaceNames}"
                      SelectedItem="{Binding SelectedWorkspaceName}" />
            <Button Content="Open" Command="{Binding OpenWorkspaceCommand}" />
            <Separator />
            <Button Content="Start" Command="{Binding StartCommand}" />
            <Button Content="Stop" Command="{Binding StopCommand}" />
            <Separator />
            <Button Content="Export CSV" Command="{Binding ExportWideCsvCommand}" />
        </ToolBar>

        <Grid>
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width="260" />
                <ColumnDefinition Width="4" />
                <ColumnDefinition Width="*" />
            </Grid.ColumnDefinitions>

            <TreeView Grid.Column="0" ItemsSource="{Binding Channels}">
                <TreeView.ItemTemplate>
                    <HierarchicalDataTemplate ItemsSource="{Binding Devices}">
                        <StackPanel Orientation="Horizontal">
                            <TextBlock Text="{Binding Id}" FontWeight="Bold" />
                            <TextBlock Text="{Binding State}" Margin="8,0,0,0" Foreground="Gray" />
                        </StackPanel>
                        <HierarchicalDataTemplate.ItemTemplate>
                            <DataTemplate>
                                <TextBlock>
                                    <Run Text="{Binding DisplayName, Mode=OneWay}" />
                                    <Run Text="{Binding SlaveId, Mode=OneWay, StringFormat=' (id {0})'}"
                                         Foreground="Gray" />
                                </TextBlock>
                            </DataTemplate>
                        </HierarchicalDataTemplate.ItemTemplate>
                    </HierarchicalDataTemplate>
                </TreeView.ItemTemplate>
            </TreeView>

            <GridSplitter Grid.Column="1" Width="4" HorizontalAlignment="Stretch" />

            <TabControl Grid.Column="2">
                <TabItem Header="Live Values">
                    <DataGrid ItemsSource="{Binding Tags}"
                              AutoGenerateColumns="False"
                              IsReadOnly="True"
                              EnableRowVirtualization="True">
                        <DataGrid.Columns>
                            <DataGridTextColumn Header="Device" Binding="{Binding DeviceName}" Width="140" />
                            <DataGridTextColumn Header="Tag" Binding="{Binding TagName}" Width="200" />
                            <DataGridTextColumn Header="Value" Binding="{Binding DisplayValue}" Width="120">
                                <DataGridTextColumn.ElementStyle>
                                    <Style TargetType="TextBlock">
                                        <Setter Property="Foreground"
                                                Value="{Binding Quality, Converter={StaticResource QualityBrush}}" />
                                        <Setter Property="HorizontalAlignment" Value="Right" />
                                    </Style>
                                </DataGridTextColumn.ElementStyle>
                            </DataGridTextColumn>
                            <DataGridTextColumn Header="Unit" Binding="{Binding Unit}" Width="70" />
                            <DataGridTextColumn Header="Quality" Binding="{Binding Quality}" Width="80" />
                            <DataGridTextColumn Header="Updated (UTC)"
                                                Binding="{Binding TimestampUtc, StringFormat=HH:mm:ss}"
                                                Width="110" />
                        </DataGrid.Columns>
                    </DataGrid>
                </TabItem>
            </TabControl>
        </Grid>
    </DockPanel>
</Window>
```

`src/EsModbus.App/MainWindow.xaml.cs`:

```csharp
using System.Windows;
using EsModbus.App.ViewModels;

namespace EsModbus.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel(App.Services);
    }
}
```

- [ ] **Step 5: Create a test fixture by hand**

Write `%AppData%\EsModbus\profiles\demo.json`:

```json
{
  "SchemaVersion": 1,
  "Id": "demo",
  "Name": "Demo Device",
  "MaxRegistersPerRequest": 32,
  "PollGroups": [{ "Name": "default", "IntervalMs": 1000 }],
  "Tags": [
    { "Name": "voltage", "Unit": "V", "FunctionCode": "ReadHoldingRegisters",
      "Address": 0, "DataType": "UInt16", "Scale": 0.1, "PollGroup": "default" }
  ]
}
```

Write `%AppData%\EsModbus\workspaces\demo.json`:

```json
{
  "SchemaVersion": 1,
  "Name": "demo",
  "Channels": [
    {
      "Id": "bus-1",
      "Serial": { "PortName": "COM9", "BaudRate": 9600, "Parity": "None",
                  "DataBits": 8, "StopBits": "One" },
      "ResponseTimeoutMs": 1000,
      "RetryCount": 3,
      "Enabled": true,
      "Devices": [
        { "Id": "meter-1", "DisplayName": "Meter 1", "ProfileId": "demo",
          "SlaveId": 1, "Enabled": true, "PollIntervalOverridesMs": {} }
      ]
    }
  ]
}
```

- [ ] **Step 6: Run and verify manually**

Run: `dotnet run --project src/EsModbus.App`

Check each of these:
1. The workspace dropdown lists `demo`.
2. Clicking **Open** populates the tree with `bus-1` and, beneath it, `Meter 1 (id 1)`.
3. The Live Values grid shows one row: `Meter 1 / voltage / — / V / Bad`.
4. Clicking **Start** turns the channel state to `Disconnected` within a few seconds, because COM9 does not exist. The window stays responsive and no exception dialog appears. **This is the single most important check in the task**: a missing port must degrade to state, never to a crash.
5. Clicking **Stop** returns the state to `Stopped`.
6. Closing the window exits the process cleanly, with no lingering `EsModbus.App` in Task Manager.

- [ ] **Step 7: Verify against real or virtual hardware**

If a com0com virtual pair or a real RTU slave is available, point `PortName` at it and confirm the voltage row updates and turns black. Otherwise record in the commit message that this step was deferred.

- [ ] **Step 8: Commit**

```bash
git add src/EsModbus.App
git commit -m "feat: add main window with workspace tree and live values grid"
```

---

### Task 21: Trend, channel health and log views

**Files:**
- Create: `src/EsModbus.Core/Diagnostics/LogSink.cs`
- Create: `src/EsModbus.App/ViewModels/TrendViewModel.cs`
- Create: `src/EsModbus.App/ViewModels/ChannelHealthViewModel.cs`
- Modify: `src/EsModbus.App/ViewModels/MainViewModel.cs`
- Modify: `src/EsModbus.App/MainWindow.xaml`
- Test: `tests/EsModbus.Core.Tests/Diagnostics/LogSinkTests.cs`

**Interfaces:**
- Consumes: `TrendBuffer` (Task 16), `ChannelStats`, `StatsSnapshot` (Task 13), `ChannelHandle` (Task 18), `IClock` (Task 14).
- Produces:
  - `enum LogLevel { Info, Warning, Error }`
  - `readonly record struct LogEntry(DateTimeOffset TimestampUtc, LogLevel Level, string Source, string Message)`
  - `sealed class LogSink(int capacity, IClock clock)` — `void Write(LogLevel level, string source, string message)`, `IReadOnlyList<LogEntry> Snapshot()`, `void Clear()`, `event EventHandler<LogEntry>? Written`
  - `sealed partial class TrendViewModel : ObservableObject` — `ObservableCollection<TagKey> AvailableTags`, `TagKey? SelectedTag`, `void RenderInto(WpfPlot plot)`
  - `sealed partial class ChannelHealthRow : ObservableObject` — `string Channel`, `string Scope`, observable `long Transactions`, `long Successes`, `long Timeouts`, `long CrcErrors`, `long ExceptionResponses`, `long FramingErrors`, `double SuccessRate`
  - `sealed partial class ChannelHealthViewModel : ObservableObject` — `ObservableCollection<ChannelHealthRow> Rows`, `void Refresh(IReadOnlyList<ChannelHandle> channels)`, `RelayCommand ResetCommand`

`LogSink` is a bounded ring so an overnight run cannot exhaust memory. `EngineHost` is not modified; `MainViewModel` subscribes each worker's `StateChanged` and writes to the sink.

- [ ] **Step 1: Write the failing log sink test**

`tests/EsModbus.Core.Tests/Diagnostics/LogSinkTests.cs`:

```csharp
using EsModbus.Core.Diagnostics;
using EsModbus.Core.Tests.Time;

namespace EsModbus.Core.Tests.Diagnostics;

public class LogSinkTests
{
    private static LogSink Create(int capacity = 100) =>
        new(capacity, new FakeClock(DateTimeOffset.UnixEpoch));

    [Fact]
    public void WrittenEntriesComeBackInOrder()
    {
        LogSink sink = Create();
        sink.Write(LogLevel.Info, "bus-1", "Connected.");
        sink.Write(LogLevel.Error, "bus-1", "Port lost.");

        IReadOnlyList<LogEntry> entries = sink.Snapshot();
        Assert.Equal(2, entries.Count);
        Assert.Equal("Connected.", entries[0].Message);
        Assert.Equal(LogLevel.Error, entries[1].Level);
    }

    [Fact]
    public void TheRingDropsTheOldestEntryPastCapacity()
    {
        LogSink sink = Create(capacity: 3);

        for (int i = 0; i < 5; i++)
        {
            sink.Write(LogLevel.Info, "s", i.ToString());
        }

        Assert.Equal(["2", "3", "4"], sink.Snapshot().Select(e => e.Message));
    }

    [Fact]
    public void WritingRaisesTheWrittenEvent()
    {
        LogSink sink = Create();
        LogEntry? seen = null;
        sink.Written += (_, entry) => seen = entry;

        sink.Write(LogLevel.Warning, "bus-2", "Timeout.");

        Assert.Equal("Timeout.", seen!.Value.Message);
        Assert.Equal("bus-2", seen.Value.Source);
    }

    [Fact]
    public void EntriesAreStampedFromTheClock()
    {
        LogSink sink = Create();
        sink.Write(LogLevel.Info, "s", "m");

        Assert.Equal(DateTimeOffset.UnixEpoch, sink.Snapshot()[0].TimestampUtc);
    }

    [Fact]
    public void ClearEmptiesTheRing()
    {
        LogSink sink = Create();
        sink.Write(LogLevel.Info, "s", "m");

        sink.Clear();

        Assert.Empty(sink.Snapshot());
    }
}
```

- [ ] **Step 2: Run the test to verify it fails**

Run: `dotnet test --filter LogSinkTests`
Expected: FAIL, `LogSink` does not exist.

- [ ] **Step 3: Write the log sink**

`src/EsModbus.Core/Diagnostics/LogSink.cs`:

```csharp
using EsModbus.Core.Time;

namespace EsModbus.Core.Diagnostics;

public enum LogLevel
{
    Info,
    Warning,
    Error,
}

public readonly record struct LogEntry(
    DateTimeOffset TimestampUtc,
    LogLevel Level,
    string Source,
    string Message);

/// <summary>Bounded ring, so an unattended overnight run cannot exhaust memory.</summary>
public sealed class LogSink(int capacity, IClock clock)
{
    private readonly object gate = new();
    private readonly Queue<LogEntry> entries = new();

    public event EventHandler<LogEntry>? Written;

    public void Write(LogLevel level, string source, string message)
    {
        var entry = new LogEntry(clock.UtcNow, level, source, message);

        lock (gate)
        {
            entries.Enqueue(entry);

            while (entries.Count > capacity)
            {
                entries.Dequeue();
            }
        }

        Written?.Invoke(this, entry);
    }

    public IReadOnlyList<LogEntry> Snapshot()
    {
        lock (gate)
        {
            return [.. entries];
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            entries.Clear();
        }
    }
}
```

- [ ] **Step 4: Run the test to verify it passes**

Run: `dotnet test --filter LogSinkTests`
Expected: PASS, 5 tests.

- [ ] **Step 5: Write the trend view model**

`src/EsModbus.App/ViewModels/TrendViewModel.cs`:

```csharp
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using EsModbus.Core.Engine;
using EsModbus.Core.Historian;
using EsModbus.Core.Values;
using ScottPlot.WPF;

namespace EsModbus.App.ViewModels;

public sealed partial class TrendViewModel(TrendBuffer trend) : ObservableObject
{
    [ObservableProperty]
    private TagKey? selectedTag;

    public ObservableCollection<TagKey> AvailableTags { get; } = [];

    /// <summary>
    /// Reads the in-memory buffer, not the CSV archive: CSV supports no fast
    /// time-range query, which is the accepted cost of the archive format.
    /// </summary>
    public void RenderInto(WpfPlot plot)
    {
        plot.Plot.Clear();

        if (SelectedTag is not TagKey key)
        {
            plot.Refresh();
            return;
        }

        IReadOnlyList<TagSample> series = trend.GetSeries(key);

        if (series.Count == 0)
        {
            plot.Refresh();
            return;
        }

        double[] xs = [.. series.Select(s => s.TimestampUtc.UtcDateTime.ToOADate())];
        double[] ys = [.. series.Select(s => s.Value)];

        plot.Plot.Add.ScatterLine(xs, ys);
        plot.Plot.Axes.DateTimeTicksBottom();
        plot.Plot.Title(key.ToString());
        plot.Plot.Axes.AutoScale();
        plot.Refresh();
    }
}
```

- [ ] **Step 6: Write the channel health view model**

`src/EsModbus.App/ViewModels/ChannelHealthViewModel.cs`:

```csharp
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EsModbus.Core.Diagnostics;
using EsModbus.Core.Engine;

namespace EsModbus.App.ViewModels;

public sealed partial class ChannelHealthRow(string channel, string scope) : ObservableObject
{
    [ObservableProperty]
    private long transactions;

    [ObservableProperty]
    private long successes;

    [ObservableProperty]
    private long timeouts;

    [ObservableProperty]
    private long crcErrors;

    [ObservableProperty]
    private long exceptionResponses;

    [ObservableProperty]
    private long framingErrors;

    [ObservableProperty]
    private double successRate;

    public string Channel { get; } = channel;

    public string Scope { get; } = scope;

    public void Apply(StatsSnapshot snapshot)
    {
        Transactions = snapshot.Transactions;
        Successes = snapshot.Successes;
        Timeouts = snapshot.Timeouts;
        CrcErrors = snapshot.CrcErrors;
        ExceptionResponses = snapshot.ExceptionResponses;
        FramingErrors = snapshot.FramingErrors;
        SuccessRate = snapshot.SuccessRate;
    }
}

public sealed partial class ChannelHealthViewModel : ObservableObject
{
    private readonly Dictionary<string, ChannelHealthRow> byKey = [];

    private IReadOnlyList<ChannelHandle> channels = [];

    public ObservableCollection<ChannelHealthRow> Rows { get; } = [];

    public void Refresh(IReadOnlyList<ChannelHandle> handles)
    {
        channels = handles;

        foreach (ChannelHandle handle in handles)
        {
            RowFor(handle.Id, "channel").Apply(handle.Stats.Channel);

            foreach ((byte slaveId, StatsSnapshot snapshot) in handle.Stats.PerSlave())
            {
                RowFor(handle.Id, $"slave {slaveId}").Apply(snapshot);
            }
        }
    }

    [RelayCommand]
    public void Reset()
    {
        foreach (ChannelHandle handle in channels)
        {
            handle.Stats.Reset();
        }

        Rows.Clear();
        byKey.Clear();
    }

    private ChannelHealthRow RowFor(string channel, string scope)
    {
        string key = $"{channel}|{scope}";

        if (!byKey.TryGetValue(key, out ChannelHealthRow? row))
        {
            row = new ChannelHealthRow(channel, scope);
            byKey[key] = row;
            Rows.Add(row);
        }

        return row;
    }
}
```

- [ ] **Step 7: Wire the three views into `MainViewModel`**

Add these usings to `MainViewModel.cs` first — the additions below need them:

```csharp
using EsModbus.Core.Diagnostics;
using EsModbus.Core.Time;
```

Add to `MainViewModel`:

```csharp
public LogSink Log { get; } = new(2000, new SystemClock());

public ObservableCollection<LogEntry> LogEntries { get; } = [];

public TrendViewModel? Trend { get; private set; }

public ChannelHealthViewModel Health { get; } = new();
```

In the constructor, after `timer.Tick` is wired, extend the tick handler:

```csharp
timer.Tick += (_, _) =>
{
    services.Engine?.PumpNotifications();

    if (services.Engine is not null)
    {
        Health.Refresh(services.Engine.Channels);
    }
};
```

In `OpenWorkspace`, after `BuildRows()`:

```csharp
Trend = new TrendViewModel(services.Engine!.Trend);

foreach (TagKey key in rows.Keys)
{
    Trend.AvailableTags.Add(key);
}

OnPropertyChanged(nameof(Trend));
```

And replace the existing `StateChanged` subscription body so it also logs. Keep using
the captured `uiDispatcher` and `BeginInvoke` — `Dispatcher.CurrentDispatcher` resolved
inside a worker-thread callback returns the *worker's* dispatcher, and `Invoke` would
block the polling thread:

```csharp
handle.Worker.StateChanged += (_, e) =>
{
    // Log from the worker thread: LogSink is thread-safe, and its Written
    // handler does the marshalling once, in one place.
    Log.Write(
        e.State == ChannelState.Disconnected ? LogLevel.Error : LogLevel.Info,
        handle.Id,
        e.Reason ?? e.State.ToString());

    uiDispatcher.BeginInvoke(() => node.State = e.State);
};
```

Finally, in the constructor, mirror the sink into the bound collection:

```csharp
Log.Written += (_, entry) =>
    uiDispatcher.BeginInvoke(() =>
    {
        LogEntries.Add(entry);

        while (LogEntries.Count > 2000)
        {
            LogEntries.RemoveAt(0);
        }
    });
```

- [ ] **Step 8: Add the three tabs to `MainWindow.xaml`**

Add `xmlns:sp="clr-namespace:ScottPlot.WPF;assembly=ScottPlot.WPF"` to the `Window` element, then add these `TabItem`s after the existing Live Values tab:

```xml
<TabItem Header="Trend">
    <DockPanel>
        <ComboBox DockPanel.Dock="Top" Margin="4"
                  ItemsSource="{Binding Trend.AvailableTags}"
                  SelectedItem="{Binding Trend.SelectedTag}"
                  SelectionChanged="OnTrendTagChanged" />
        <sp:WpfPlot x:Name="TrendPlot" />
    </DockPanel>
</TabItem>

<TabItem Header="Channel Health">
    <DockPanel>
        <Button DockPanel.Dock="Top" HorizontalAlignment="Left" Margin="4"
                Content="Reset counters" Command="{Binding Health.ResetCommand}" />
        <DataGrid ItemsSource="{Binding Health.Rows}" AutoGenerateColumns="False" IsReadOnly="True">
            <DataGrid.Columns>
                <DataGridTextColumn Header="Channel" Binding="{Binding Channel}" Width="100" />
                <DataGridTextColumn Header="Scope" Binding="{Binding Scope}" Width="90" />
                <DataGridTextColumn Header="Total" Binding="{Binding Transactions}" Width="80" />
                <DataGridTextColumn Header="OK" Binding="{Binding Successes}" Width="80" />
                <DataGridTextColumn Header="Timeout" Binding="{Binding Timeouts}" Width="80" />
                <DataGridTextColumn Header="CRC" Binding="{Binding CrcErrors}" Width="70" />
                <DataGridTextColumn Header="Exception" Binding="{Binding ExceptionResponses}" Width="90" />
                <DataGridTextColumn Header="Framing" Binding="{Binding FramingErrors}" Width="80" />
                <DataGridTextColumn Header="Success"
                                    Binding="{Binding SuccessRate, StringFormat=P1}" Width="80" />
            </DataGrid.Columns>
        </DataGrid>
    </DockPanel>
</TabItem>

<TabItem Header="Log">
    <DataGrid ItemsSource="{Binding LogEntries}" AutoGenerateColumns="False" IsReadOnly="True">
        <DataGrid.Columns>
            <DataGridTextColumn Header="Time (UTC)"
                                Binding="{Binding TimestampUtc, StringFormat=HH:mm:ss}" Width="90" />
            <DataGridTextColumn Header="Level" Binding="{Binding Level}" Width="70" />
            <DataGridTextColumn Header="Source" Binding="{Binding Source}" Width="100" />
            <DataGridTextColumn Header="Message" Binding="{Binding Message}" Width="*" />
        </DataGrid.Columns>
    </DataGrid>
</TabItem>
```

Add the handler to `MainWindow.xaml.cs`:

```csharp
private void OnTrendTagChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
{
    (DataContext as ViewModels.MainViewModel)?.Trend?.RenderInto(TrendPlot);
}
```

- [ ] **Step 9: Build, run and verify manually**

Run: `dotnet test`
Expected: PASS, all tests.

Run: `dotnet run --project src/EsModbus.App`

Check each of these against the `demo` workspace from Task 20:
1. All four tabs render: Live Values, Trend, Channel Health, Log.
2. **Start** with the non-existent COM9 adds an `Error` line to the Log tab naming `bus-1`, and the window stays responsive.
3. The Channel Health tab shows a `bus-1 / channel` row. Note its counters stay at
   zero against a non-existent port: `ChannelStats` counts *transaction* outcomes,
   and a channel whose port never opens attempts no transactions. Counters only
   move once a port opens and a request is actually sent. To see them climb, use
   the working-port check in step 7 instead.
4. The Trend tab's dropdown lists `meter-1/voltage`. Selecting it renders an empty plot without throwing.
5. With a working port, the trend plot draws a line and the success rate rises above zero.

- [ ] **Step 10: Commit**

```bash
git add src/EsModbus.Core/Diagnostics/LogSink.cs src/EsModbus.App tests/EsModbus.Core.Tests/Diagnostics/LogSinkTests.cs
git commit -m "feat: add trend, channel health and log views"
```

---

### Task 22: Profile editor

**Files:**
- Create: `src/EsModbus.App/ViewModels/ProfileEditorViewModel.cs`
- Create: `src/EsModbus.App/Views/ProfileEditorWindow.xaml`
- Create: `src/EsModbus.App/Views/ProfileEditorWindow.xaml.cs`
- Modify: `src/EsModbus.App/MainWindow.xaml`, `src/EsModbus.App/ViewModels/MainViewModel.cs`

Without this, a technician cannot define a device at all, and the CSV wizard in Task 23 has nothing to correct its mistakes with.

**Interfaces:**
- Consumes: `ProfileStore`, `DeviceProfile`, `TagDefinition`, `PollGroupDefinition` (Tasks 6, 8).
- Produces:
  - `sealed partial class ProfileEditorViewModel(ProfileStore store) : ObservableObject` — `ObservableCollection<DeviceProfile> Profiles`, `DeviceProfile? SelectedProfile`, `ObservableCollection<TagDefinition> Tags`, `ObservableCollection<PollGroupDefinition> PollGroups`, commands `NewProfileCommand`, `SaveCommand`, `DeleteCommand`, `AddTagCommand`, `RemoveTagCommand`, `AddPollGroupCommand`, `string? StatusMessage`
  - `sealed partial class ProfileEditorWindow : Window`

Save validates before writing and refuses on: an empty `Id` or `Name`, duplicate tag names, a tag naming a poll group that does not exist, or a tag wider than `MaxRegistersPerRequest`. The last one is the same rule `PollGroupBuilder` enforces at runtime, caught here where it is fixable instead of at 3 a.m. on a bus.

- [ ] **Step 1: Write the view model**

`src/EsModbus.App/ViewModels/ProfileEditorViewModel.cs`:

```csharp
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EsModbus.Core.Profiles;

namespace EsModbus.App.ViewModels;

public sealed partial class ProfileEditorViewModel : ObservableObject
{
    private readonly ProfileStore store;

    [ObservableProperty]
    private DeviceProfile? selectedProfile;

    [ObservableProperty]
    private TagDefinition? selectedTag;

    [ObservableProperty]
    private string? statusMessage;

    public ProfileEditorViewModel(ProfileStore store)
    {
        this.store = store;
        Reload();
    }

    public ObservableCollection<DeviceProfile> Profiles { get; } = [];

    public ObservableCollection<TagDefinition> Tags { get; } = [];

    public ObservableCollection<PollGroupDefinition> PollGroups { get; } = [];

    partial void OnSelectedProfileChanged(DeviceProfile? value)
    {
        Tags.Clear();
        PollGroups.Clear();

        if (value is null)
        {
            return;
        }

        foreach (TagDefinition tag in value.Tags)
        {
            Tags.Add(tag);
        }

        foreach (PollGroupDefinition group in value.PollGroups)
        {
            PollGroups.Add(group);
        }
    }

    [RelayCommand]
    public void NewProfile()
    {
        var profile = new DeviceProfile
        {
            Id = $"profile-{Guid.NewGuid().ToString("N")[..6]}",
            Name = "New profile",
            PollGroups = [new PollGroupDefinition { Name = "default", IntervalMs = 1000 }],
        };

        Profiles.Add(profile);
        SelectedProfile = profile;
    }

    [RelayCommand]
    public void AddTag()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        Tags.Add(new TagDefinition
        {
            Name = $"tag{Tags.Count + 1}",
            PollGroup = PollGroups.FirstOrDefault()?.Name ?? "default",
        });
    }

    [RelayCommand]
    public void RemoveTag()
    {
        if (SelectedTag is not null)
        {
            Tags.Remove(SelectedTag);
        }
    }

    [RelayCommand]
    public void AddPollGroup() =>
        PollGroups.Add(new PollGroupDefinition
        {
            Name = $"group{PollGroups.Count + 1}",
            IntervalMs = 1000,
        });

    [RelayCommand]
    public void Save()
    {
        if (SelectedProfile is not DeviceProfile profile)
        {
            return;
        }

        profile.Tags = [.. Tags];
        profile.PollGroups = [.. PollGroups];

        if (Validate(profile) is string problem)
        {
            StatusMessage = problem;
            return;
        }

        store.Save(profile);
        StatusMessage = $"Saved '{profile.Id}'.";
    }

    [RelayCommand]
    public void Delete()
    {
        if (SelectedProfile is not DeviceProfile profile)
        {
            return;
        }

        store.Delete(profile.Id);
        Profiles.Remove(profile);
        SelectedProfile = null;
        StatusMessage = $"Deleted '{profile.Id}'.";
    }

    private void Reload()
    {
        Profiles.Clear();

        foreach (DeviceProfile profile in store.LoadAll())
        {
            Profiles.Add(profile);
        }

        foreach (Core.Storage.StoreLoadException error in store.LastErrors)
        {
            StatusMessage = $"Could not load {error.Path}.";
        }
    }

    /// <summary>Returns a message when the profile is invalid, null when it is fit to save.</summary>
    private static string? Validate(DeviceProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.Id) || string.IsNullOrWhiteSpace(profile.Name))
        {
            return "Id and Name are required.";
        }

        string? duplicate = profile.Tags
            .GroupBy(tag => tag.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1)?.Key;

        if (duplicate is not null)
        {
            return $"Tag name '{duplicate}' is used more than once.";
        }

        HashSet<string> groups = [.. profile.PollGroups.Select(group => group.Name)];

        foreach (TagDefinition tag in profile.Tags)
        {
            if (!groups.Contains(tag.PollGroup))
            {
                return $"Tag '{tag.Name}' names poll group '{tag.PollGroup}', which does not exist.";
            }

            // The same rule PollGroupBuilder enforces on the bus, caught where it is fixable.
            int width = TagLayout.RegisterCount(tag);

            if (width > profile.MaxRegistersPerRequest)
            {
                return $"Tag '{tag.Name}' spans {width} registers, " +
                    $"more than the request limit of {profile.MaxRegistersPerRequest}.";
            }
        }

        return null;
    }
}
```

- [ ] **Step 2: Write the window**

`src/EsModbus.App/Views/ProfileEditorWindow.xaml`:

```xml
<Window x:Class="EsModbus.App.Views.ProfileEditorWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="Device profiles" Height="640" Width="1100">
    <DockPanel>
        <ToolBar DockPanel.Dock="Top">
            <Button Content="New profile" Command="{Binding NewProfileCommand}" />
            <Button Content="Save" Command="{Binding SaveCommand}" />
            <Button Content="Delete" Command="{Binding DeleteCommand}" />
            <Separator />
            <Button Content="Add tag" Command="{Binding AddTagCommand}" />
            <Button Content="Remove tag" Command="{Binding RemoveTagCommand}" />
            <Button Content="Add poll group" Command="{Binding AddPollGroupCommand}" />
        </ToolBar>

        <StatusBar DockPanel.Dock="Bottom">
            <TextBlock Text="{Binding StatusMessage}" />
        </StatusBar>

        <Grid>
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width="220" />
                <ColumnDefinition Width="*" />
            </Grid.ColumnDefinitions>

            <ListBox Grid.Column="0"
                     ItemsSource="{Binding Profiles}"
                     SelectedItem="{Binding SelectedProfile}"
                     DisplayMemberPath="Name" />

            <DockPanel Grid.Column="1" DataContext="{Binding}">
                <StackPanel DockPanel.Dock="Top" Margin="6"
                            DataContext="{Binding SelectedProfile}">
                    <TextBox Text="{Binding Id, UpdateSourceTrigger=PropertyChanged}" Margin="0,2" />
                    <TextBox Text="{Binding Name, UpdateSourceTrigger=PropertyChanged}" Margin="0,2" />
                    <TextBox Text="{Binding Vendor, UpdateSourceTrigger=PropertyChanged}" Margin="0,2" />
                    <TextBox Text="{Binding MaxRegistersPerRequest, UpdateSourceTrigger=PropertyChanged}"
                             Margin="0,2" />
                </StackPanel>

                <DataGrid DockPanel.Dock="Bottom" Height="120"
                          ItemsSource="{Binding PollGroups}" AutoGenerateColumns="False">
                    <DataGrid.Columns>
                        <DataGridTextColumn Header="Poll group" Binding="{Binding Name}" Width="200" />
                        <DataGridTextColumn Header="Interval (ms)" Binding="{Binding IntervalMs}" Width="120" />
                    </DataGrid.Columns>
                </DataGrid>

                <DataGrid ItemsSource="{Binding Tags}"
                          SelectedItem="{Binding SelectedTag}"
                          AutoGenerateColumns="False">
                    <DataGrid.Columns>
                        <DataGridTextColumn Header="Name" Binding="{Binding Name}" Width="150" />
                        <DataGridTextColumn Header="Unit" Binding="{Binding Unit}" Width="60" />
                        <DataGridComboBoxColumn Header="Function"
                            SelectedItemBinding="{Binding FunctionCode}"
                            ItemsSource="{Binding Source={StaticResource FunctionCodes}}" Width="160" />
                        <DataGridTextColumn Header="Address" Binding="{Binding Address}" Width="70" />
                        <DataGridComboBoxColumn Header="Type"
                            SelectedItemBinding="{Binding DataType}"
                            ItemsSource="{Binding Source={StaticResource DataTypes}}" Width="90" />
                        <DataGridComboBoxColumn Header="Word order"
                            SelectedItemBinding="{Binding WordOrder}"
                            ItemsSource="{Binding Source={StaticResource WordOrders}}" Width="110" />
                        <DataGridTextColumn Header="Bit" Binding="{Binding BitIndex}" Width="50" />
                        <DataGridTextColumn Header="Scale" Binding="{Binding Scale}" Width="70" />
                        <DataGridTextColumn Header="Offset" Binding="{Binding Offset}" Width="70" />
                        <DataGridComboBoxColumn Header="Access"
                            SelectedItemBinding="{Binding Access}"
                            ItemsSource="{Binding Source={StaticResource AccessModes}}" Width="90" />
                        <DataGridTextColumn Header="Poll group" Binding="{Binding PollGroup}" Width="100" />
                    </DataGrid.Columns>
                </DataGrid>
            </DockPanel>
        </Grid>
    </DockPanel>
</Window>
```

Add the enum sources to `App.xaml`'s `Application.Resources`:

```xml
<Application.Resources>
    <ObjectDataProvider x:Key="FunctionCodes" MethodName="GetValues"
                        ObjectType="{x:Type sys:Enum}">
        <ObjectDataProvider.MethodParameters>
            <x:Type TypeName="protocol:FunctionCode" />
        </ObjectDataProvider.MethodParameters>
    </ObjectDataProvider>
    <ObjectDataProvider x:Key="DataTypes" MethodName="GetValues" ObjectType="{x:Type sys:Enum}">
        <ObjectDataProvider.MethodParameters>
            <x:Type TypeName="values:ModbusDataType" />
        </ObjectDataProvider.MethodParameters>
    </ObjectDataProvider>
    <ObjectDataProvider x:Key="WordOrders" MethodName="GetValues" ObjectType="{x:Type sys:Enum}">
        <ObjectDataProvider.MethodParameters>
            <x:Type TypeName="values:WordOrder" />
        </ObjectDataProvider.MethodParameters>
    </ObjectDataProvider>
    <ObjectDataProvider x:Key="AccessModes" MethodName="GetValues" ObjectType="{x:Type sys:Enum}">
        <ObjectDataProvider.MethodParameters>
            <x:Type TypeName="values:TagAccess" />
        </ObjectDataProvider.MethodParameters>
    </ObjectDataProvider>
</Application.Resources>
```

with these namespace declarations on the `Application` element:

```xml
xmlns:sys="clr-namespace:System;assembly=System.Runtime"
xmlns:protocol="clr-namespace:EsModbus.Core.Protocol;assembly=EsModbus.Core"
xmlns:values="clr-namespace:EsModbus.Core.Values;assembly=EsModbus.Core"
```

`src/EsModbus.App/Views/ProfileEditorWindow.xaml.cs`:

```csharp
using System.Windows;
using EsModbus.App.ViewModels;

namespace EsModbus.App.Views;

public partial class ProfileEditorWindow : Window
{
    public ProfileEditorWindow()
    {
        InitializeComponent();
        DataContext = new ProfileEditorViewModel(App.Services.Profiles);
    }
}
```

- [ ] **Step 3: Add the menu entry**

Add to `MainViewModel`:

```csharp
[RelayCommand]
public void OpenProfileEditor() => new Views.ProfileEditorWindow { Owner = System.Windows.Application.Current.MainWindow }.ShowDialog();
```

and to the `MainWindow.xaml` toolbar:

```xml
<Separator />
<Button Content="Profiles…" Command="{Binding OpenProfileEditorCommand}" />
```

- [ ] **Step 4: Build and verify manually**

Run: `dotnet run --project src/EsModbus.App`

Check each of these:
1. **Profiles…** opens the editor and lists the `demo` profile from Task 20.
2. **New profile** creates an entry; typing an Id and Name and pressing **Save** writes `%AppData%\EsModbus\profiles\<id>.json`, and the status bar confirms.
3. **Add tag** appends a row; the Function, Type, Word order and Access columns are dropdowns, not free text.
4. Setting two tags to the same name and pressing **Save** refuses with `Tag name '…' is used more than once.` and writes nothing.
5. Setting a tag's poll group to a name not in the poll group grid refuses on **Save**.
6. Setting `MaxRegistersPerRequest` to 1 with a `Float32` tag refuses on **Save**, naming the tag.
7. Reopening the editor shows the saved profile with every field intact.

- [ ] **Step 5: Commit**

```bash
git add src/EsModbus.App
git commit -m "feat: add device profile editor with pre-save validation"
```

---

### Task 23: CSV import wizard

**Files:**
- Create: `src/EsModbus.App/ViewModels/CsvImportViewModel.cs`
- Create: `src/EsModbus.App/Views/CsvImportWindow.xaml`
- Create: `src/EsModbus.App/Views/CsvImportWindow.xaml.cs`
- Modify: `src/EsModbus.App/ViewModels/ProfileEditorViewModel.cs`, `src/EsModbus.App/Views/ProfileEditorWindow.xaml`

The wizard over `CsvProfileImporter` from Task 9. Two steps in one window: pick the file and see its headers, then map each header to a tag field and import.

**Interfaces:**
- Consumes: `CsvProfileImporter`, `CsvColumnMap`, `CsvImportResult`, `CsvImportRowError` (Task 9), `DeviceProfile` (Task 6).
- Produces:
  - `sealed partial class CsvImportViewModel : ObservableObject` — `string? FilePath`, `ObservableCollection<string> Headers`, mapping properties `NameColumn`, `AddressColumn`, `DescriptionColumn`, `UnitColumn`, `FunctionCodeColumn`, `DataTypeColumn`, `WordOrderColumn`, `BitIndexColumn`, `ScaleColumn`, `OffsetColumn`, `AccessColumn`, `PollGroupColumn`, `StringLengthColumn`; `ObservableCollection<TagDefinition> Preview`, `ObservableCollection<CsvImportRowError> Errors`, `string? StatusMessage`, `bool CanImport`; commands `BrowseCommand`, `PreviewCommand`, `ImportCommand`
  - `IReadOnlyList<TagDefinition>? ImportedTags { get; }` — read by the profile editor when the dialog closes with `DialogResult == true`

Import never silently discards rows. The errors grid stays visible with the line number and reason for each skipped row, so a technician can fix the spreadsheet and re-import.

- [ ] **Step 1: Write the view model**

`src/EsModbus.App/ViewModels/CsvImportViewModel.cs`:

```csharp
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EsModbus.Core.Profiles;
using Microsoft.Win32;

namespace EsModbus.App.ViewModels;

public sealed partial class CsvImportViewModel : ObservableObject
{
    [ObservableProperty]
    private string? filePath;

    [ObservableProperty]
    private string? nameColumn;

    [ObservableProperty]
    private string? addressColumn;

    [ObservableProperty]
    private string? descriptionColumn;

    [ObservableProperty]
    private string? unitColumn;

    [ObservableProperty]
    private string? functionCodeColumn;

    [ObservableProperty]
    private string? dataTypeColumn;

    [ObservableProperty]
    private string? wordOrderColumn;

    [ObservableProperty]
    private string? bitIndexColumn;

    [ObservableProperty]
    private string? scaleColumn;

    [ObservableProperty]
    private string? offsetColumn;

    [ObservableProperty]
    private string? accessColumn;

    [ObservableProperty]
    private string? pollGroupColumn;

    [ObservableProperty]
    private string? stringLengthColumn;

    [ObservableProperty]
    private string? statusMessage;

    [ObservableProperty]
    private bool canImport;

    public ObservableCollection<string> Headers { get; } = [];

    public ObservableCollection<TagDefinition> Preview { get; } = [];

    public ObservableCollection<CsvImportRowError> Errors { get; } = [];

    public IReadOnlyList<TagDefinition>? ImportedTags { get; private set; }

    [RelayCommand]
    public void Browse()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        FilePath = dialog.FileName;
        Headers.Clear();

        using var reader = new StreamReader(FilePath);

        foreach (string header in CsvProfileImporter.ReadHeaders(reader))
        {
            Headers.Add(header);
        }

        // Best-effort guesses, so the common case needs no clicking.
        NameColumn ??= Guess("name", "tag", "etiket");
        AddressColumn ??= Guess("address", "addr", "register", "adres");
        UnitColumn ??= Guess("unit", "birim");
        DataTypeColumn ??= Guess("type", "datatype", "tip");
        FunctionCodeColumn ??= Guess("function", "fc");
        ScaleColumn ??= Guess("scale", "factor", "carpan");

        StatusMessage = $"{Headers.Count} columns found. Map at least Name and Address.";
    }

    [RelayCommand]
    public void PreviewImport()
    {
        Preview.Clear();
        Errors.Clear();
        CanImport = false;

        if (FilePath is null || NameColumn is null || AddressColumn is null)
        {
            StatusMessage = "Choose a file and map both Name and Address.";
            return;
        }

        var map = new CsvColumnMap
        {
            Name = NameColumn,
            Address = AddressColumn,
            Description = DescriptionColumn,
            Unit = UnitColumn,
            FunctionCode = FunctionCodeColumn,
            DataType = DataTypeColumn,
            WordOrder = WordOrderColumn,
            BitIndex = BitIndexColumn,
            Scale = ScaleColumn,
            Offset = OffsetColumn,
            Access = AccessColumn,
            PollGroup = PollGroupColumn,
            StringLength = StringLengthColumn,
        };

        try
        {
            using var reader = new StreamReader(FilePath);
            CsvImportResult result = CsvProfileImporter.Import(reader, map);

            foreach (TagDefinition tag in result.Tags)
            {
                Preview.Add(tag);
            }

            foreach (CsvImportRowError error in result.Errors)
            {
                Errors.Add(error);
            }

            CanImport = Preview.Count > 0;
            StatusMessage = $"{Preview.Count} tags ready, {Errors.Count} rows skipped.";
        }
        catch (InvalidOperationException exception)
        {
            StatusMessage = exception.Message;
        }
    }

    [RelayCommand]
    public void Import()
    {
        if (Preview.Count > 0)
        {
            ImportedTags = [.. Preview];
        }
    }

    private string? Guess(params string[] candidates) =>
        Headers.FirstOrDefault(header =>
            candidates.Any(candidate =>
                header.Contains(candidate, StringComparison.OrdinalIgnoreCase)));
}
```

- [ ] **Step 2: Write the window**

`src/EsModbus.App/Views/CsvImportWindow.xaml`:

```xml
<Window x:Class="EsModbus.App.Views.CsvImportWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="Import register map from CSV" Height="620" Width="900">
    <DockPanel>
        <StatusBar DockPanel.Dock="Bottom">
            <TextBlock Text="{Binding StatusMessage}" />
        </StatusBar>

        <StackPanel DockPanel.Dock="Top" Orientation="Horizontal" Margin="6">
            <Button Content="Choose file…" Command="{Binding BrowseCommand}" />
            <TextBlock Text="{Binding FilePath}" Margin="8,4,0,0" />
        </StackPanel>

        <UniformGrid DockPanel.Dock="Top" Columns="4" Margin="6">
            <StackPanel><TextBlock Text="Name (required)" />
                <ComboBox ItemsSource="{Binding Headers}" SelectedItem="{Binding NameColumn}" /></StackPanel>
            <StackPanel><TextBlock Text="Address (required)" />
                <ComboBox ItemsSource="{Binding Headers}" SelectedItem="{Binding AddressColumn}" /></StackPanel>
            <StackPanel><TextBlock Text="Description" />
                <ComboBox ItemsSource="{Binding Headers}" SelectedItem="{Binding DescriptionColumn}" /></StackPanel>
            <StackPanel><TextBlock Text="Unit" />
                <ComboBox ItemsSource="{Binding Headers}" SelectedItem="{Binding UnitColumn}" /></StackPanel>
            <StackPanel><TextBlock Text="Function code" />
                <ComboBox ItemsSource="{Binding Headers}" SelectedItem="{Binding FunctionCodeColumn}" /></StackPanel>
            <StackPanel><TextBlock Text="Data type" />
                <ComboBox ItemsSource="{Binding Headers}" SelectedItem="{Binding DataTypeColumn}" /></StackPanel>
            <StackPanel><TextBlock Text="Word order" />
                <ComboBox ItemsSource="{Binding Headers}" SelectedItem="{Binding WordOrderColumn}" /></StackPanel>
            <StackPanel><TextBlock Text="Bit index" />
                <ComboBox ItemsSource="{Binding Headers}" SelectedItem="{Binding BitIndexColumn}" /></StackPanel>
            <StackPanel><TextBlock Text="Scale" />
                <ComboBox ItemsSource="{Binding Headers}" SelectedItem="{Binding ScaleColumn}" /></StackPanel>
            <StackPanel><TextBlock Text="Offset" />
                <ComboBox ItemsSource="{Binding Headers}" SelectedItem="{Binding OffsetColumn}" /></StackPanel>
            <StackPanel><TextBlock Text="Access" />
                <ComboBox ItemsSource="{Binding Headers}" SelectedItem="{Binding AccessColumn}" /></StackPanel>
            <StackPanel><TextBlock Text="Poll group" />
                <ComboBox ItemsSource="{Binding Headers}" SelectedItem="{Binding PollGroupColumn}" /></StackPanel>
        </UniformGrid>

        <StackPanel DockPanel.Dock="Top" Orientation="Horizontal" Margin="6">
            <Button Content="Preview" Command="{Binding PreviewImportCommand}" />
            <Button Content="Import" Margin="6,0,0,0" Click="OnImport"
                    IsEnabled="{Binding CanImport}" />
        </StackPanel>

        <Grid>
            <Grid.RowDefinitions>
                <RowDefinition Height="*" />
                <RowDefinition Height="140" />
            </Grid.RowDefinitions>

            <DataGrid Grid.Row="0" ItemsSource="{Binding Preview}" AutoGenerateColumns="False"
                      IsReadOnly="True">
                <DataGrid.Columns>
                    <DataGridTextColumn Header="Name" Binding="{Binding Name}" Width="160" />
                    <DataGridTextColumn Header="Function" Binding="{Binding FunctionCode}" Width="160" />
                    <DataGridTextColumn Header="Address" Binding="{Binding Address}" Width="80" />
                    <DataGridTextColumn Header="Type" Binding="{Binding DataType}" Width="90" />
                    <DataGridTextColumn Header="Scale" Binding="{Binding Scale}" Width="70" />
                    <DataGridTextColumn Header="Unit" Binding="{Binding Unit}" Width="60" />
                    <DataGridTextColumn Header="Poll group" Binding="{Binding PollGroup}" Width="100" />
                </DataGrid.Columns>
            </DataGrid>

            <DataGrid Grid.Row="1" ItemsSource="{Binding Errors}" AutoGenerateColumns="False"
                      IsReadOnly="True">
                <DataGrid.Columns>
                    <DataGridTextColumn Header="Line" Binding="{Binding LineNumber}" Width="60" />
                    <DataGridTextColumn Header="Skipped because" Binding="{Binding Message}" Width="*" />
                </DataGrid.Columns>
            </DataGrid>
        </Grid>
    </DockPanel>
</Window>
```

`src/EsModbus.App/Views/CsvImportWindow.xaml.cs`:

```csharp
using System.Windows;
using EsModbus.App.ViewModels;

namespace EsModbus.App.Views;

public partial class CsvImportWindow : Window
{
    public CsvImportWindow()
    {
        InitializeComponent();
        DataContext = ViewModel;
    }

    public CsvImportViewModel ViewModel { get; } = new();

    private void OnImport(object sender, RoutedEventArgs e)
    {
        ViewModel.ImportCommand.Execute(null);

        if (ViewModel.ImportedTags is not null)
        {
            DialogResult = true;
        }
    }
}
```

- [ ] **Step 3: Hook it into the profile editor**

Add to `ProfileEditorViewModel`:

```csharp
[RelayCommand]
public void ImportCsv()
{
    if (SelectedProfile is null)
    {
        StatusMessage = "Select or create a profile first.";
        return;
    }

    var window = new Views.CsvImportWindow
    {
        Owner = System.Windows.Application.Current.MainWindow,
    };

    if (window.ShowDialog() != true || window.ViewModel.ImportedTags is null)
    {
        return;
    }

    HashSet<string> existing = [.. Tags.Select(tag => tag.Name)];
    int added = 0;
    int skipped = 0;

    foreach (TagDefinition tag in window.ViewModel.ImportedTags)
    {
        // A duplicate name would fail validation on save, so refuse it here.
        if (!existing.Add(tag.Name))
        {
            skipped++;
            continue;
        }

        Tags.Add(tag);
        added++;
    }

    // Imported tags may name poll groups the profile does not have yet.
    HashSet<string> groups = [.. PollGroups.Select(group => group.Name)];

    foreach (string missing in Tags.Select(tag => tag.PollGroup).Distinct().Where(g => !groups.Contains(g)))
    {
        PollGroups.Add(new PollGroupDefinition { Name = missing, IntervalMs = 1000 });
    }

    StatusMessage = $"Imported {added} tags, skipped {skipped} duplicates. Press Save to persist.";
}
```

and to the profile editor toolbar:

```xml
<Separator />
<Button Content="Import CSV…" Command="{Binding ImportCsvCommand}" />
```

- [ ] **Step 4: Create a test spreadsheet**

Write `%USERPROFILE%\Desktop\vendor-map.csv`:

```csv
Tag Name,Description,Unit,Register,Data Type,Scale Factor
voltage_l1,"Phase A, line to neutral",V,0,UInt16,0.1
voltage_l2,Phase B,V,1,UInt16,0.1
energy_total,Cumulative,kWh,10,UInt32,0.01
bad_row,Broken,,not-a-number,UInt16,1
```

- [ ] **Step 5: Build and verify manually**

Run: `dotnet run --project src/EsModbus.App`

Check each of these:
1. **Profiles… → New profile → Import CSV…** opens the wizard.
2. **Choose file…** loads the four headers and pre-selects `Tag Name` for Name, `Register` for Address, `Unit` for Unit, `Data Type` for Data type and `Scale Factor` for Scale.
3. **Preview** shows three tags and one error row reading `Line 5` with a message naming `Register`. **The error must be visible, not silent** — a technician who cannot see which rows were dropped will ship an incomplete profile.
4. **Import** closes the wizard and adds the three tags to the editor grid.
5. **Save** writes the profile; reopening shows the imported tags with scale `0.1` and the `UInt32` type intact.
6. Importing the same file twice reports three skipped duplicates and adds nothing.

- [ ] **Step 6: Commit**

```bash
git add src/EsModbus.App
git commit -m "feat: add CSV import wizard with column mapping and skipped-row reporting"
```

---

### Task 24: Workspace editing, settings, autostart and startup restore

**Files:**
- Create: `src/EsModbus.App/ViewModels/WorkspaceEditorViewModel.cs`
- Create: `src/EsModbus.App/Views/WorkspaceEditorWindow.xaml`, `.xaml.cs`
- Create: `src/EsModbus.App/Views/SettingsWindow.xaml`, `.xaml.cs`
- Create: `src/EsModbus.App/ViewModels/SettingsViewModel.cs`
- Create: `src/EsModbus.App/Startup/AutostartRegistration.cs`
- Modify: `src/EsModbus.App/App.xaml.cs`, `src/EsModbus.App/ViewModels/MainViewModel.cs`, `src/EsModbus.App/MainWindow.xaml`

The last functional task: create and edit workspaces in the application rather than by hand-editing JSON, then make it come back by itself after a restart.

**Interfaces:**
- Consumes: `Workspace`, `ChannelConfig`, `DeviceInstance`, `WorkspaceStore` (Task 10), `SerialSettings` (Task 4), `AppSettings`, `AppSettingsStore` (Task 19), `ProfileStore` (Task 8).
- Produces:
  - `sealed partial class WorkspaceEditorViewModel(WorkspaceStore store, ProfileStore profiles) : ObservableObject` — `ObservableCollection<string> WorkspaceNames`, `Workspace? Current`, `ObservableCollection<ChannelConfig> Channels`, `ChannelConfig? SelectedChannel`, `ObservableCollection<DeviceInstance> Devices`, `ObservableCollection<string> ProfileIds`, `ObservableCollection<string> AvailablePorts`, commands `NewWorkspaceCommand`, `OpenCommand`, `SaveCommand`, `AddChannelCommand`, `RemoveChannelCommand`, `AddDeviceCommand`, `RemoveDeviceCommand`, `RefreshPortsCommand`, `string? StatusMessage`
  - `sealed partial class SettingsViewModel(AppSettingsStore store) : ObservableObject` — bound to every `AppSettings` field, plus `SaveCommand`
  - `static class AutostartRegistration` — `bool IsEnabled()`, `void Enable(string? workspaceName)`, `void Disable()`

Autostart writes `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\EsModbus` with the executable path plus `--workspace <name>`. `HKCU` needs no elevation, which matters on a locked-down panel PC.

Startup order in `App.OnStartup`: parse `--workspace`, fall back to `AppSettings.LastWorkspaceName`, open it if it exists, then start polling when `ConnectOnStartup` is set.

- [ ] **Step 1: Write the autostart registration**

`src/EsModbus.App/Startup/AutostartRegistration.cs`:

```csharp
using System.Diagnostics;
using Microsoft.Win32;

namespace EsModbus.App.Startup;

/// <summary>
/// Registers the application under HKCU's Run key, which needs no elevation —
/// the deciding factor on a locked-down panel PC.
/// </summary>
public static class AutostartRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "EsModbus";

    public static bool IsEnabled()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is not null;
    }

    public static void Enable(string? workspaceName)
    {
        string executable = Environment.ProcessPath
            ?? Process.GetCurrentProcess().MainModule?.FileName
            ?? throw new InvalidOperationException("Cannot determine the executable path.");

        string command = workspaceName is null
            ? $"\"{executable}\""
            : $"\"{executable}\" --workspace \"{workspaceName}\"";

        using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(ValueName, command);
    }

    public static void Disable()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
```

- [ ] **Step 2: Write the workspace editor view model**

`src/EsModbus.App/ViewModels/WorkspaceEditorViewModel.cs`:

```csharp
using System.Collections.ObjectModel;
using System.IO.Ports;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EsModbus.Core.Profiles;
using EsModbus.Core.Transport;
using EsModbus.Core.Workspaces;

namespace EsModbus.App.ViewModels;

public sealed partial class WorkspaceEditorViewModel : ObservableObject
{
    private readonly WorkspaceStore store;
    private readonly ProfileStore profiles;

    [ObservableProperty]
    private Workspace? current;

    [ObservableProperty]
    private ChannelConfig? selectedChannel;

    [ObservableProperty]
    private DeviceInstance? selectedDevice;

    [ObservableProperty]
    private string? selectedWorkspaceName;

    [ObservableProperty]
    private string? statusMessage;

    public WorkspaceEditorViewModel(WorkspaceStore store, ProfileStore profiles)
    {
        this.store = store;
        this.profiles = profiles;

        foreach (string name in store.ListNames())
        {
            WorkspaceNames.Add(name);
        }

        foreach (DeviceProfile profile in profiles.LoadAll())
        {
            ProfileIds.Add(profile.Id);
        }

        RefreshPorts();
    }

    public ObservableCollection<string> WorkspaceNames { get; } = [];

    public ObservableCollection<ChannelConfig> Channels { get; } = [];

    public ObservableCollection<DeviceInstance> Devices { get; } = [];

    public ObservableCollection<string> ProfileIds { get; } = [];

    public ObservableCollection<string> AvailablePorts { get; } = [];

    partial void OnSelectedChannelChanged(ChannelConfig? value)
    {
        Devices.Clear();

        if (value is null)
        {
            return;
        }

        foreach (DeviceInstance device in value.Devices)
        {
            Devices.Add(device);
        }
    }

    [RelayCommand]
    public void RefreshPorts()
    {
        AvailablePorts.Clear();

        foreach (string port in SerialPort.GetPortNames().OrderBy(name => name))
        {
            AvailablePorts.Add(port);
        }
    }

    [RelayCommand]
    public void NewWorkspace()
    {
        Current = new Workspace { Name = $"workspace-{DateTime.Now:yyyyMMdd-HHmm}" };
        Channels.Clear();
        Devices.Clear();
        StatusMessage = "New workspace created. Add a channel, then Save.";
    }

    [RelayCommand]
    public void Open()
    {
        if (SelectedWorkspaceName is null)
        {
            return;
        }

        Current = store.Load(SelectedWorkspaceName);
        Channels.Clear();
        Devices.Clear();

        foreach (ChannelConfig channel in Current.Channels)
        {
            Channels.Add(channel);
        }

        StatusMessage = $"Opened '{Current.Name}'.";
    }

    [RelayCommand]
    public void AddChannel()
    {
        if (Current is null)
        {
            return;
        }

        var channel = new ChannelConfig
        {
            Id = $"bus-{Channels.Count + 1}",
            Serial = new SerialSettings
            {
                PortName = AvailablePorts.FirstOrDefault() ?? "COM1",
            },
        };

        Channels.Add(channel);
        SelectedChannel = channel;
    }

    [RelayCommand]
    public void RemoveChannel()
    {
        if (SelectedChannel is not null)
        {
            Channels.Remove(SelectedChannel);
            SelectedChannel = null;
        }
    }

    [RelayCommand]
    public void AddDevice()
    {
        if (SelectedChannel is null)
        {
            StatusMessage = "Select a channel first.";
            return;
        }

        Devices.Add(new DeviceInstance
        {
            Id = $"device-{Guid.NewGuid().ToString("N")[..6]}",
            DisplayName = $"Device {Devices.Count + 1}",
            ProfileId = ProfileIds.FirstOrDefault() ?? string.Empty,
            SlaveId = (byte)Math.Min(247, Devices.Count + 1),
        });
    }

    [RelayCommand]
    public void RemoveDevice()
    {
        if (SelectedDevice is not null)
        {
            Devices.Remove(SelectedDevice);
        }
    }

    [RelayCommand]
    public void Save()
    {
        if (Current is null)
        {
            return;
        }

        if (SelectedChannel is not null)
        {
            SelectedChannel.Devices = [.. Devices];
        }

        Current.Channels = [.. Channels];

        if (Validate(Current) is string problem)
        {
            StatusMessage = problem;
            return;
        }

        store.Save(Current);

        if (!WorkspaceNames.Contains(Current.Name))
        {
            WorkspaceNames.Add(Current.Name);
        }

        StatusMessage = $"Saved '{Current.Name}'.";
    }

    private string? Validate(Workspace workspace)
    {
        if (string.IsNullOrWhiteSpace(workspace.Name))
        {
            return "Workspace name is required.";
        }

        HashSet<string> knownProfiles = [.. ProfileIds];

        foreach (ChannelConfig channel in workspace.Channels)
        {
            IEnumerable<byte> duplicates = channel.Devices
                .GroupBy(device => device.SlaveId)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key);

            if (duplicates.FirstOrDefault() is byte slaveId and > 0)
            {
                return $"Channel '{channel.Id}' has two devices at slave id {slaveId}.";
            }

            foreach (DeviceInstance device in channel.Devices)
            {
                if (!knownProfiles.Contains(device.ProfileId))
                {
                    return $"Device '{device.DisplayName}' names profile " +
                        $"'{device.ProfileId}', which does not exist.";
                }
            }
        }

        return null;
    }
}
```

- [ ] **Step 3: Write the workspace editor window**

`src/EsModbus.App/Views/WorkspaceEditorWindow.xaml`:

```xml
<Window x:Class="EsModbus.App.Views.WorkspaceEditorWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="Workspaces" Height="620" Width="1000">
    <DockPanel>
        <ToolBar DockPanel.Dock="Top">
            <ComboBox Width="180" ItemsSource="{Binding WorkspaceNames}"
                      SelectedItem="{Binding SelectedWorkspaceName}" />
            <Button Content="Open" Command="{Binding OpenCommand}" />
            <Button Content="New" Command="{Binding NewWorkspaceCommand}" />
            <Button Content="Save" Command="{Binding SaveCommand}" />
            <Separator />
            <Button Content="Add channel" Command="{Binding AddChannelCommand}" />
            <Button Content="Remove channel" Command="{Binding RemoveChannelCommand}" />
            <Button Content="Add device" Command="{Binding AddDeviceCommand}" />
            <Button Content="Remove device" Command="{Binding RemoveDeviceCommand}" />
            <Separator />
            <Button Content="Refresh ports" Command="{Binding RefreshPortsCommand}" />
        </ToolBar>

        <StatusBar DockPanel.Dock="Bottom">
            <TextBlock Text="{Binding StatusMessage}" />
        </StatusBar>

        <Grid>
            <Grid.RowDefinitions>
                <RowDefinition Height="Auto" />
                <RowDefinition Height="*" />
                <RowDefinition Height="*" />
            </Grid.RowDefinitions>

            <TextBox Grid.Row="0" Margin="6"
                     Text="{Binding Current.Name, UpdateSourceTrigger=PropertyChanged}" />

            <DataGrid Grid.Row="1" ItemsSource="{Binding Channels}"
                      SelectedItem="{Binding SelectedChannel}" AutoGenerateColumns="False">
                <DataGrid.Columns>
                    <DataGridTextColumn Header="Id" Binding="{Binding Id}" Width="90" />
                    <DataGridComboBoxColumn Header="Port"
                        SelectedItemBinding="{Binding Serial.PortName}"
                        ItemsSource="{Binding DataContext.AvailablePorts,
                                      RelativeSource={RelativeSource AncestorType=Window}}"
                        Width="90" />
                    <DataGridTextColumn Header="Baud" Binding="{Binding Serial.BaudRate}" Width="80" />
                    <DataGridTextColumn Header="Parity" Binding="{Binding Serial.Parity}" Width="70" />
                    <DataGridTextColumn Header="Data bits" Binding="{Binding Serial.DataBits}" Width="70" />
                    <DataGridTextColumn Header="Stop bits" Binding="{Binding Serial.StopBits}" Width="70" />
                    <DataGridTextColumn Header="Timeout ms" Binding="{Binding ResponseTimeoutMs}" Width="90" />
                    <DataGridTextColumn Header="Retries" Binding="{Binding RetryCount}" Width="60" />
                    <DataGridCheckBoxColumn Header="Enabled" Binding="{Binding Enabled}" Width="60" />
                </DataGrid.Columns>
            </DataGrid>

            <DataGrid Grid.Row="2" ItemsSource="{Binding Devices}"
                      SelectedItem="{Binding SelectedDevice}" AutoGenerateColumns="False">
                <DataGrid.Columns>
                    <DataGridTextColumn Header="Name" Binding="{Binding DisplayName}" Width="160" />
                    <DataGridTextColumn Header="Slave id" Binding="{Binding SlaveId}" Width="70" />
                    <DataGridComboBoxColumn Header="Profile"
                        SelectedItemBinding="{Binding ProfileId}"
                        ItemsSource="{Binding DataContext.ProfileIds,
                                      RelativeSource={RelativeSource AncestorType=Window}}"
                        Width="180" />
                    <DataGridCheckBoxColumn Header="Enabled" Binding="{Binding Enabled}" Width="60" />
                </DataGrid.Columns>
            </DataGrid>
        </Grid>
    </DockPanel>
</Window>
```

`src/EsModbus.App/Views/WorkspaceEditorWindow.xaml.cs`:

```csharp
using System.Windows;
using EsModbus.App.ViewModels;

namespace EsModbus.App.Views;

public partial class WorkspaceEditorWindow : Window
{
    public WorkspaceEditorWindow()
    {
        InitializeComponent();
        DataContext = new WorkspaceEditorViewModel(App.Services.Workspaces, App.Services.Profiles);
    }
}
```

- [ ] **Step 4: Write the settings view model and window**

`src/EsModbus.App/ViewModels/SettingsViewModel.cs`:

```csharp
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EsModbus.App.Startup;
using EsModbus.Core.Storage;

namespace EsModbus.App.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettingsStore store;

    [ObservableProperty]
    private bool startWithWindows;

    [ObservableProperty]
    private bool connectOnStartup;

    [ObservableProperty]
    private int trendWindowMinutes;

    [ObservableProperty]
    private int staleAfterSeconds;

    [ObservableProperty]
    private double historianDeadband;

    [ObservableProperty]
    private int heartbeatMinutes;

    [ObservableProperty]
    private string? statusMessage;

    public SettingsViewModel(AppSettingsStore store)
    {
        this.store = store;

        AppSettings settings = store.Load();
        StartWithWindows = settings.StartWithWindows;
        ConnectOnStartup = settings.ConnectOnStartup;
        TrendWindowMinutes = settings.TrendWindowMinutes;
        StaleAfterSeconds = settings.StaleAfterSeconds;
        HistorianDeadband = settings.HistorianDeadband;
        HeartbeatMinutes = settings.HeartbeatMinutes;
    }

    [RelayCommand]
    public void Save()
    {
        AppSettings settings = store.Load();
        settings.StartWithWindows = StartWithWindows;
        settings.ConnectOnStartup = ConnectOnStartup;
        settings.TrendWindowMinutes = TrendWindowMinutes;
        settings.StaleAfterSeconds = StaleAfterSeconds;
        settings.HistorianDeadband = HistorianDeadband;
        settings.HeartbeatMinutes = HeartbeatMinutes;
        store.Save(settings);

        if (StartWithWindows)
        {
            AutostartRegistration.Enable(settings.LastWorkspaceName);
        }
        else
        {
            AutostartRegistration.Disable();
        }

        StatusMessage = "Saved. Trend window and stale timeout apply next time a workspace is opened.";
    }
}
```

`src/EsModbus.App/Views/SettingsWindow.xaml`:

```xml
<Window x:Class="EsModbus.App.Views.SettingsWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="Settings" Height="330" Width="460">
    <DockPanel Margin="10">
        <StatusBar DockPanel.Dock="Bottom">
            <TextBlock Text="{Binding StatusMessage}" />
        </StatusBar>
        <StackPanel>
            <CheckBox Content="Start with Windows" IsChecked="{Binding StartWithWindows}" Margin="0,4" />
            <CheckBox Content="Connect and poll on startup" IsChecked="{Binding ConnectOnStartup}" Margin="0,4" />
            <TextBlock Text="Trend window (minutes)" Margin="0,8,0,0" />
            <TextBox Text="{Binding TrendWindowMinutes}" />
            <TextBlock Text="Mark values stale after (seconds)" Margin="0,8,0,0" />
            <TextBox Text="{Binding StaleAfterSeconds}" />
            <TextBlock Text="Log deadband (0 logs every change)" Margin="0,8,0,0" />
            <TextBox Text="{Binding HistorianDeadband}" />
            <TextBlock Text="Heartbeat interval (minutes)" Margin="0,8,0,0" />
            <TextBox Text="{Binding HeartbeatMinutes}" />
            <Button Content="Save" Command="{Binding SaveCommand}" Margin="0,12,0,0"
                    HorizontalAlignment="Left" Width="90" />
        </StackPanel>
    </DockPanel>
</Window>
```

`src/EsModbus.App/Views/SettingsWindow.xaml.cs`:

```csharp
using System.Windows;
using EsModbus.App.ViewModels;

namespace EsModbus.App.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
        DataContext = new SettingsViewModel(App.Services.Settings);
    }
}
```

- [ ] **Step 5: Add the commands and toolbar entries**

Add to `MainViewModel`:

```csharp
[RelayCommand]
public void OpenWorkspaceEditor()
{
    new Views.WorkspaceEditorWindow
    {
        Owner = System.Windows.Application.Current.MainWindow,
    }.ShowDialog();

    WorkspaceNames.Clear();

    foreach (string name in services.Workspaces.ListNames())
    {
        WorkspaceNames.Add(name);
    }
}

[RelayCommand]
public void OpenSettings() =>
    new Views.SettingsWindow
    {
        Owner = System.Windows.Application.Current.MainWindow,
    }.ShowDialog();
```

Add to the `MainWindow.xaml` toolbar:

```xml
<Button Content="Workspaces…" Command="{Binding OpenWorkspaceEditorCommand}" />
<Button Content="Settings…" Command="{Binding OpenSettingsCommand}" />
```

- [ ] **Step 6: Restore on startup**

Replace `App.OnStartup` in `src/EsModbus.App/App.xaml.cs`:

```csharp
protected override void OnStartup(StartupEventArgs e)
{
    base.OnStartup(e);
    Services = new AppServices();

    var window = new MainWindow();
    var viewModel = (ViewModels.MainViewModel)window.DataContext;

    string? requested = WorkspaceFromArguments(e.Args)
        ?? Services.Settings.Load().LastWorkspaceName;

    if (requested is not null && Services.Workspaces.Exists(requested))
    {
        viewModel.SelectedWorkspaceName = requested;
        viewModel.OpenWorkspaceCommand.Execute(null);

        if (Services.Settings.Load().ConnectOnStartup)
        {
            viewModel.StartCommand.Execute(null);
        }
    }

    window.Show();
}

private static string? WorkspaceFromArguments(string[] args)
{
    for (int i = 0; i < args.Length - 1; i++)
    {
        if (args[i] == "--workspace")
        {
            return args[i + 1];
        }
    }

    return null;
}
```

Remove `StartupUri="MainWindow.xaml"` from `App.xaml`, since the window is now created explicitly.

- [ ] **Step 7: Build and verify manually**

Run: `dotnet build`
Expected: build succeeds.

Run: `dotnet run --project src/EsModbus.App`

Check each of these:
1. **Workspaces… → New → Add channel** lists real COM ports in the Port dropdown, or is empty with no crash when none exist.
2. **Add device** with no channel selected shows `Select a channel first.` rather than throwing.
3. Two devices at the same slave id refuse to save, naming the id.
4. A device whose profile does not exist refuses to save, naming the profile.
5. Saving a valid workspace makes it appear in the main window's dropdown after the editor closes.
6. **Settings… → Start with Windows → Save** creates `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\EsModbus`. Verify with `reg query "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v EsModbus`. Unchecking and saving removes it.
7. Open a workspace, close the application, reopen it: the same workspace loads and, with **Connect on startup** set, polling begins without any clicking. **This is the acceptance criterion for the whole phase.**
8. Run `dotnet run --project src/EsModbus.App -- --workspace demo` and confirm it opens `demo` regardless of what was last used.

- [ ] **Step 8: Commit**

```bash
git add src/EsModbus.App
git commit -m "feat: add workspace editor, settings, autostart and startup restore"
```

---

### Task 25: Repository documentation

**Files:**
- Create: `README.md`
- Create: `CLAUDE.md`

Written last, when the commands and architecture are facts rather than intentions.

- [ ] **Step 1: Write `README.md`**

```markdown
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

Run a single test class:

```powershell
dotnet test --filter PollGroupBuilderTests
```

## Run

```powershell
dotnet run --project src/EsModbus.App
dotnet run --project src/EsModbus.App -- --workspace site-a
```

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
```

- [ ] **Step 2: Write `CLAUDE.md`**

```markdown
# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Commands

```powershell
dotnet build                              # build everything
dotnet test                               # run the whole suite
dotnet test --filter ChannelWorkerTests   # one test class
dotnet run --project src/EsModbus.App     # launch the WPF application
```

No hardware is required for any test. Tests that need a real or virtual serial
port are excluded from the default run and must be invoked deliberately.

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

### Two deliberate constraints

- **Addresses are zero-based PDU offsets** everywhere, including the UI. 40001
  is `0`.
- **`TagAccess`, `Min`, `Max` and `EnumMap` are persisted but not enforced.**
  Phase 1 performs no writes; Phase 2 enforces them. Profiles authored now stay
  valid then.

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

## Persistence

JSON under `%AppData%\EsModbus\`. Every file carries an integer `SchemaVersion`,
currently `1`. Enums serialize as strings. `JsonStore.Write` writes to a sibling
`.tmp` and moves it into place, so a crash mid-write cannot destroy a good file.

A corrupt file must never prevent startup: `ProfileStore.LoadAll` skips it and
records the path in `LastErrors`, and `AppSettingsStore.Load` falls back to
defaults. `ProfileStore.Load` of a named profile does throw, because the caller
asked for that specific one.

## Dependencies

`System.IO.Ports`, `CommunityToolkit.Mvvm`, `ScottPlot.WPF`, plus xUnit in the
test project. Adding another dependency is a decision to raise, not a detail.

## Specs and plans

Design documents live in `docs/superpowers/specs/`, implementation plans in
`docs/superpowers/plans/`. The Phase 1 spec defines phases 2 through 4 as
direction; consult it before extending the engine so seams land where those
phases expect them.
```

- [ ] **Step 3: Verify the documented commands actually work**

Run each command in `README.md` and `CLAUDE.md` exactly as written and confirm
it behaves as documented. A README command that does not run is worse than no
README.

Run: `dotnet build`
Run: `dotnet test`
Run: `dotnet test --filter PollGroupBuilderTests`
Run: `dotnet run --project src/EsModbus.App`

- [ ] **Step 4: Commit**

```bash
git add README.md CLAUDE.md
git commit -m "docs: add README and CLAUDE.md"
```

---

## Phase 1 acceptance

Phase 1 is complete when all of the following hold:

1. `dotnet test` passes with no hardware attached.
2. A technician can import a vendor CSV, correct it in the profile editor, and
   save a working profile.
3. A workspace with two COM ports polls both concurrently, and a fault on one
   does not disturb the other.
4. Unplugging a USB-485 adapter turns its channel `Disconnected`, greys its
   tags, and reconnects by itself once replugged, with no restart and no dialog.
5. Live values, trend, channel health and log all update while polling.
6. `%AppData%\EsModbus\logs\<workspace>\<date>.csv` accumulates rows, with
   heartbeat records proving the application was still running through quiet
   periods.
7. Closing and reopening the application restores the workspace and resumes
   polling without any clicking.
