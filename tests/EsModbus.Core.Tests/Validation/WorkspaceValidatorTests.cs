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
