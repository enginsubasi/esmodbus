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
        public bool Disposed { get; private set; }

        public void Record(AuditEntry entry)
        {
        }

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

    private static DeviceProfile Profile() => new()
    {
        Id = "p",
        Name = "P",
        PollGroups = [new PollGroupDefinition { Name = "default", IntervalMs = 1000 }],
        Tags = [WritableTag()],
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

    private static EngineHost CreateHost(out RecordingAuditLog audit)
    {
        audit = new RecordingAuditLog();

        return new EngineHost(
            Workspace(),
            new Dictionary<string, DeviceProfile> { ["p"] = Profile() },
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
    public void DisposeDisposesTheAuditLog()
    {
        EngineHost host = CreateHost(out RecordingAuditLog audit);

        host.Dispose();

        Assert.True(audit.Disposed);
    }
}
