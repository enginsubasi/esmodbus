using EsModbus.Core.Protocol;

namespace EsModbus.Core.Tests.Protocol;

public class ModbusCrcTests
{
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
