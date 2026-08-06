# esmodbus Phase 2 — Control Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Let a technician change a value on a live Modbus RTU device — guarded by a policy both the UI and the engine call, verified by reading the value back, and recorded in an append-only audit trail.

**Architecture:** Validation moves out of the WPF view models into `EsModbus.Core.Validation` first, so write policy lands somewhere already covered by tests. `WritePolicy` is one class called twice per write — once by the view model to reject early, once by `ChannelWorker` immediately before the frame is built — because Phase 1's final review found that nearly every serious defect was a check present on one side of a component boundary and absent on the other. `ChannelWorker.RunOnce` gains a capped write queue drained ahead of `scheduler.TakeDue()`, which is the seam Phase 1 documented and deliberately left empty.

**Tech Stack:** .NET 8, C#, WPF, xUnit. No new NuGet packages.

**Spec:** `docs/superpowers/specs/2026-08-05-esmodbus-p2-control-design.md`

## Global Constraints

Every task's requirements implicitly include this section.

- **Target frameworks:** `net8.0` for `EsModbus.Core` and `EsModbus.Core.Tests`; `net8.0-windows` for `EsModbus.App`.
- **`EsModbus.Core` references no WPF type**, and no test opens a real serial port or waits in real time.
- **No new NuGet package.** Permitted set is unchanged: `System.IO.Ports` (pinned 8.0.0), `CommunityToolkit.Mvvm`, `ScottPlot.WPF`, plus xUnit tooling in tests.
- **Do not modify any csproj.** `Directory.Build.props` sets `LangVersion`, `Nullable` and `ImplicitUsings` solution-wide; per-project restatement was removed in Phase 1 and must not return.
- **`dotnet build` must stay at zero warnings.**
- **Locks are plain `object`**, never `System.Threading.Lock` (a .NET 9 runtime type unavailable on `net8.0`).
- **Name comparisons use `StringComparer.OrdinalIgnoreCase`** everywhere — profile ids, tag names, poll-group names. Two Phase 1 defects came from two paths disagreeing on name equality.
- **Events are raised outside locks.** Every Phase 1 class follows this; a subscriber marshalling to the UI thread would otherwise deadlock a worker thread.
- **Addresses are zero-based PDU offsets.** 40001 is `0`.
- **Defaults:** `MaxWritesPerTick` 4; audit files never deleted.
- Test-driven throughout: failing test first, confirm it fails for the right reason, implement, confirm it passes.
- Commit with conventional-commit prefixes, each body ending with:
  `Co-Authored-By: Claude Opus 5 <noreply@anthropic.com>`

## Existing signatures this plan builds on

Read these before writing code — they are current at `main` and must not change:

```csharp
// EsModbus.Core.Values
public static TagSample TagValueDecoder.DecodeRegisters(
    TagDefinition tag, ushort[] registers, int offset, DateTimeOffset timestampUtc);
public static TagSample TagValueDecoder.DecodeBit(
    TagDefinition tag, bool[] bits, int offset, DateTimeOffset timestampUtc);
public readonly record struct TagSample(
    double Value, string? Text, TagQuality Quality, DateTimeOffset TimestampUtc);
public enum TagQuality { Good, Bad, Stale, Uncertain }
public enum TagAccess { ReadOnly, ReadWrite, WriteOnly }

// EsModbus.Core.Protocol
public static byte[] RtuFramer.BuildReadRequest(
    byte slaveId, FunctionCode functionCode, ushort startAddress, ushort quantity);
public static bool RtuFramer.IsExceptionFunctionCode(byte raw);
public static byte[] RtuFramer.ParseReadResponse(
    ReadOnlySpan<byte> frame, byte expectedSlaveId, FunctionCode expectedFunctionCode);
public ushort[] ModbusRtuClient.ReadRegisters(
    byte slaveId, FunctionCode functionCode, ushort startAddress, ushort quantity);
public bool[] ModbusRtuClient.ReadBits(
    byte slaveId, FunctionCode functionCode, ushort startAddress, ushort quantity);

// EsModbus.Core.Engine
public bool ChannelWorker.RunOnce();                 // drains scheduler.TakeDue()
public TagCache EngineHost.Cache { get; }
public IReadOnlyList<ChannelHandle> EngineHost.Channels { get; }
```

`TagDefinition` carries: `Name`, `Description`, `Unit`, `FunctionCode`, `Address`,
`DataType`, `WordOrder`, `BitIndex`, `StringLength`, `Scale`, `Offset`, `Access`,
`Min`, `Max`, `EnumMap`, `PollGroup`.

## File Structure

| Path | Responsibility |
|---|---|
| `src/EsModbus.Core/Validation/ProfileValidator.cs` | Moved from `ProfileEditorViewModel.Validate`, behaviour unchanged |
| `src/EsModbus.Core/Validation/WorkspaceValidator.cs` | Moved from `WorkspaceEditorViewModel.Validate` |
| `src/EsModbus.Core/Validation/WritePolicy.cs` | Access, Min, Max, EnumMap — one rule set, two callers |
| `src/EsModbus.Core/Values/TagValueEncoder.cs` | Inverse of `TagValueDecoder`; picks the function code |
| `src/EsModbus.Core/Protocol/RtuFramer.cs` | + write request builders and response parsers |
| `src/EsModbus.Core/Protocol/ModbusRtuClient.cs` | + FC 05, FC 06, FC 16 transactions |
| `src/EsModbus.Core/Engine/WriteRequest.cs` | Device id, tag, value, correlation id, result |
| `src/EsModbus.Core/Engine/ChannelWorker.cs` | + capped write queue drained before polling |
| `src/EsModbus.Core/Audit/IAuditLog.cs` | The seam |
| `src/EsModbus.Core/Audit/CsvAuditLog.cs` | Own daily file, never mixed with readings |
| `src/EsModbus.App/ViewModels/MainViewModel.cs` | Inline grid editing wired to `EngineHost.Write` |
| `src/EsModbus.App/Views/ConfirmWriteWindow.xaml` | Device, tag, old → new, raw value going out |

---

### Task 1: Move `ProfileValidator` into Core

**Files:**
- Create: `src/EsModbus.Core/Validation/ProfileValidator.cs`
- Modify: `src/EsModbus.App/ViewModels/ProfileEditorViewModel.cs` (delete `Validate`, call the Core one)
- Test: `tests/EsModbus.Core.Tests/Validation/ProfileValidatorTests.cs`

**Interfaces:**
- Consumes: `DeviceProfile`, `TagDefinition`, `PollGroupDefinition`, `TagLayout.RegisterCount` (all existing).
- Produces: `static string? ProfileValidator.Validate(DeviceProfile profile)` — returns a message when invalid, `null` when fit to save.

This is a **behaviour-preserving move**. Read the existing `ProfileEditorViewModel.Validate` and reproduce its rules exactly. Do not add, remove or reword a rule in this task — the tests are written against current behaviour precisely so the move is provably safe. Rule changes belong to Task 3.

The current rules, which you must confirm against the source rather than trust this list:
1. Empty `Id` or `Name` → `"Id and Name are required."`
2. Duplicate tag name, `OrdinalIgnoreCase` → `"Tag name '<name>' is used more than once."`
3. Duplicate poll-group name, `OrdinalIgnoreCase`
4. A tag naming a poll group that does not exist, `OrdinalIgnoreCase`
5. A tag wider than `MaxRegistersPerRequest`
6. `BitIndex` set on a `Float32` or `String` tag
7. `DataType == String && StringLength <= 0`
8. A name containing a `Path.GetInvalidFileNameChars()` character

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Validation/ProfileValidatorTests.cs`:

```csharp
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Validation;
using EsModbus.Core.Values;

namespace EsModbus.Core.Tests.Validation;

public class ProfileValidatorTests
{
    private static DeviceProfile Valid() => new()
    {
        Id = "acme-meter",
        Name = "Acme Meter",
        MaxRegistersPerRequest = 125,
        PollGroups = [new PollGroupDefinition { Name = "default", IntervalMs = 1000 }],
        Tags =
        [
            new TagDefinition
            {
                Name = "voltage",
                Address = 0,
                DataType = ModbusDataType.UInt16,
                PollGroup = "default",
            },
        ],
    };

