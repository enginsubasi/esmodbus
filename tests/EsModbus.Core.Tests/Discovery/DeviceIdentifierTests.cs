using System.Text.Json;
using EsModbus.Core.Discovery;
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Storage;
using EsModbus.Core.Tests.Transport;
using EsModbus.Core.Transport;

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

        string json = JsonSerializer.Serialize(profile, JsonStore.Options);
        DeviceProfile? restored = JsonSerializer.Deserialize<DeviceProfile>(json, JsonStore.Options);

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
                Formats = [CharacterFormat.EightEvenOne],
                FactoryDefaultAddress = 1,
            },
        };

        string json = JsonSerializer.Serialize(profile, JsonStore.Options);

        Assert.Contains("EightEvenOne", json);

        DeviceProfile restored = JsonSerializer.Deserialize<DeviceProfile>(json, JsonStore.Options)!;

        Assert.Equal([9600, 19200], restored.Discovery!.BaudRates);
        Assert.Equal((byte)1, restored.Discovery.FactoryDefaultAddress);
    }

    [Fact]
    public void ProfileRegistersAreAddedToAnAnsweredReportServerId()
    {
        // A server id names the product; only the registers say which firmware it runs.
        var transport = new FakeSerialTransport();
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x11, 0x06, 0x45, 0x53, 0x4D, 0x4F, 0x44, 0xFF]));
        transport.EnqueueResponse(ModbusCrc.Append([0x01, 0x04, 0x04, 0x00, 0x00, 0x00, 0x02]));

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
        Assert.Equal("Report Server ID", identification.Source);
        Assert.Equal("ESMOD, run indicator on; Firmware=0.2", identification.Detail);
    }

    [Theory]
    [InlineData(new byte[] { 0x45, 0x53, 0x4D, 0x4F, 0x44, 0xFF }, "ESMOD, run indicator on")]
    [InlineData(new byte[] { 0x45, 0x53, 0x4D, 0x4F, 0x44, 0x00 }, "ESMOD, run indicator off")]
    public void DecodeServerIdSaysTheRunIndicatorInWords(byte[] payload, string expected) =>
        Assert.Equal(expected, DeviceIdentifier.DecodeServerId(payload));
}
