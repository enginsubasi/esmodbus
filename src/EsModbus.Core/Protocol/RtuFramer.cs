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

    /// <summary>
    /// The shortest request in the protocol: slave id, function code, CRC. There is
    /// no address and no quantity — the slave answers with whatever it calls itself.
    /// </summary>
    public static byte[] BuildReportServerIdRequest(byte slaveId)
    {
        Span<byte> payload = stackalloc byte[2];
        payload[0] = slaveId;
        payload[1] = (byte)FunctionCode.ReportServerId;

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
}
