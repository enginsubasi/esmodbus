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