    [Fact]
    public void AValidProfileReturnsNull()
    {
        Assert.Null(ProfileValidator.Validate(Valid()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AnEmptyIdIsRejected(string id)
    {
        DeviceProfile profile = Valid();
        profile.Id = id;

        Assert.Contains("required", ProfileValidator.Validate(profile));
    }

    [Fact]
    public void AnEmptyNameIsRejected()
    {
        DeviceProfile profile = Valid();
        profile.Name = "";

        Assert.Contains("required", ProfileValidator.Validate(profile));
    }

    [Fact]
    public void DuplicateTagNamesAreRejectedCaseInsensitively()
    {
        DeviceProfile profile = Valid();
        profile.Tags.Add(new TagDefinition
        {
            Name = "VOLTAGE",
            Address = 1,
            PollGroup = "default",
        });

        Assert.Contains("more than once", ProfileValidator.Validate(profile));
    }

    [Fact]
    public void DuplicatePollGroupNamesAreRejectedCaseInsensitively()
    {
        DeviceProfile profile = Valid();
        profile.PollGroups.Add(new PollGroupDefinition { Name = "DEFAULT", IntervalMs = 500 });

        Assert.NotNull(ProfileValidator.Validate(profile));
    }

    [Fact]
    public void ATagNamingAMissingPollGroupIsRejected()
    {
        DeviceProfile profile = Valid();
        profile.Tags[0].PollGroup = "nonexistent";

        Assert.Contains("nonexistent", ProfileValidator.Validate(profile));
    }

    [Fact]
    public void ATagPollGroupMatchingOnlyByCaseIsAccepted()
    {
        DeviceProfile profile = Valid();
        profile.Tags[0].PollGroup = "Default";

        Assert.Null(ProfileValidator.Validate(profile));
    }

    [Fact]
    public void ATagWiderThanTheRequestLimitIsRejected()
    {
        DeviceProfile profile = Valid();
        profile.MaxRegistersPerRequest = 1;
        profile.Tags[0].DataType = ModbusDataType.Float32;

        Assert.Contains("voltage", ProfileValidator.Validate(profile));
    }

    [Theory]
    [InlineData(ModbusDataType.Float32)]
    [InlineData(ModbusDataType.String)]
    public void BitIndexOnAFloatOrStringTagIsRejected(ModbusDataType dataType)
    {
        DeviceProfile profile = Valid();
        profile.Tags[0].DataType = dataType;
        profile.Tags[0].StringLength = 8;
        profile.Tags[0].BitIndex = 3;

        Assert.Contains("voltage", ProfileValidator.Validate(profile));
    }

    [Fact]
    public void AStringTagWithNoLengthIsRejected()
    {
        DeviceProfile profile = Valid();
        profile.Tags[0].DataType = ModbusDataType.String;
        profile.Tags[0].StringLength = 0;

        Assert.NotNull(ProfileValidator.Validate(profile));
    }

    [Fact]
    public void AnIdContainingAPathSeparatorIsRejected()
    {
        DeviceProfile profile = Valid();
        profile.Id = "Line 3 / Bay 2";

        Assert.NotNull(ProfileValidator.Validate(profile));
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --filter ProfileValidatorTests`
Expected: FAIL, `ProfileValidator` does not exist.

- [ ] **Step 3: Move the implementation**

Create `src/EsModbus.Core/Validation/ProfileValidator.cs` as a `public static class` with a `public static string? Validate(DeviceProfile profile)`. Copy the body of `ProfileEditorViewModel.Validate` verbatim, changing only what the move requires (namespace, accessibility). Every message string stays byte-identical — a technician who has learned what a message means should not see it change.

- [ ] **Step 4: Point the view model at it**

In `ProfileEditorViewModel`, delete the private `Validate` method and replace its call site with `ProfileValidator.Validate(profile)`. Add `using EsModbus.Core.Validation;`.

- [ ] **Step 5: Run the tests and the full suite**

Run: `dotnet test --filter ProfileValidatorTests`
Expected: PASS, 12 tests.

Run: `dotnet test`
Expected: PASS, all tests. `dotnet build` at zero warnings.

- [ ] **Step 6: Commit**

```bash
git add src/EsModbus.Core/Validation/ProfileValidator.cs src/EsModbus.App/ViewModels/ProfileEditorViewModel.cs tests/EsModbus.Core.Tests/Validation/ProfileValidatorTests.cs
git commit -m "refactor: move profile validation into Core with tests"
```

---

### Task 2: Move `WorkspaceValidator` into Core

**Files:**
- Create: `src/EsModbus.Core/Validation/WorkspaceValidator.cs`
- Modify: `src/EsModbus.App/ViewModels/WorkspaceEditorViewModel.cs`
- Test: `tests/EsModbus.Core.Tests/Validation/WorkspaceValidatorTests.cs`

**Interfaces:**
- Consumes: `Workspace`, `ChannelConfig`, `DeviceInstance` (existing).
- Produces: `static string? WorkspaceValidator.Validate(Workspace workspace, IEnumerable<string> knownProfileIds)`

Same discipline as Task 1: behaviour-preserving. Read the existing `WorkspaceEditorViewModel.Validate` and reproduce it exactly. The known profile ids come in as a parameter rather than being read from a store, so the validator stays pure and Core-testable.

Current rules to confirm against source:
1. Empty workspace name
2. A name containing a `Path.GetInvalidFileNameChars()` character
3. Two devices at the same slave id on one channel — including slave id 0
4. Duplicate `DeviceInstance.Id` across **all** channels, `OrdinalIgnoreCase`
5. A device naming a profile id not in `knownProfileIds`, `OrdinalIgnoreCase`

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Validation/WorkspaceValidatorTests.cs`:

```csharp
using EsModbus.Core.Transport;
using EsModbus.Core.Validation;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Tests.Validation;

public class WorkspaceValidatorTests
{
    private static readonly string[] KnownProfiles = ["acme-meter"];

    private static Workspace Valid() => new()
    {
        Name = "site-a",
        Channels =
        [
            new ChannelConfig
            {
                Id = "bus-1",
                Serial = new SerialSettings { PortName = "COM3" },
                Devices =
                [
                    new DeviceInstance
                    {
                        Id = "meter-1",
                        DisplayName = "Meter 1",
                        ProfileId = "acme-meter",
                        SlaveId = 1,
                    },
                ],
            },
        ],
    };

    [Fact]
    public void AValidWorkspaceReturnsNull()
    {
        Assert.Null(WorkspaceValidator.Validate(Valid(), KnownProfiles));
    }

    [Fact]
    public void AnEmptyNameIsRejected()
    {
        Workspace workspace = Valid();
        workspace.Name = "";

        Assert.NotNull(WorkspaceValidator.Validate(workspace, KnownProfiles));
    }

    [Fact]
    public void ANameContainingAPathSeparatorIsRejected()
    {
        Workspace workspace = Valid();
        workspace.Name = "Line 3 / Bay 2";

        Assert.NotNull(WorkspaceValidator.Validate(workspace, KnownProfiles));
    }

    [Fact]
    public void TwoDevicesAtTheSameSlaveIdAreRejected()
    {
        Workspace workspace = Valid();
        workspace.Channels[0].Devices.Add(new DeviceInstance
        {
            Id = "meter-2",
            DisplayName = "Meter 2",
            ProfileId = "acme-meter",
            SlaveId = 1,
        });

        Assert.Contains("slave id 1", WorkspaceValidator.Validate(workspace, KnownProfiles));
    }

    [Fact]
    public void TwoDevicesAtSlaveIdZeroAreRejected()
    {
        Workspace workspace = Valid();
        workspace.Channels[0].Devices[0].SlaveId = 0;
        workspace.Channels[0].Devices.Add(new DeviceInstance
        {
            Id = "meter-2",
            DisplayName = "Meter 2",
            ProfileId = "acme-meter",
            SlaveId = 0,
        });

        Assert.Contains("slave id 0", WorkspaceValidator.Validate(workspace, KnownProfiles));
    }

    [Fact]
    public void DuplicateDeviceIdsAcrossChannelsAreRejected()
    {
        Workspace workspace = Valid();
        workspace.Channels.Add(new ChannelConfig
        {
            Id = "bus-2",
            Serial = new SerialSettings { PortName = "COM4" },
            Devices =
            [
                new DeviceInstance
                {
                    Id = "METER-1",
                    DisplayName = "Meter 1 again",
                    ProfileId = "acme-meter",
                    SlaveId = 5,
                },
            ],
        });

        Assert.NotNull(WorkspaceValidator.Validate(workspace, KnownProfiles));
    }

    [Fact]
    public void ADeviceNamingAnUnknownProfileIsRejected()
    {
        Workspace workspace = Valid();
        workspace.Channels[0].Devices[0].ProfileId = "no-such-profile";

        Assert.Contains("no-such-profile", WorkspaceValidator.Validate(workspace, KnownProfiles));
    }

    [Fact]
    public void AProfileIdMatchingOnlyByCaseIsAccepted()
    {
        Workspace workspace = Valid();
        workspace.Channels[0].Devices[0].ProfileId = "Acme-Meter";

        Assert.Null(WorkspaceValidator.Validate(workspace, KnownProfiles));
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --filter WorkspaceValidatorTests`
Expected: FAIL, `WorkspaceValidator` does not exist.

- [ ] **Step 3: Move the implementation**

Create `src/EsModbus.Core/Validation/WorkspaceValidator.cs` with
`public static string? Validate(Workspace workspace, IEnumerable<string> knownProfileIds)`.
Copy the body from the view model verbatim, taking the profile ids from the parameter rather than from `ProfileIds`. Build the known-id set with `StringComparer.OrdinalIgnoreCase`. Messages stay byte-identical.

- [ ] **Step 4: Point the view model at it**

Replace the private method with a call passing `ProfileIds`.

- [ ] **Step 5: Run the tests and the full suite**

Run: `dotnet test --filter WorkspaceValidatorTests`
Expected: PASS, 8 tests.

Run: `dotnet test`
Expected: PASS, all tests.

- [ ] **Step 6: Commit**

```bash
git add src/EsModbus.Core/Validation/WorkspaceValidator.cs src/EsModbus.App/ViewModels/WorkspaceEditorViewModel.cs tests/EsModbus.Core.Tests/Validation/WorkspaceValidatorTests.cs
git commit -m "refactor: move workspace validation into Core with tests"
```

---

### Task 3: `WritePolicy`

**Files:**
- Create: `src/EsModbus.Core/Validation/WritePolicy.cs`
- Test: `tests/EsModbus.Core.Tests/Validation/WritePolicyTests.cs`

**Interfaces:**
- Consumes: `TagDefinition`, `TagAccess`, `ModbusDataType`.
- Produces:
  - `readonly record struct WriteCheck(bool Allowed, string? Reason)` with `static WriteCheck Ok()` and `static WriteCheck Deny(string reason)`
  - `static WriteCheck WritePolicy.Check(TagDefinition tag, double value)`

This is the guardrail between an operator and a live device, and it is called twice per write — by the view model and by `ChannelWorker`. Both callers share this one implementation so they cannot drift.

Rules, in order. The order matters: report the most fundamental objection first, so a `ReadOnly` tag says so rather than complaining about a range.

1. `Access == TagAccess.ReadOnly` → deny, `"Tag '<name>' is read-only."`
2. `DataType == ModbusDataType.String` → deny, `"String tags cannot be written."`
3. `Min` is set and `value < Min` → deny, `"Value <v> is below the minimum <min> for '<name>'."`
4. `Max` is set and `value > Max` → deny, `"Value <v> is above the maximum <max> for '<name>'."`
5. `EnumMap` is non-null and non-empty and `(int)value` is not a key → deny, listing the permitted keys
6. `double.IsNaN(value)` or `double.IsInfinity(value)` → deny, `"Value is not a number."`
7. Otherwise allow

Boundary rule: a value **exactly equal** to `Min` or `Max` is allowed. Limits are inclusive.

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Validation/WritePolicyTests.cs`:

```csharp
using EsModbus.Core.Profiles;
using EsModbus.Core.Validation;
using EsModbus.Core.Values;

namespace EsModbus.Core.Tests.Validation;

public class WritePolicyTests
{
    private static TagDefinition Writable() => new()
    {
        Name = "setpoint",
        DataType = ModbusDataType.Int16,
        Access = TagAccess.ReadWrite,
    };

    [Fact]
    public void AReadWriteTagWithinLimitsIsAllowed()
    {
        Assert.True(WritePolicy.Check(Writable(), 42).Allowed);
    }

    [Fact]
    public void AReadOnlyTagIsDenied()
    {
        TagDefinition tag = Writable();
        tag.Access = TagAccess.ReadOnly;

        WriteCheck check = WritePolicy.Check(tag, 42);

        Assert.False(check.Allowed);
        Assert.Contains("read-only", check.Reason);
    }

    [Fact]
    public void AWriteOnlyTagIsAllowed()
    {
        TagDefinition tag = Writable();
        tag.Access = TagAccess.WriteOnly;

        Assert.True(WritePolicy.Check(tag, 42).Allowed);
    }

    [Fact]
    public void AStringTagIsDenied()
    {
        TagDefinition tag = Writable();
        tag.DataType = ModbusDataType.String;
        tag.StringLength = 8;

        Assert.False(WritePolicy.Check(tag, 1).Allowed);
    }

    [Fact]
    public void AValueBelowTheMinimumIsDenied()
    {
        TagDefinition tag = Writable();
        tag.Min = 10;

        WriteCheck check = WritePolicy.Check(tag, 9.9);

        Assert.False(check.Allowed);
        Assert.Contains("minimum", check.Reason);
    }

    [Fact]
    public void AValueAboveTheMaximumIsDenied()
    {
        TagDefinition tag = Writable();
        tag.Max = 100;

        WriteCheck check = WritePolicy.Check(tag, 100.1);

        Assert.False(check.Allowed);
        Assert.Contains("maximum", check.Reason);
    }

    [Fact]
    public void ValuesExactlyAtTheLimitsAreAllowed()
    {
        TagDefinition tag = Writable();
        tag.Min = 10;
        tag.Max = 100;

        Assert.True(WritePolicy.Check(tag, 10).Allowed);
        Assert.True(WritePolicy.Check(tag, 100).Allowed);
    }

    [Fact]
    public void AMissingLimitDoesNotConstrain()
    {
        TagDefinition tag = Writable();
        tag.Min = null;
        tag.Max = null;

        Assert.True(WritePolicy.Check(tag, -99999).Allowed);
        Assert.True(WritePolicy.Check(tag, 99999).Allowed);
    }

    [Fact]
    public void AValueOutsideTheEnumMapIsDenied()
    {
        TagDefinition tag = Writable();
        tag.EnumMap = new Dictionary<int, string> { [0] = "Off", [1] = "On" };

        WriteCheck check = WritePolicy.Check(tag, 2);

        Assert.False(check.Allowed);
        Assert.Contains("0", check.Reason);
        Assert.Contains("1", check.Reason);
    }

    [Fact]
    public void AValueInsideTheEnumMapIsAllowed()
    {
        TagDefinition tag = Writable();
        tag.EnumMap = new Dictionary<int, string> { [0] = "Off", [1] = "On" };

        Assert.True(WritePolicy.Check(tag, 1).Allowed);
    }

    [Fact]
    public void AnEmptyEnumMapDoesNotConstrain()
    {
        TagDefinition tag = Writable();
        tag.EnumMap = [];

        Assert.True(WritePolicy.Check(tag, 7).Allowed);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void ANonFiniteValueIsDenied(double value)
    {
        Assert.False(WritePolicy.Check(Writable(), value).Allowed);
    }

    [Fact]
    public void ReadOnlyIsReportedBeforeARangeProblem()
    {
        TagDefinition tag = Writable();
        tag.Access = TagAccess.ReadOnly;
        tag.Max = 10;

        Assert.Contains("read-only", WritePolicy.Check(tag, 999).Reason);
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --filter WritePolicyTests`
Expected: FAIL, `WritePolicy` does not exist.

- [ ] **Step 3: Write the implementation**

`src/EsModbus.Core/Validation/WritePolicy.cs`:

```csharp
using System.Globalization;
using EsModbus.Core.Profiles;
using EsModbus.Core.Values;

namespace EsModbus.Core.Validation;

/// <summary>The outcome of a write check. <see cref="Reason"/> is non-null only when denied.</summary>
public readonly record struct WriteCheck(bool Allowed, string? Reason)
{
    public static WriteCheck Ok() => new(true, null);

    public static WriteCheck Deny(string reason) => new(false, reason);
}

/// <summary>
/// The guardrail between an operator and a live device. Called twice per write —
/// by the view model to reject early, and by the channel worker immediately
/// before the frame is built — so the two cannot drift apart.
/// </summary>
public static class WritePolicy
{
    public static WriteCheck Check(TagDefinition tag, double value)
    {
        // Order matters: report the most fundamental objection first, so a
        // read-only tag says so rather than complaining about a range.
        if (tag.Access == TagAccess.ReadOnly)
        {
            return WriteCheck.Deny($"Tag '{tag.Name}' is read-only.");
        }

        if (tag.DataType == ModbusDataType.String)
        {
            return WriteCheck.Deny("String tags cannot be written.");
        }

        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return WriteCheck.Deny("Value is not a number.");
        }

        if (tag.Min is double min && value < min)
        {
            return WriteCheck.Deny(
                $"Value {Format(value)} is below the minimum {Format(min)} for '{tag.Name}'.");
        }

        if (tag.Max is double max && value > max)
        {
            return WriteCheck.Deny(
                $"Value {Format(value)} is above the maximum {Format(max)} for '{tag.Name}'.");
        }

        if (tag.EnumMap is { Count: > 0 } map && !map.ContainsKey((int)value))
        {
            string permitted = string.Join(", ", map.Keys.OrderBy(key => key));
            return WriteCheck.Deny(
                $"Value {Format(value)} is not one of the permitted values for '{tag.Name}': {permitted}.");
        }

        return WriteCheck.Ok();
    }

    private static string Format(double value) =>
        value.ToString("0.###", CultureInfo.CurrentCulture);
}
```

- [ ] **Step 4: Run the tests to verify they pass**

Run: `dotnet test --filter WritePolicyTests`
Expected: PASS, 16 tests.

- [ ] **Step 5: Commit**

```bash
git add src/EsModbus.Core/Validation/WritePolicy.cs tests/EsModbus.Core.Tests/Validation/WritePolicyTests.cs
git commit -m "feat: add write policy enforcing access, range and enum limits"
```

---

### Task 4: `TagValueEncoder`

**Files:**
- Create: `src/EsModbus.Core/Values/TagValueEncoder.cs`
- Test: `tests/EsModbus.Core.Tests/Values/TagValueEncoderTests.cs`

**Interfaces:**
- Consumes: `TagDefinition`, `ModbusDataType`, `WordOrder`, `FunctionCode`, `FunctionCodeExtensions.IsBitFunction`, `TagLayout.RegisterCount`.
- Produces:
  - `readonly record struct EncodedWrite(FunctionCode FunctionCode, ushort Address, ushort[] Registers, bool CoilValue, string RawDisplay)`
  - `static EncodedWrite TagValueEncoder.Encode(TagDefinition tag, double value)`
  - `static bool TagValueEncoder.RequiresReadModifyWrite(TagDefinition tag)`
  - `static ushort TagValueEncoder.ApplyBit(ushort currentRegister, int bitIndex, bool set)`

The exact inverse of Phase 1's `TagValueDecoder`. The two must stay symmetric: anything encoded then decoded returns the value that went in, which the round-trip test pins.

**Function code selection**, driven by the tag:

| Tag shape | Function code |
|---|---|
| `Bool` on a coil function | FC 05 `WriteSingleCoil` |
| One register (`Int16`, `UInt16`) | FC 06 `WriteSingleRegister` |
| Two registers (`Int32`, `UInt32`, `Float32`) | FC 16 `WriteMultipleRegisters` |

FC 16 is used **only** where a tag genuinely spans two registers — some older devices implement FC 06 but not FC 16, so a single-register write must never be widened for uniformity.

**Encoding order**, reversing the decode chain: apply `(value - Offset) / Scale`; for **integer** types round to nearest away from zero; for `Float32` do **not** round, because the register pair carries an IEEE-754 float and rounding would destroy the precision the format exists to keep; reinterpret per `DataType`; split 32-bit values across two registers honouring `WordOrder`.

`RawDisplay` carries what actually goes on the wire, for the confirmation dialog. An operator entering 23.75 at `Scale = 0.1` sees `238`, not `237.5`.

`BitIndex` tags are **not** encoded here. `RequiresReadModifyWrite` returns true for them, and `ChannelWorker` (Task 7) reads the register, calls `ApplyBit`, and writes the whole register back.

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Values/TagValueEncoderTests.cs`:

```csharp
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Values;

namespace EsModbus.Core.Tests.Values;

public class TagValueEncoderTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch;

    private static TagDefinition Tag(
        ModbusDataType dataType,
        FunctionCode functionCode = FunctionCode.ReadHoldingRegisters,
        double scale = 1.0,
        double offset = 0.0,
        WordOrder wordOrder = WordOrder.HighWordFirst) =>
        new()
        {
            Name = "t",
            Address = 10,
            DataType = dataType,
            FunctionCode = functionCode,
            Scale = scale,
            Offset = offset,
            WordOrder = wordOrder,
            Access = TagAccess.ReadWrite,
        };

    [Fact]
    public void ACoilTagEncodesAsWriteSingleCoil()
    {
        EncodedWrite encoded = TagValueEncoder.Encode(
            Tag(ModbusDataType.Bool, FunctionCode.ReadCoils), 1);

        Assert.Equal(FunctionCode.WriteSingleCoil, encoded.FunctionCode);
        Assert.Equal(10, encoded.Address);
        Assert.True(encoded.CoilValue);
    }

    [Fact]
    public void ACoilTagEncodesZeroAsOff()
    {
        Assert.False(TagValueEncoder
            .Encode(Tag(ModbusDataType.Bool, FunctionCode.ReadCoils), 0).CoilValue);
    }

    [Fact]
    public void ASingleRegisterTagEncodesAsWriteSingleRegister()
    {
        EncodedWrite encoded = TagValueEncoder.Encode(Tag(ModbusDataType.UInt16), 1234);

        Assert.Equal(FunctionCode.WriteSingleRegister, encoded.FunctionCode);
        Assert.Equal([(ushort)1234], encoded.Registers);
    }

    [Fact]
    public void ATwoRegisterTagEncodesAsWriteMultipleRegisters()
    {
        EncodedWrite encoded = TagValueEncoder.Encode(Tag(ModbusDataType.UInt32), 0x00010002);

        Assert.Equal(FunctionCode.WriteMultipleRegisters, encoded.FunctionCode);
        Assert.Equal([(ushort)0x0001, (ushort)0x0002], encoded.Registers);
    }

    [Fact]
    public void LowWordFirstSwapsTheRegisterOrder()
    {
        EncodedWrite encoded = TagValueEncoder.Encode(
            Tag(ModbusDataType.UInt32, wordOrder: WordOrder.LowWordFirst), 0x00010002);

        Assert.Equal([(ushort)0x0002, (ushort)0x0001], encoded.Registers);
    }

    [Fact]
    public void ScaleAndOffsetAreReversed()
    {
        // Decode is raw * 0.01 - 5.0, so 7.34 must encode back to 1234.
        EncodedWrite encoded = TagValueEncoder.Encode(
            Tag(ModbusDataType.Int16, scale: 0.01, offset: -5.0), 7.34);

        Assert.Equal([(ushort)1234], encoded.Registers);
    }

    [Fact]
    public void AValueThatDoesNotDivideEvenlyRoundsToNearest()
    {
        // 23.75 / 0.1 is 237.5, which rounds away from zero to 238.
        EncodedWrite encoded = TagValueEncoder.Encode(
            Tag(ModbusDataType.UInt16, scale: 0.1), 23.75);

        Assert.Equal([(ushort)238], encoded.Registers);
        Assert.Equal("238", encoded.RawDisplay);
    }

    [Fact]
    public void ANegativeValueEncodesAsTwosComplement()
    {
        Assert.Equal(
            [(ushort)0xFFFF],
            TagValueEncoder.Encode(Tag(ModbusDataType.Int16), -1).Registers);
    }

    [Fact]
    public void Float32EncodesIeee754WithoutRounding()
    {
        // 50.5f is 0x424A0000.
        EncodedWrite encoded = TagValueEncoder.Encode(Tag(ModbusDataType.Float32), 50.5);

        Assert.Equal([(ushort)0x424A, (ushort)0x0000], encoded.Registers);
    }

    [Fact]
    public void EncodeThenDecodeRoundTripsForEveryNumericType()
    {
        (ModbusDataType Type, double Value)[] cases =
        [
            (ModbusDataType.Int16, -1234),
            (ModbusDataType.UInt16, 4321),
            (ModbusDataType.Int32, -70000),
            (ModbusDataType.UInt32, 300000),
            (ModbusDataType.Float32, 12.5),
        ];

        foreach ((ModbusDataType type, double value) in cases)
        {
            TagDefinition tag = Tag(type);
            EncodedWrite encoded = TagValueEncoder.Encode(tag, value);
            TagSample decoded = TagValueDecoder.DecodeRegisters(tag, encoded.Registers, 0, At);

            Assert.Equal(value, decoded.Value, 3);
        }
    }

    [Fact]
    public void EncodeThenDecodeRoundTripsWithScaleAndOffset()
    {
        TagDefinition tag = Tag(ModbusDataType.Int16, scale: 0.1, offset: -20.0);

        EncodedWrite encoded = TagValueEncoder.Encode(tag, 15.3);
        TagSample decoded = TagValueDecoder.DecodeRegisters(tag, encoded.Registers, 0, At);

        Assert.Equal(15.3, decoded.Value, 3);
    }

    [Fact]
    public void RequiresReadModifyWriteIsTrueOnlyForBitIndexTags()
    {
        TagDefinition plain = Tag(ModbusDataType.UInt16);
        TagDefinition bit = Tag(ModbusDataType.UInt16);
        bit.BitIndex = 3;

        Assert.False(TagValueEncoder.RequiresReadModifyWrite(plain));
        Assert.True(TagValueEncoder.RequiresReadModifyWrite(bit));
    }

    [Fact]
    public void ApplyBitSetsAndClearsWithoutDisturbingOtherBits()
    {
        Assert.Equal((ushort)0b1011, TagValueEncoder.ApplyBit(0b0011, 3, set: true));
        Assert.Equal((ushort)0b0011, TagValueEncoder.ApplyBit(0b1011, 3, set: false));
        Assert.Equal((ushort)0b1011, TagValueEncoder.ApplyBit(0b1011, 3, set: true));
    }

    [Fact]
    public void EncodingAStringTagThrows()
    {
        TagDefinition tag = Tag(ModbusDataType.String);
        tag.StringLength = 8;

        Assert.Throws<ArgumentOutOfRangeException>(() => TagValueEncoder.Encode(tag, 1));
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --filter TagValueEncoderTests`
Expected: FAIL, `TagValueEncoder` does not exist.

- [ ] **Step 3: Write the implementation**

`src/EsModbus.Core/Values/TagValueEncoder.cs`:

```csharp
using System.Globalization;
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;

namespace EsModbus.Core.Values;

/// <summary>What will actually go on the wire for one write.</summary>
public readonly record struct EncodedWrite(
    FunctionCode FunctionCode,
    ushort Address,
    ushort[] Registers,
    bool CoilValue,
    string RawDisplay);

/// <summary>
/// The exact inverse of <see cref="TagValueDecoder"/>. Anything encoded then
/// decoded must return the value that went in; the round-trip tests pin that.
/// </summary>
public static class TagValueEncoder
{
    /// <summary>A bit tag addresses one bit of a shared register, so it needs a read first.</summary>
    public static bool RequiresReadModifyWrite(TagDefinition tag) => tag.BitIndex is not null;

    public static ushort ApplyBit(ushort currentRegister, int bitIndex, bool set) =>
        set
            ? (ushort)(currentRegister | (1 << bitIndex))
            : (ushort)(currentRegister & ~(1 << bitIndex));

    public static EncodedWrite Encode(TagDefinition tag, double value)
    {
        if (tag.DataType == ModbusDataType.String)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tag), tag.DataType, "String tags cannot be written.");
        }

        double scaled = (value - tag.Offset) / tag.Scale;

        if (tag.FunctionCode.IsBitFunction() && tag.DataType == ModbusDataType.Bool)
        {
            bool on = scaled != 0;
            return new EncodedWrite(
                FunctionCode.WriteSingleCoil, tag.Address, [], on, on ? "1" : "0");
        }

        return TagLayout.RegisterCount(tag) == 2
            ? EncodeTwoRegisters(tag, scaled)
            : EncodeOneRegister(tag, scaled);
    }

    private static EncodedWrite EncodeOneRegister(TagDefinition tag, double scaled)
    {
        // Integer registers round rather than truncate, so 237.5 becomes 238 —
        // and RawDisplay tells the operator so before they confirm.
        long rounded = (long)Math.Round(scaled, MidpointRounding.AwayFromZero);

        ushort register = tag.DataType == ModbusDataType.Int16
            ? unchecked((ushort)(short)rounded)
            : unchecked((ushort)rounded);

        return new EncodedWrite(
            FunctionCode.WriteSingleRegister,
            tag.Address,
            [register],
            false,
            register.ToString(CultureInfo.InvariantCulture));
    }

    private static EncodedWrite EncodeTwoRegisters(TagDefinition tag, double scaled)
    {
        uint bits;
        string display;

        if (tag.DataType == ModbusDataType.Float32)
        {
            // No rounding here: the register pair carries an IEEE-754 float, and
            // rounding would destroy the precision the format exists to keep.
            float single = (float)scaled;
            bits = BitConverter.SingleToUInt32Bits(single);
            display = single.ToString("R", CultureInfo.InvariantCulture);
        }
        else
        {
            long rounded = (long)Math.Round(scaled, MidpointRounding.AwayFromZero);
            bits = tag.DataType == ModbusDataType.Int32
                ? unchecked((uint)(int)rounded)
                : unchecked((uint)rounded);
            display = rounded.ToString(CultureInfo.InvariantCulture);
        }

        ushort high = (ushort)(bits >> 16);
        ushort low = (ushort)(bits & 0xFFFF);

        ushort[] registers = tag.WordOrder == WordOrder.HighWordFirst
            ? [high, low]
            : [low, high];

        return new EncodedWrite(
            FunctionCode.WriteMultipleRegisters, tag.Address, registers, false, display);
    }
}
```

- [ ] **Step 4: Run the tests to verify they pass**

Run: `dotnet test --filter TagValueEncoderTests`
Expected: PASS, 15 tests.

- [ ] **Step 5: Run the full suite**

Run: `dotnet test`
Expected: PASS, all tests. Build at zero warnings.

- [ ] **Step 6: Commit**

```bash
git add src/EsModbus.Core/Values/TagValueEncoder.cs tests/EsModbus.Core.Tests/Values/TagValueEncoderTests.cs
git commit -m "feat: encode engineering values back into register writes"
```

---

### Task 5: Write transactions — FC 05, FC 06, FC 16

**Files:**
- Modify: `src/EsModbus.Core/Protocol/RtuFramer.cs`
- Modify: `src/EsModbus.Core/Protocol/ModbusRtuClient.cs`
- Test: `tests/EsModbus.Core.Tests/Protocol/RtuFramerWriteTests.cs`
- Test: `tests/EsModbus.Core.Tests/Protocol/ModbusRtuClientWriteTests.cs`

**Interfaces:**
- Consumes: `ModbusCrc`, `FunctionCode`, the protocol exceptions, `ISerialTransport`, `FakeSerialTransport`.
- Produces, on `RtuFramer`:
  - `static byte[] BuildWriteSingleCoilRequest(byte slaveId, ushort address, bool on)`
  - `static byte[] BuildWriteSingleRegisterRequest(byte slaveId, ushort address, ushort value)`
  - `static byte[] BuildWriteMultipleRegistersRequest(byte slaveId, ushort address, ushort[] registers)`
  - `static void ParseWriteResponse(ReadOnlySpan<byte> frame, byte expectedSlaveId, FunctionCode expectedFunctionCode, ushort expectedAddress)`
- Produces, on `ModbusRtuClient`:
  - `void WriteSingleCoil(byte slaveId, ushort address, bool on)`
  - `void WriteSingleRegister(byte slaveId, ushort address, ushort value)`
  - `void WriteMultipleRegisters(byte slaveId, ushort address, ushort[] registers)`

**Frame shapes.** A write response is a fixed 8 bytes, unlike a read response whose length depends on a byte count:

| Code | Request | Response |
|---|---|---|
| FC 05 | slave, 0x05, addr(2), 0xFF00 on / 0x0000 off, CRC | echoes the request exactly |
| FC 06 | slave, 0x06, addr(2), value(2), CRC | echoes the request exactly |
| FC 16 | slave, 0x10, addr(2), qty(2), byteCount(1), data(2×qty), CRC | slave, 0x10, addr(2), qty(2), CRC |

`ParseWriteResponse` validates CRC first, then the exception flag, then slave id, function code, and the echoed address. **Checking the echoed address matters**: a slave answering about a different register than the one written is a bus or addressing fault, and silently accepting it would report a write as successful that went somewhere else.

An exception response is 5 bytes as usual, so `Transact` reads the 3-byte header, branches on the exception flag, then reads either 2 more bytes or 5 more.

- [ ] **Step 1: Write the failing framer tests**

`tests/EsModbus.Core.Tests/Protocol/RtuFramerWriteTests.cs`:

```csharp
using EsModbus.Core.Protocol;

namespace EsModbus.Core.Tests.Protocol;

public class RtuFramerWriteTests
{
    [Fact]
    public void WriteSingleCoilOnUsesFf00()
    {
        byte[] frame = RtuFramer.BuildWriteSingleCoilRequest(0x11, 0x00AC, on: true);

        Assert.Equal(
            ModbusCrc.Append([0x11, 0x05, 0x00, 0xAC, 0xFF, 0x00]),
            frame);
    }

    [Fact]
    public void WriteSingleCoilOffUsesZeros()
    {
        byte[] frame = RtuFramer.BuildWriteSingleCoilRequest(0x11, 0x00AC, on: false);

        Assert.Equal(
            ModbusCrc.Append([0x11, 0x05, 0x00, 0xAC, 0x00, 0x00]),
            frame);
    }

    [Fact]
    public void WriteSingleRegisterCarriesTheValueBigEndian()
    {
        byte[] frame = RtuFramer.BuildWriteSingleRegisterRequest(0x11, 0x0001, 0x0003);

        Assert.Equal(
            ModbusCrc.Append([0x11, 0x06, 0x00, 0x01, 0x00, 0x03]),
            frame);
    }

    [Fact]
    public void WriteMultipleRegistersCarriesQuantityAndByteCount()
    {
        byte[] frame = RtuFramer.BuildWriteMultipleRegistersRequest(
            0x11, 0x0001, [0x000A, 0x0102]);

        Assert.Equal(
            ModbusCrc.Append([0x11, 0x10, 0x00, 0x01, 0x00, 0x02, 0x04, 0x00, 0x0A, 0x01, 0x02]),
            frame);
    }

    [Fact]
    public void WriteMultipleRegistersRejectsAnEmptyArray()
    {
        Assert.Throws<ArgumentException>(
            () => RtuFramer.BuildWriteMultipleRegistersRequest(0x11, 0, []));
    }

    [Fact]
    public void ParseWriteResponseAcceptsAValidEcho()
    {
        byte[] frame = ModbusCrc.Append([0x11, 0x06, 0x00, 0x01, 0x00, 0x03]);

        RtuFramer.ParseWriteResponse(frame, 0x11, FunctionCode.WriteSingleRegister, 0x0001);
    }

    [Fact]
    public void ParseWriteResponseThrowsOnBadCrc()
    {
        byte[] frame = ModbusCrc.Append([0x11, 0x06, 0x00, 0x01, 0x00, 0x03]);
        frame[^1] ^= 0xFF;

        Assert.Throws<ModbusCrcException>(() =>
            RtuFramer.ParseWriteResponse(frame, 0x11, FunctionCode.WriteSingleRegister, 0x0001));
    }

    [Fact]
    public void ParseWriteResponseSurfacesAnExceptionResponse()
    {
        byte[] frame = ModbusCrc.Append([0x11, 0x86, 0x02]);

        var error = Assert.Throws<ModbusExceptionResponseException>(() =>
            RtuFramer.ParseWriteResponse(frame, 0x11, FunctionCode.WriteSingleRegister, 0x0001));

        Assert.Equal(ModbusExceptionCode.IllegalDataAddress, error.Code);
    }

    [Fact]
    public void ParseWriteResponseThrowsWhenTheEchoedAddressDiffers()
    {
        byte[] frame = ModbusCrc.Append([0x11, 0x06, 0x00, 0x09, 0x00, 0x03]);

        Assert.Throws<ModbusFramingException>(() =>
            RtuFramer.ParseWriteResponse(frame, 0x11, FunctionCode.WriteSingleRegister, 0x0001));
    }

    [Fact]
    public void ParseWriteResponseThrowsWhenTheSlaveIdDiffers()
    {
        byte[] frame = ModbusCrc.Append([0x12, 0x06, 0x00, 0x01, 0x00, 0x03]);

        Assert.Throws<ModbusFramingException>(() =>
            RtuFramer.ParseWriteResponse(frame, 0x11, FunctionCode.WriteSingleRegister, 0x0001));
    }

    [Fact]
    public void ParseWriteResponseThrowsWhenTheFunctionCodeDiffers()
    {
        byte[] frame = ModbusCrc.Append([0x11, 0x05, 0x00, 0x01, 0x00, 0x03]);

        Assert.Throws<ModbusFramingException>(() =>
            RtuFramer.ParseWriteResponse(frame, 0x11, FunctionCode.WriteSingleRegister, 0x0001));
    }
}
```

- [ ] **Step 2: Run them to verify they fail**

Run: `dotnet test --filter RtuFramerWriteTests`
Expected: FAIL, the builders do not exist.

- [ ] **Step 3: Add the framer methods**

Append to `src/EsModbus.Core/Protocol/RtuFramer.cs`, inside the existing class:

```csharp
    public static byte[] BuildWriteSingleCoilRequest(byte slaveId, ushort address, bool on)
    {
        Span<byte> payload = stackalloc byte[6];
        payload[0] = slaveId;
        payload[1] = (byte)FunctionCode.WriteSingleCoil;
        BinaryPrimitives.WriteUInt16BigEndian(payload[2..4], address);
        // The protocol encodes a coil as 0xFF00 for on and 0x0000 for off;
        // any other value is undefined.
        BinaryPrimitives.WriteUInt16BigEndian(payload[4..6], on ? (ushort)0xFF00 : (ushort)0x0000);

        return ModbusCrc.Append(payload);
    }

    public static byte[] BuildWriteSingleRegisterRequest(byte slaveId, ushort address, ushort value)
    {
        Span<byte> payload = stackalloc byte[6];
        payload[0] = slaveId;
        payload[1] = (byte)FunctionCode.WriteSingleRegister;
        BinaryPrimitives.WriteUInt16BigEndian(payload[2..4], address);
        BinaryPrimitives.WriteUInt16BigEndian(payload[4..6], value);

        return ModbusCrc.Append(payload);
    }

    public static byte[] BuildWriteMultipleRegistersRequest(
        byte slaveId,
        ushort address,
        ushort[] registers)
    {
        if (registers.Length == 0)
        {
            throw new ArgumentException("At least one register is required.", nameof(registers));
        }

        byte byteCount = (byte)(registers.Length * 2);
        byte[] payload = new byte[7 + byteCount];
        payload[0] = slaveId;
        payload[1] = (byte)FunctionCode.WriteMultipleRegisters;
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(2, 2), address);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(4, 2), (ushort)registers.Length);
        payload[6] = byteCount;

        for (int i = 0; i < registers.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(7 + (i * 2), 2), registers[i]);
        }

        return ModbusCrc.Append(payload);
    }

    /// <summary>
    /// Validates a write response. Throws on any fault; returns silently on success.
    /// The echoed address is checked because a slave answering about a different
    /// register than the one written is an addressing fault, and accepting it
    /// would report a write as successful that landed somewhere else.
    /// </summary>
    public static void ParseWriteResponse(
        ReadOnlySpan<byte> frame,
        byte expectedSlaveId,
        FunctionCode expectedFunctionCode,
        ushort expectedAddress)
    {
        if (frame.Length < 5)
        {
            throw new ModbusFramingException(
                $"Write response frame is {frame.Length} bytes, too short to be valid.");
        }

        if (!ModbusCrc.IsValid(frame))
        {
            throw new ModbusCrcException("Write response CRC did not match.");
        }

        if (frame[0] != expectedSlaveId)
        {
            throw new ModbusFramingException(
                $"Write response came from slave {frame[0]}, expected {expectedSlaveId}.");
        }

        if (IsExceptionFunctionCode(frame[1]))
        {
            throw new ModbusExceptionResponseException((ModbusExceptionCode)frame[2]);
        }

        if (frame[1] != (byte)expectedFunctionCode)
        {
            throw new ModbusFramingException(
                $"Write response function code was 0x{frame[1]:X2}, " +
                $"expected 0x{(byte)expectedFunctionCode:X2}.");
        }

        if (frame.Length < 8)
        {
            throw new ModbusFramingException(
                $"Write response frame is {frame.Length} bytes, expected 8.");
        }

        ushort echoedAddress = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(2, 2));

        if (echoedAddress != expectedAddress)
        {
            throw new ModbusFramingException(
                $"Write response echoed address {echoedAddress}, expected {expectedAddress}.");
        }
    }
```

- [ ] **Step 4: Run the framer tests**

Run: `dotnet test --filter RtuFramerWriteTests`
Expected: PASS, 11 tests.

- [ ] **Step 5: Write the failing client tests**

`tests/EsModbus.Core.Tests/Protocol/ModbusRtuClientWriteTests.cs`:

```csharp
using EsModbus.Core.Protocol;
using EsModbus.Core.Tests.Transport;

namespace EsModbus.Core.Tests.Protocol;

public class ModbusRtuClientWriteTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(50);

    private static ModbusRtuClient CreateClient(FakeSerialTransport transport)
    {
        transport.Open();
        return new ModbusRtuClient(transport, Timeout);
    }

    [Fact]
    public void WriteSingleRegisterSendsTheCorrectFrame()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x11, 0x06, 0x00, 0x01, 0x00, 0x03]));
        ModbusRtuClient client = CreateClient(transport);

        client.WriteSingleRegister(0x11, 0x0001, 0x0003);

        Assert.Equal(
            RtuFramer.BuildWriteSingleRegisterRequest(0x11, 0x0001, 0x0003),
            Assert.Single(transport.Written));
    }

    [Fact]
    public void WriteSingleCoilSendsTheCorrectFrame()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x11, 0x05, 0x00, 0xAC, 0xFF, 0x00]));
        ModbusRtuClient client = CreateClient(transport);

        client.WriteSingleCoil(0x11, 0x00AC, on: true);

        Assert.Equal(
            RtuFramer.BuildWriteSingleCoilRequest(0x11, 0x00AC, on: true),
            Assert.Single(transport.Written));
    }

    [Fact]
    public void WriteMultipleRegistersSendsTheCorrectFrame()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x11, 0x10, 0x00, 0x01, 0x00, 0x02]));
        ModbusRtuClient client = CreateClient(transport);

        client.WriteMultipleRegisters(0x11, 0x0001, [0x000A, 0x0102]);

        Assert.Equal(
            RtuFramer.BuildWriteMultipleRegistersRequest(0x11, 0x0001, [0x000A, 0x0102]),
            Assert.Single(transport.Written));
    }

    [Fact]
    public void AWriteSurfacesAnExceptionResponse()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x11, 0x86, 0x02]));
        ModbusRtuClient client = CreateClient(transport);

        var error = Assert.Throws<ModbusExceptionResponseException>(
            () => client.WriteSingleRegister(0x11, 0x0001, 0x0003));

        Assert.Equal(ModbusExceptionCode.IllegalDataAddress, error.Code);
    }

    [Fact]
    public void AWriteThrowsTimeoutWhenNothingArrives()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueTimeout();
        ModbusRtuClient client = CreateClient(transport);

        Assert.Throws<ModbusTimeoutException>(
            () => client.WriteSingleRegister(0x11, 0x0001, 0x0003));
    }

    [Fact]
    public void AWriteThrowsTimeoutOnATruncatedEcho()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse([0x11, 0x06, 0x00, 0x01]);
        ModbusRtuClient client = CreateClient(transport);

        Assert.Throws<ModbusTimeoutException>(
            () => client.WriteSingleRegister(0x11, 0x0001, 0x0003));
    }

    [Fact]
    public void AWriteRejectsAnEchoForADifferentAddress()
    {
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x11, 0x06, 0x00, 0x09, 0x00, 0x03]));
        ModbusRtuClient client = CreateClient(transport);

        Assert.Throws<ModbusFramingException>(
            () => client.WriteSingleRegister(0x11, 0x0001, 0x0003));
    }
}
```

- [ ] **Step 6: Run them to verify they fail**

Run: `dotnet test --filter ModbusRtuClientWriteTests`
Expected: FAIL, the write methods do not exist.

- [ ] **Step 7: Add the client methods**

Append to `src/EsModbus.Core/Protocol/ModbusRtuClient.cs`, inside the existing class:

```csharp
    private const int WriteResponseLength = 8;

    public void WriteSingleCoil(byte slaveId, ushort address, bool on) =>
        WriteTransact(
            RtuFramer.BuildWriteSingleCoilRequest(slaveId, address, on),
            slaveId,
            FunctionCode.WriteSingleCoil,
            address);

    public void WriteSingleRegister(byte slaveId, ushort address, ushort value) =>
        WriteTransact(
            RtuFramer.BuildWriteSingleRegisterRequest(slaveId, address, value),
            slaveId,
            FunctionCode.WriteSingleRegister,
            address);

    public void WriteMultipleRegisters(byte slaveId, ushort address, ushort[] registers) =>
        WriteTransact(
            RtuFramer.BuildWriteMultipleRegistersRequest(slaveId, address, registers),
            slaveId,
            FunctionCode.WriteMultipleRegisters,
            address);

    private void WriteTransact(
        byte[] request,
        byte slaveId,
        FunctionCode functionCode,
        ushort address)
    {
        transport.DiscardBuffers();
        transport.Write(request);

        // A write response is a fixed 8 bytes, but an exception response is 5,
        // so the header decides how much more to read — same shape as a read.
        byte[] header = ReadExactly(HeaderLength);

        byte[] rest = RtuFramer.IsExceptionFunctionCode(header[1])
            ? ReadExactly(ExceptionFrameLength - HeaderLength)
            : ReadExactly(WriteResponseLength - HeaderLength);

        RtuFramer.ParseWriteResponse([.. header, .. rest], slaveId, functionCode, address);
    }
```

- [ ] **Step 8: Run the client tests and the full suite**

Run: `dotnet test --filter ModbusRtuClientWriteTests`
Expected: PASS, 7 tests.

Run: `dotnet test`
Expected: PASS, all tests. Build at zero warnings.

- [ ] **Step 9: Commit**

```bash
git add src/EsModbus.Core/Protocol tests/EsModbus.Core.Tests/Protocol
git commit -m "feat: add Modbus write transactions for FC 05, 06 and 16"
```

---

### Task 6: `WriteRequest` and the capped write queue

**Files:**
- Create: `src/EsModbus.Core/Engine/WriteRequest.cs`
- Modify: `src/EsModbus.Core/Engine/ChannelWorker.cs`
- Test: `tests/EsModbus.Core.Tests/Engine/ChannelWorkerWriteQueueTests.cs`

**Interfaces:**
- Consumes: `TagDefinition`, `DeviceInstance`, `TagKey`, `ChannelWorker.RunOnce`.
- Produces:
  - `enum WriteOutcome { Written, Rejected, Failed }`
  - `sealed class WriteRequest` — `Guid Id`, `string DeviceInstanceId`, `TagDefinition Tag`, `double Value`, `DateTimeOffset EnqueuedUtc`
  - `void ChannelWorker.EnqueueWrite(WriteRequest request)`
  - `int ChannelWorker.PendingWriteCount { get; }`
  - `const int ChannelWorker.MaxWritesPerTick = 4`

This task adds the queue and proves it drains ahead of polling and cannot starve it. **Execution semantics — read-back, `WriteOnly`, bit writes — are Task 7.** For this task a drained write simply calls the client and records nothing; Task 7 adds the rest.

Two properties this task exists to pin:

**Writes drain before `scheduler.TakeDue()`.** An operator pressing send should not wait behind a poll cycle. `RunOnce` drains up to `MaxWritesPerTick` writes, then polls in the same tick.

**The cap is real.** Enqueue more than the cap and polling must still happen in that same tick. Without this an operator holding a key down stops the bus reading anything.

The queue is a `Queue<WriteRequest>` guarded by a plain `object` lock, because `EnqueueWrite` is called from the UI thread while the worker thread drains.

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Engine/ChannelWorkerWriteQueueTests.cs`:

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

public class ChannelWorkerWriteQueueTests
{
    private static TagDefinition WritableTag() => new()
    {
        Name = "setpoint",
        Address = 0,
        DataType = ModbusDataType.UInt16,
        FunctionCode = FunctionCode.ReadHoldingRegisters,
        Access = TagAccess.ReadWrite,
        PollGroup = "default",
    };

    private static DeviceProfile Profile() => new()
    {
        Id = "p",
        Name = "P",
        PollGroups = [new PollGroupDefinition { Name = "default", IntervalMs = 1000 }],
        Tags = [WritableTag()],
    };

    private static ChannelConfig Config() => new()
    {
        Id = "bus-1",
        Serial = new SerialSettings { PortName = "COM9" },
        RetryCount = 1,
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

        public ChannelWorker Create() => new(
            Config(),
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

    /// <summary>Echo for a WriteSingleRegister of value 5 at address 0, slave 1.</summary>
    private static byte[] WriteEcho(ushort value) =>
        ModbusCrc.Append([0x01, 0x06, 0x00, 0x00, (byte)(value >> 8), (byte)(value & 0xFF)]);

    private static byte[] ReadEcho(ushort value) =>
        ModbusCrc.Append([0x01, 0x03, 0x02, (byte)(value >> 8), (byte)(value & 0xFF)]);

    private static WriteRequest Request(double value) =>
        new()
        {
            DeviceInstanceId = "meter-1",
            Tag = WritableTag(),
            Value = value,
            EnqueuedUtc = DateTimeOffset.UnixEpoch,
        };

    [Fact]
    public void AnEnqueuedWriteIsCounted()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create();

        worker.EnqueueWrite(Request(5));

        Assert.Equal(1, worker.PendingWriteCount);
    }

    [Fact]
    public void AWriteIsSentAheadOfThePoll()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create();
        worker.RunOnce(); // connect
        worker.EnqueueWrite(Request(5));
        harness.Transports[0].EnqueueResponse(WriteEcho(5));
        harness.Transports[0].EnqueueResponse(ReadEcho(5));
        harness.Transports[0].EnqueueResponse(ReadEcho(5));

        worker.RunOnce();

        // The first frame on the wire is the write (FC 06), not the poll (FC 03).
        Assert.Equal(0x06, harness.Transports[0].Written[0][1]);
    }

    [Fact]
    public void TheQueueDrainsAtMostMaxWritesPerTick()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create();
        worker.RunOnce();

        for (int i = 0; i < ChannelWorker.MaxWritesPerTick + 3; i++)
        {
            worker.EnqueueWrite(Request(i));
        }

        for (int i = 0; i < 40; i++)
        {
            harness.Transports[0].EnqueueResponse(WriteEcho(0));
        }

        worker.RunOnce();

        Assert.Equal(3, worker.PendingWriteCount);
    }

    [Fact]
    public void PollingStillHappensInATickThatDrainsAFullQueue()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create();
        worker.RunOnce();

        for (int i = 0; i < ChannelWorker.MaxWritesPerTick + 3; i++)
        {
            worker.EnqueueWrite(Request(i));
        }

        for (int i = 0; i < 40; i++)
        {
            harness.Transports[0].EnqueueResponse(WriteEcho(0));
        }

        worker.RunOnce();

        // A poll read (FC 03) must appear even though the queue was over-full.
        Assert.Contains(harness.Transports[0].Written, frame => frame[1] == 0x03);
    }

    [Fact]
    public void AWriteIsNotAttemptedWhileDisconnected()
    {
        var harness = new Harness();
        using ChannelWorker worker = harness.Create();
        worker.EnqueueWrite(Request(5));

        // Never connected: RunOnce spends this tick on TryConnect.
        worker.RunOnce();

        Assert.Equal(1, worker.PendingWriteCount);
    }
}
```

- [ ] **Step 2: Run them to verify they fail**

Run: `dotnet test --filter ChannelWorkerWriteQueueTests`
Expected: FAIL, `WriteRequest` does not exist.

- [ ] **Step 3: Add `WriteRequest`**

`src/EsModbus.Core/Engine/WriteRequest.cs`:

```csharp
using EsModbus.Core.Profiles;

namespace EsModbus.Core.Engine;

public enum WriteOutcome
{
    Written,
    Rejected,
    Failed,
}

/// <summary>One operator-initiated write, queued for a channel worker.</summary>
public sealed class WriteRequest
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public required string DeviceInstanceId { get; init; }

    public required TagDefinition Tag { get; init; }

    public required double Value { get; init; }

    public required DateTimeOffset EnqueuedUtc { get; init; }
}
```

- [ ] **Step 4: Add the queue to `ChannelWorker`**

Add these members:

```csharp
    /// <summary>
    /// A burst of writes must not stop the bus reading anything, so the worker
    /// drains at most this many per tick and then polls regardless.
    /// </summary>
    public const int MaxWritesPerTick = 4;

    private readonly object writeGate = new();
    private readonly Queue<WriteRequest> writeQueue = new();

    public int PendingWriteCount
    {
        get
        {
            lock (writeGate)
            {
                return writeQueue.Count;
            }
        }
    }

    public void EnqueueWrite(WriteRequest request)
    {
        lock (writeGate)
        {
            writeQueue.Enqueue(request);
        }
    }

    private List<WriteRequest> TakeWrites()
    {
        List<WriteRequest> taken = [];

        lock (writeGate)
        {
            while (taken.Count < MaxWritesPerTick && writeQueue.Count > 0)
            {
                taken.Add(writeQueue.Dequeue());
            }
        }

        return taken;
    }
```

Then in `RunOnce`, immediately after the connection check and **before** `scheduler.TakeDue()`:

```csharp
        foreach (WriteRequest request in TakeWrites())
        {
            if (!ExecuteWrite(request))
            {
                // The port vanished; abandon the rest of this tick.
                return true;
            }
        }
```

And add a minimal `ExecuteWrite` returning `false` only on port loss. Task 7 replaces its body with the full semantics; for now it encodes, writes, and treats faults the way `ExecuteWithRetries` already does:

```csharp
    private bool ExecuteWrite(WriteRequest request)
    {
        ModbusRtuClient active = client ?? throw new IOException("Channel has no open client.");
        DeviceInstance device = config.Devices.First(d => d.Id == request.DeviceInstanceId);

        try
        {
            EncodedWrite encoded = TagValueEncoder.Encode(request.Tag, request.Value);

            switch (encoded.FunctionCode)
            {
                case FunctionCode.WriteSingleCoil:
                    active.WriteSingleCoil(device.SlaveId, encoded.Address, encoded.CoilValue);
                    break;
                case FunctionCode.WriteSingleRegister:
                    active.WriteSingleRegister(device.SlaveId, encoded.Address, encoded.Registers[0]);
                    break;
                default:
                    active.WriteMultipleRegisters(device.SlaveId, encoded.Address, encoded.Registers);
                    break;
            }

            stats.RecordSuccess(device.SlaveId);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            HandlePortLoss(exception);
            return false;
        }
        catch (ModbusProtocolException)
        {
            stats.RecordFramingError(device.SlaveId);
        }
        finally
        {
            sleep(interFrameDelay);
        }

        return true;
    }
```

Note the `finally`: the inter-frame gap runs on **every** write outcome, matching the fix Phase 1's final review applied to `Execute`. A write path that skipped it would reintroduce the bug that was just closed.

- [ ] **Step 5: Run the tests and the full suite**

Run: `dotnet test --filter ChannelWorkerWriteQueueTests`
Expected: PASS, 5 tests.

Run: `dotnet test`
Expected: PASS, all tests.

- [ ] **Step 6: Commit**

```bash
git add src/EsModbus.Core/Engine tests/EsModbus.Core.Tests/Engine/ChannelWorkerWriteQueueTests.cs
git commit -m "feat: add a capped write queue drained ahead of polling"
```

---

### Task 7: `IAuditLog` and `CsvAuditLog`

**Files:**
- Create: `src/EsModbus.Core/Audit/IAuditLog.cs`
- Create: `src/EsModbus.Core/Audit/CsvAuditLog.cs`
- Test: `tests/EsModbus.Core.Tests/Audit/CsvAuditLogTests.cs`

**Interfaces:**
- Consumes: `IClock`, `WriteOutcome`, `CsvHistorian.Escape` (internal, same assembly).
- Produces:
  - `readonly record struct AuditEntry(DateTimeOffset TimestampUtc, string User, string Device, string Tag, string OldValue, string SentValue, string ReadBackValue, WriteOutcome Result, string Reason)`
  - `interface IAuditLog : IDisposable { void Record(AuditEntry entry); void Flush(); }`
  - `sealed class CsvAuditLog(string auditDirectory, IClock clock) : IAuditLog`

Header, written once per new file:

```
timestamp,user,device,tag,oldValue,sentValue,readBackValue,result,reason
```

One file per day, `<auditDirectory>/<yyyyMMdd>.csv`. **Never mixed with readings** — a technician handing over proof of what was changed should not be handing over a million rows of telemetry. **Never deleted**: no retention setting, no rotation beyond the daily boundary. An audit trail that removes its own evidence is worth less than one that does not.

Unlike the historian there is no deadband and no heartbeat: **every** attempt is written, including rejected ones. An operator repeatedly pushing a value past its limit is exactly what an audit trail should reveal.

Values are strings, not doubles, because `readBackValue` is legitimately empty for a `WriteOnly` tag or a failed read-back, and an empty cell says that more honestly than `NaN`.

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Audit/CsvAuditLogTests.cs`:

```csharp
using EsModbus.Core.Audit;
using EsModbus.Core.Engine;
using EsModbus.Core.Tests.Time;

namespace EsModbus.Core.Tests.Audit;

public sealed class CsvAuditLogTests : IDisposable
{
    private static readonly DateTimeOffset At = new(2026, 8, 6, 9, 30, 0, TimeSpan.Zero);

    private readonly string root =
        Path.Combine(Path.GetTempPath(), "esmodbus-tests", Guid.NewGuid().ToString("N"));

    private readonly FakeClock clock = new(At);

    private CsvAuditLog Create() => new(root, clock);

    private string[] ReadLines(string day = "20260806") =>
        File.ReadAllLines(Path.Combine(root, $"{day}.csv"));

    private static AuditEntry Entry(
        WriteOutcome result = WriteOutcome.Written,
        string readBack = "238",
        string reason = "") =>
        new(At, "engin", "meter-1", "setpoint", "230", "238", readBack, result, reason);

    [Fact]
    public void TheFirstRecordWritesAHeaderAndOneRow()
    {
        using (CsvAuditLog log = Create())
        {
            log.Record(Entry());
            log.Flush();
        }

        string[] lines = ReadLines();
        Assert.Equal(
            "timestamp,user,device,tag,oldValue,sentValue,readBackValue,result,reason",
            lines[0]);
        Assert.Contains("engin,meter-1,setpoint,230,238,238,Written", lines[1]);
    }

    [Fact]
    public void EveryAttemptIsWrittenWithNoDeduplication()
    {
        using (CsvAuditLog log = Create())
        {
            log.Record(Entry());
            log.Record(Entry());
            log.Record(Entry());
            log.Flush();
        }

        Assert.Equal(4, ReadLines().Length);
    }

    [Fact]
    public void ARejectedWriteIsRecorded()
    {
        using (CsvAuditLog log = Create())
        {
            log.Record(Entry(WriteOutcome.Rejected, readBack: "", reason: "above the maximum"));
            log.Flush();
        }

        string row = ReadLines()[1];
        Assert.Contains("Rejected", row);
        Assert.Contains("above the maximum", row);
    }

    [Fact]
    public void AnEmptyReadBackIsWrittenAsAnEmptyCell()
    {
        using (CsvAuditLog log = Create())
        {
            log.Record(Entry(readBack: "", reason: "WriteOnly tag, not verifiable"));
            log.Flush();
        }

        Assert.Contains("230,238,,Written", ReadLines()[1]);
    }

    [Fact]
    public void TimestampsAreRoundTrippableUtc()
    {
        using (CsvAuditLog log = Create())
        {
            log.Record(Entry());
            log.Flush();
        }

        Assert.StartsWith("2026-08-06T09:30:00", ReadLines()[1]);
    }

    [Fact]
    public void CrossingMidnightStartsANewDailyFile()
    {
        using (CsvAuditLog log = Create())
        {
            log.Record(Entry());
            clock.Advance(TimeSpan.FromHours(15));
            log.Record(Entry());
            log.Flush();
        }

        Assert.Equal(2, ReadLines("20260806").Length);
        Assert.Equal(2, ReadLines("20260807").Length);
    }

    [Fact]
    public void ReopeningAnExistingDayAppendsWithoutADuplicateHeader()
    {
        using (CsvAuditLog first = Create())
        {
            first.Record(Entry());
            first.Flush();
        }

        using (CsvAuditLog second = Create())
        {
            second.Record(Entry());
            second.Flush();
        }

        string[] lines = ReadLines();
        Assert.Equal(3, lines.Length);
        Assert.DoesNotContain("timestamp,user", lines[2]);
    }

    [Fact]
    public void AReasonContainingACommaIsQuoted()
    {
        using (CsvAuditLog log = Create())
        {
            log.Record(Entry(WriteOutcome.Rejected, readBack: "", reason: "below min, see limits"));
            log.Flush();
        }

        Assert.Contains("\"below min, see limits\"", ReadLines()[1]);
    }

    [Fact]
    public void RecordAfterDisposeThrows()
    {
        CsvAuditLog log = Create();
        log.Record(Entry());
        log.Dispose();

        Assert.Throws<ObjectDisposedException>(() => log.Record(Entry()));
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

- [ ] **Step 2: Run them to verify they fail**

Run: `dotnet test --filter CsvAuditLogTests`
Expected: FAIL, `CsvAuditLog` does not exist.

- [ ] **Step 3: Write the implementation**

`src/EsModbus.Core/Audit/IAuditLog.cs`:

```csharp
using EsModbus.Core.Engine;

namespace EsModbus.Core.Audit;

/// <summary>One recorded write attempt, successful or not.</summary>
public readonly record struct AuditEntry(
    DateTimeOffset TimestampUtc,
    string User,
    string Device,
    string Tag,
    string OldValue,
    string SentValue,
    string ReadBackValue,
    WriteOutcome Result,
    string Reason);

/// <summary>
/// The audit seam. Phase 2 ships a CSV implementation; substituting a database
/// later requires no change above this interface, exactly as IHistorian works.
/// </summary>
public interface IAuditLog : IDisposable
{
    void Record(AuditEntry entry);

    void Flush();
}
```

`src/EsModbus.Core/Audit/CsvAuditLog.cs`:

```csharp
using System.Globalization;
using EsModbus.Core.Historian;
using EsModbus.Core.Time;

namespace EsModbus.Core.Audit;

/// <summary>
/// Appends every write attempt to one narrow CSV per day, kept separate from
/// readings so the record stays small enough to hand over as proof. Files are
/// never deleted: an audit trail that removes its own evidence is worth less
/// than one that does not.
/// </summary>
public sealed class CsvAuditLog(string auditDirectory, IClock clock) : IAuditLog
{
    private const string Header =
        "timestamp,user,device,tag,oldValue,sentValue,readBackValue,result,reason";

    private readonly object gate = new();

    private StreamWriter? writer;
    private string? openDay;
    private bool disposed;

    public void Record(AuditEntry entry)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);

            // Unlike the historian there is no deadband and no heartbeat:
            // every attempt is written, including rejections.
            StreamWriter target = WriterFor(clock.UtcNow);

            target.Write(entry.TimestampUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            target.Write(',');
            target.Write(CsvHistorian.Escape(entry.User));
            target.Write(',');
            target.Write(CsvHistorian.Escape(entry.Device));
            target.Write(',');
            target.Write(CsvHistorian.Escape(entry.Tag));
            target.Write(',');
            target.Write(CsvHistorian.Escape(entry.OldValue));
            target.Write(',');
            target.Write(CsvHistorian.Escape(entry.SentValue));
            target.Write(',');
            target.Write(CsvHistorian.Escape(entry.ReadBackValue));
            target.Write(',');
            target.Write(entry.Result);
            target.Write(',');
            target.Write(CsvHistorian.Escape(entry.Reason));
            target.Write('\n');
        }
    }

    public void Flush()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            writer?.Flush();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            writer?.Flush();
            writer?.Dispose();
            writer = null;
            openDay = null;
            disposed = true;
        }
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

        Directory.CreateDirectory(auditDirectory);
        string path = Path.Combine(auditDirectory, day + ".csv");

        // Computed from disk, so reopening an existing day appends rather
        // than writing a second header.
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
}
```

- [ ] **Step 4: Run the tests and the full suite**

Run: `dotnet test --filter CsvAuditLogTests`
Expected: PASS, 9 tests.

Run: `dotnet test`
Expected: PASS, all tests. Build at zero warnings.

- [ ] **Step 5: Commit**

```bash
git add src/EsModbus.Core/Audit tests/EsModbus.Core.Tests/Audit
git commit -m "feat: record every write attempt in a daily audit CSV"
```

---

### Task 8: Write execution — policy, read-back, `WriteOnly`, bit writes

**Files:**
- Modify: `src/EsModbus.Core/Engine/ChannelWorker.cs` (replace `ExecuteWrite`)
- Test: `tests/EsModbus.Core.Tests/Engine/ChannelWorkerWriteExecutionTests.cs`

**Interfaces:**
- Consumes: `WritePolicy.Check`, `TagValueEncoder`, `IAuditLog`, `AuditEntry`, `TagCache`, `ModbusRtuClient` write and read methods.
- Produces: `ChannelWorker` constructor gains a trailing `IAuditLog auditLog` parameter and a `string user` parameter (default `Environment.UserName`, injected so tests are deterministic).

This is the semantic heart of Phase 2. `ExecuteWrite` becomes:

1. **`WritePolicy.Check`** — the engine-side gate. Denied means `Rejected`, logged, nothing on the wire.
2. If `TagValueEncoder.RequiresReadModifyWrite`, **read the register first**, apply the bit, and write the whole register. See below.
3. Encode and write via FC 05, 06 or 16.
4. **Read back**, unless `Access == WriteOnly`.
5. Record the audit entry.
6. Update `TagCache` from the **read-back**, or mark `Uncertain` when there is none.

**Read-modify-write for bit tags.** Modbus RTU is single-master and this application is the master, so nothing else initiates traffic between the read and the write, and `ChannelWorker` runs them back to back on its own thread with no poll interleaved. The residual hazard is the device changing another bit of that register in the window; that write would be lost. The audit row records the **whole register** before and after, so a clobbered bit is visible afterwards.

**Quality on each path:**

| Path | Cache quality | Audit `result` |
|---|---|---|
| Written and read back | `Good`, value from the read-back | `Written` |
| `WriteOnly`, read-back skipped | `Uncertain` | `Written`, reason `"WriteOnly tag, not verifiable"` |
| Written, read-back failed | `Uncertain` | `Written`, reason carries the read fault |
| Policy denied | unchanged | `Rejected` |
| Modbus exception | unchanged | `Failed` |

A write that succeeded but could not be confirmed is **not** a failed write; recording it as one would mislead whoever reads the log later.

- [ ] **Step 1: Write the failing tests**

`tests/EsModbus.Core.Tests/Engine/ChannelWorkerWriteExecutionTests.cs` — use the same `Harness` shape as Task 6, adding a recording audit log:

```csharp
private sealed class RecordingAuditLog : IAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public void Record(AuditEntry entry) => Entries.Add(entry);

    public void Flush() { }

    public void Dispose() { }
}
```

Cover these cases, each asserting both the audit row and the cache quality:

1. `AWrittenValueIsReadBackAndCached` — write echo then read echo of the same value; audit `Written`, `ReadBackValue` equals `SentValue`, cache `Good`.
2. `ADeviceThatClampsProducesDifferingSentAndReadBackValues` — write echo for 500, read echo returns 100; audit `Written` with `SentValue` 500 and `ReadBackValue` 100. **This is the row read-back exists to produce.**
3. `APolicyDenialNeverReachesTheWire` — tag `Access = ReadOnly`; assert `transport.Written` is empty and audit `Rejected` with the policy reason.
4. `AWriteOnlyTagSkipsReadBack` — only a write echo scripted; assert exactly one frame written, audit `Written` with empty `ReadBackValue` and reason mentioning `WriteOnly`, cache `Uncertain`.
5. `AFailedReadBackIsStillAWrittenWrite` — write echo then a timeout; audit `Written`, empty `ReadBackValue`, cache `Uncertain`.
6. `AModbusExceptionIsLoggedAsFailed` — write returns exception response; audit `Failed`, cache unchanged.
7. `ABitWriteReadsModifiesAndWritesTheWholeRegister` — tag with `BitIndex = 3`; script a read echo of `0b0011`, then a write echo, then a read-back echo of `0b1011`. Assert the **write frame carries `0b1011`**, not `1`, and that the audit `oldValue`/`readBackValue` record the whole register.
8. `TheInterFrameGapRunsOnEveryWriteOutcome` — inject a counting `sleep` and assert it fired for a denied write, a failed write and a successful one.

Test 7 is the one that would catch a naive implementation writing the bit value directly instead of the modified register.

- [ ] **Step 2: Run them to verify they fail**

Run: `dotnet test --filter ChannelWorkerWriteExecutionTests`
Expected: FAIL — the constructor does not take an `IAuditLog`.

- [ ] **Step 3: Extend the constructor**

Add `IAuditLog auditLog` and `string user` to the `ChannelWorker` constructor, storing both. Update `EngineHost`'s construction of workers in Task 9.

- [ ] **Step 4: Replace `ExecuteWrite`**

Structure it exactly as the numbered list above. Key points the implementation must honour:

- `WritePolicy.Check` runs **before** anything touches the transport.
- The bit path reads the register, calls `TagValueEncoder.ApplyBit`, then writes with `WriteSingleRegister` — the read and write are adjacent with no poll between.
- Read-back uses `ReadRegisters`/`ReadBits` with the tag's original read function code, not the write code.
- The `finally` still calls `sleep(interFrameDelay)` on every path.
- The audit entry is recorded on **every** outcome, including `Rejected` and `Failed`.
- Cache updates use `TagValueDecoder` on the read-back registers so the value goes through the same decode path as a poll.

- [ ] **Step 5: Run the tests and the full suite**

Run: `dotnet test --filter ChannelWorkerWriteExecutionTests`
Expected: PASS, 8 tests.

Run: `dotnet test`
Expected: PASS, all tests.

- [ ] **Step 6: Commit**

```bash
git add src/EsModbus.Core/Engine/ChannelWorker.cs tests/EsModbus.Core.Tests/Engine/ChannelWorkerWriteExecutionTests.cs
git commit -m "feat: enforce write policy, verify by read-back, record every attempt"
```

---

### Task 9: `EngineHost.Write`

**Files:**
- Modify: `src/EsModbus.Core/Engine/EngineHost.cs`
- Modify: `src/EsModbus.App/AppServices.cs`
- Test: `tests/EsModbus.Core.Tests/Engine/EngineHostWriteTests.cs`

**Interfaces:**
- Produces:
  - `EngineHost` constructor gains `IAuditLog auditLog`
  - `WriteCheck EngineHost.Write(string deviceInstanceId, TagDefinition tag, double value)` — checks policy, and on success enqueues on the owning channel's worker and returns `WriteCheck.Ok()`

`Write` finds the channel whose worker owns that device id and enqueues there. An unknown device id returns a denial rather than throwing — the UI should show a reason, not crash, consistent with Phase 1's rule that faults become observable state.

`EngineHost.Dispose` disposes the audit log exactly once, alongside the historian.

`AppServices.OpenWorkspace` constructs a `CsvAuditLog` at `StorageLocations.AuditDirectory(Root)` — add that helper to `StorageLocations` beside the existing three — and passes it to `EngineHost`.

Tests: enqueues on the correct worker; an unknown device id is denied with a reason and enqueues nothing; a policy denial does not enqueue; `Dispose` disposes the audit log.

- [ ] **Step 1: Write the failing tests**, following the shape of the existing `EngineHostTests`, using a `RecordingAuditLog`.
- [ ] **Step 2: Run them; confirm they fail because `Write` does not exist.**
- [ ] **Step 3: Add `StorageLocations.AuditDirectory`, the constructor parameter, `Write`, and the disposal.**
- [ ] **Step 4: Wire `AppServices.OpenWorkspace` to build and pass the `CsvAuditLog`.**
- [ ] **Step 5: Run the tests and the full suite.**
- [ ] **Step 6: Commit**

```bash
git add src/EsModbus.Core/Engine/EngineHost.cs src/EsModbus.Core/Storage/StorageLocations.cs src/EsModbus.App/AppServices.cs tests/EsModbus.Core.Tests/Engine/EngineHostWriteTests.cs
git commit -m "feat: expose writes through the engine host with an audit log"
```

---

### Task 10: Grid editing and the confirmation dialog

**Files:**
- Create: `src/EsModbus.App/Views/ConfirmWriteWindow.xaml` and `.xaml.cs`
- Create: `src/EsModbus.App/ViewModels/ConfirmWriteViewModel.cs`
- Modify: `src/EsModbus.App/ViewModels/ObservableTag.cs`, `MainViewModel.cs`, `MainWindow.xaml`

**Interfaces:**
- Consumes: `EngineHost.Write`, `WritePolicy.Check`, `TagValueEncoder.Encode`, `AppServices`.
- Produces: `ObservableTag` gains `bool IsWritable` and an editable `string EditValue`; `MainViewModel` gains `RelayCommand<ObservableTag> CommitWriteCommand`.

The Value column becomes editable **only** for writable tags — bind `IsReadOnly` to `!IsWritable`, computed from `TagAccess` and the data type, so a read-only tag cannot even be typed into.

On commit: parse the text (a non-numeric entry shows a message and does not proceed), call `WritePolicy.Check` for the early rejection, call `TagValueEncoder.Encode` to obtain `RawDisplay`, then show `ConfirmWriteWindow` with device, tag, old value, new value **and the raw value going out**. There is no "do not ask again" — a write to a live device always costs one deliberate second action.

On confirm, call `EngineHost.Write` and surface any denial in the status bar.

**Watch the WPF hazards Phase 1 hit twice**: a `DataGrid` cell edit needs `UpdateSourceTrigger=PropertyChanged` to commit, and a `RelativeSource` binding placed on a `DataGridColumn` cannot resolve because columns are not in the visual tree. Use a `DataGridTemplateColumn` with the editor in its `CellEditingTemplate`.

**Manual verification** — a clean build proves very little for XAML, so drive the real app with Windows UI Automation as Tasks 20–24 of Phase 1 did:

1. A read-only tag's Value cell refuses to enter edit mode.
2. Editing a writable tag and pressing Enter opens the dialog showing old, new **and raw** values.
3. Cancelling sends nothing — assert no new audit row.
4. Confirming against a non-existent COM port logs `Failed` and leaves the window responsive.
5. A value above `Max` is rejected before the dialog appears, with the reason visible.
6. Entering text that is not a number is refused without throwing.

Report per item: verified / not verified / how. State plainly anything you could not observe.

- [ ] **Step 1: Add `IsWritable` and `EditValue` to `ObservableTag`.**
- [ ] **Step 2: Build `ConfirmWriteViewModel` and `ConfirmWriteWindow`.**
- [ ] **Step 3: Convert the Value column to a `DataGridTemplateColumn` with a read-only display template and an editing template.**
- [ ] **Step 4: Add `CommitWriteCommand` wiring policy check, encode, dialog and `EngineHost.Write`.**
- [ ] **Step 5: `dotnet build`, full test suite.**
- [ ] **Step 6: Work the six-item manual checklist against the running app.**
- [ ] **Step 7: Commit**

```bash
git add src/EsModbus.App
git commit -m "feat: write a value from the live grid with confirmation"
```

---

## Phase 2 acceptance

1. `dotnet test` passes with no hardware attached, including the write-path tests.
2. A technician changes a writable tag from the grid, sees the confirmation with the raw value, and watches the value update from the device's own read-back.
3. A value outside `Min`/`Max`, or on a `ReadOnly` tag, is refused with a reason and never reaches the wire.
4. A device that clamps a written value produces an audit row where `sentValue` and `readBackValue` differ.
5. With a burst of queued writes, monitoring continues in the same tick.
6. `audit/<date>.csv` accounts for every attempt, including rejections.
