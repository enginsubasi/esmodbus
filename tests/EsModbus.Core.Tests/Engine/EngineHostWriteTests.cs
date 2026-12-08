using EsModbus.Core.Audit;
using EsModbus.Core.Engine;
using EsModbus.Core.Historian;
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Tests.Time;
using EsModbus.Core.Tests.Transport;
using EsModbus.Core.Transport;
using EsModbus.Core.Validation;
using EsModbus.Core.Values;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Tests.Engine;

public class EngineHostWriteTests
{
    private sealed class RecordingAuditLog : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public bool Disposed { get; private set; }

        public void Record(AuditEntry entry) => Entries.Add(entry);

        public void Flush()
        {
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class NullHistorian : IHistorian
    {
        public void Record(TagKey key, TagSample sample)
        {
        }

        public void Flush()
        {
        }

        public void Dispose()
        {
        }
    }

    private static TagDefinition WritableTag() => new()
    {
        Name = "setpoint",
        Address = 0,
        DataType = ModbusDataType.UInt16,
        FunctionCode = FunctionCode.ReadHoldingRegisters,
        Access = TagAccess.ReadWrite,
        PollGroup = "default",
    };

    private static DeviceProfile Profile(byte? factoryDefaultAddress = null) => new()
    {
        Id = "p",
        Name = "P",
        PollGroups = [new PollGroupDefinition { Name = "default", IntervalMs = 1000 }],
        Tags = [WritableTag()],
        Discovery = factoryDefaultAddress is null
            ? null
            : new DiscoveryHints { FactoryDefaultAddress = factoryDefaultAddress },
    };

    private static Workspace Workspace() => new()
    {
        Name = "site-a",
        Channels =
        [
            .. Enumerable.Range(1, 2).Select(i => new ChannelConfig
            {
                Id = $"bus-{i}",
                Serial = new SerialSettings { PortName = $"COM{i}" },
                Devices =
                [
                    new DeviceInstance
                    {
                        Id = $"meter-{i}",
                        DisplayName = $"Meter {i}",
                        ProfileId = "p",
                        SlaveId = (byte)i,
                    },
                ],
            }),
        ],
    };

    private static EngineHost CreateHost(
        out RecordingAuditLog audit, byte? factoryDefaultAddress = null)
    {
        audit = new RecordingAuditLog();

        return new EngineHost(
            Workspace(),
            new Dictionary<string, DeviceProfile> { ["p"] = Profile(factoryDefaultAddress) },
            new NullHistorian(),
            new FakeClock(DateTimeOffset.UnixEpoch),
            new EngineHostOptions(),
            _ => new FakeSerialTransport(),
            audit);
    }

    [Fact]
    public void AWriteIsEnqueuedOnTheWorkerThatOwnsTheDevice()
    {
        using EngineHost host = CreateHost(out _);

        WriteCheck check = host.Write("meter-2", WritableTag(), 42);

        Assert.True(check.Allowed);
        Assert.Equal(0, host.Channels[0].Worker.PendingWriteCount);
        Assert.Equal(1, host.Channels[1].Worker.PendingWriteCount);
    }

    [Fact]
    public void ADeviceIdMatchingOnlyByCaseStillRoutes()
    {
        using EngineHost host = CreateHost(out _);

        Assert.True(host.Write("METER-1", WritableTag(), 42).Allowed);
        Assert.Equal(1, host.Channels[0].Worker.PendingWriteCount);
    }

    [Fact]
    public void AnUnknownDeviceIdIsDeniedWithAReasonAndEnqueuesNothing()
    {
        using EngineHost host = CreateHost(out _);

        WriteCheck check = host.Write("no-such-device", WritableTag(), 42);

        Assert.False(check.Allowed);
        Assert.Contains("no-such-device", check.Reason);
        Assert.All(host.Channels, handle => Assert.Equal(0, handle.Worker.PendingWriteCount));
    }

    [Fact]
    public void APolicyDenialEnqueuesNothing()
    {
        using EngineHost host = CreateHost(out _);
        TagDefinition tag = WritableTag();
        tag.Access = TagAccess.ReadOnly;

        WriteCheck check = host.Write("meter-1", tag, 42);

        Assert.False(check.Allowed);
        Assert.Contains("read-only", check.Reason);
        Assert.All(host.Channels, handle => Assert.Equal(0, handle.Worker.PendingWriteCount));
    }

    [Fact]
    public void ADenialIsReturnedBeforeTheDeviceIsEvenLookedUp()
    {
        using EngineHost host = CreateHost(out _);
        TagDefinition tag = WritableTag();
        tag.Access = TagAccess.ReadOnly;

        // Both a policy problem and an unknown device: the policy reason wins, so
        // the operator is told what is actually wrong with the value.
        WriteCheck check = host.Write("no-such-device", tag, 42);

        Assert.Contains("read-only", check.Reason);
    }

    [Fact]
    public void APolicyDenialIsRecordedInTheAuditTrail()
    {
        using EngineHost host = CreateHost(out RecordingAuditLog audit);
        TagDefinition tag = WritableTag();
        tag.Max = 100;

        host.Write("meter-1", tag, 150);

        // A value refused at the UI never reaches a channel worker, so without
        // this the operator pushing past a limit would leave no trace at all -
        // which is precisely what the trail exists to reveal.
        AuditEntry entry = Assert.Single(audit.Entries);
        Assert.Equal(WriteOutcome.Rejected, entry.Result);
        Assert.Contains("maximum", entry.Reason);
        Assert.Equal(string.Empty, entry.SentValue);
    }

    [Fact]
    public void CheckWriteAloneRecordsTheDenial()
    {
        using EngineHost host = CreateHost(out RecordingAuditLog audit);
        TagDefinition tag = WritableTag();
        tag.Access = TagAccess.ReadOnly;

        // The pre-flight path the view model uses before it shows a dialog.
        Assert.False(host.CheckWrite("meter-1", tag, 42).Allowed);

        Assert.Equal(WriteOutcome.Rejected, Assert.Single(audit.Entries).Result);
    }

    [Fact]
    public void AnAllowedWriteRecordsNothingHere()
    {
        using EngineHost host = CreateHost(out RecordingAuditLog audit);

        Assert.True(host.Write("meter-1", WritableTag(), 42).Allowed);

        // The outcome row is the channel worker's to write once the frame has
        // actually been sent; a second row here would double-count the attempt.
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public void AnUnknownDeviceIsRecordedAsFailedNotRejected()
    {
        using EngineHost host = CreateHost(out RecordingAuditLog audit);

        host.Write("no-such-device", WritableTag(), 42);

        // Nothing was wrong with the value; the route was missing.
        AuditEntry entry = Assert.Single(audit.Entries);
        Assert.Equal(WriteOutcome.Failed, entry.Result);
        Assert.Contains("no-such-device", entry.Reason);
    }

    [Fact]
    public void DisposeDisposesTheAuditLog()
    {
        EngineHost host = CreateHost(out RecordingAuditLog audit);

        host.Dispose();

        Assert.True(audit.Disposed);
    }

    [Fact]
    public void CheckWriteRefusesAnOutOfRangeSlaveAddress()
    {
        using EngineHost host = CreateHost(out RecordingAuditLog audit);
        TagDefinition tag = WritableTag();
        tag.Role = TagRole.SlaveAddress;

        WriteCheck check = host.CheckWrite("meter-1", tag, 0);

        Assert.False(check.Allowed);
        Assert.Contains("1 to 247", check.Reason);
        Assert.Equal(WriteOutcome.Rejected, Assert.Single(audit.Entries).Result);
    }

    private static TagDefinition ResetTag()
    {
        TagDefinition tag = WritableTag();
        tag.Role = TagRole.FactoryReset;
        return tag;
    }

    [Fact]
    public void CheckWriteRefusesAFactoryResetWithoutAFactoryAddress()
    {
        using EngineHost host = CreateHost(out RecordingAuditLog audit);

        WriteCheck check = host.CheckWrite("meter-2", ResetTag(), 0xFAC7);

        Assert.False(check.Allowed);
        Assert.Contains("factory default address", check.Reason);
        Assert.Equal(WriteOutcome.Rejected, Assert.Single(audit.Entries).Result);
    }

    [Fact]
    public void AFactoryAddressUsedOnlyOnAnotherChannelDoesNotBlockTheReset()
    {
        // meter-1 holds address 1 on bus-1; meter-2 is alone on bus-2.
        using EngineHost host = CreateHost(out _, factoryDefaultAddress: 1);

        Assert.True(host.CheckWrite("meter-2", ResetTag(), 0xFAC7).Allowed);
    }
}
