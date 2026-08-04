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
