using EsModbus.Core.Transport;
using EsModbus.Core.Workspaces;

namespace EsModbus.Core.Tests.Workspaces;

public class WorkspaceMovesTests
{
    private static Workspace Bench() => new()
    {
        Name = "bench",
        Channels =
        [
            new ChannelConfig
            {
                Id = "rs485",
                Serial = new SerialSettings { PortName = "COM14" },
                Devices =
                [
                    new DeviceInstance { Id = "board-1", DisplayName = "Board 1", ProfileId = "p", SlaveId = 1 },
                    new DeviceInstance { Id = "board-2", DisplayName = "Board 2", ProfileId = "p", SlaveId = 3 },
                ],
            },
        ],
    };

    private static byte SlaveIdOf(Workspace workspace, string id) =>
        workspace.Channels[0].Devices.Single(device => device.Id == id).SlaveId;

    [Fact]
    public void MoveDeviceChangesTheSlaveId()
    {
        Workspace workspace = Bench();

        Assert.True(WorkspaceMoves.MoveDevice(workspace, "board-2", 4));
        Assert.Equal(4, SlaveIdOf(workspace, "board-2"));
        Assert.Equal(1, SlaveIdOf(workspace, "board-1"));
    }

    [Fact]
    public void MoveDeviceMatchesTheIdIgnoringCase()
    {
        Workspace workspace = Bench();

        Assert.True(WorkspaceMoves.MoveDevice(workspace, "BOARD-2", 4));
        Assert.Equal(4, SlaveIdOf(workspace, "board-2"));
    }

    [Fact]
    public void WritingTheCurrentAddressIsNotAMove()
    {
        Assert.False(WorkspaceMoves.MoveDevice(Bench(), "board-2", 3));
    }

    [Fact]
    public void AnUnknownDeviceIsNotMoved()
    {
        Workspace workspace = Bench();

        Assert.False(WorkspaceMoves.MoveDevice(workspace, "board-9", 4));
        Assert.Equal(3, SlaveIdOf(workspace, "board-2"));
    }
}
