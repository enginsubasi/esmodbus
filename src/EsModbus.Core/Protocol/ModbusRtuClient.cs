using System.Buffers.Binary;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Protocol;

/// <summary>
/// Executes a single Modbus RTU read or write transaction over a transport.
/// Performs no retries and no scheduling; <c>ChannelWorker</c> owns both of
/// those policies.
/// </summary>
public sealed class ModbusRtuClient(ISerialTransport transport, TimeSpan responseTimeout)
{
    private const int HeaderLength = 3;
    private const int CrcLength = 2;
    private const int ExceptionFrameLength = 5;
    private const int WriteResponseLength = 8;

    public ushort[] ReadRegisters(
        byte slaveId,
        FunctionCode functionCode,
        ushort startAddress,
        ushort quantity)
    {
        if (functionCode is not (FunctionCode.ReadHoldingRegisters or FunctionCode.ReadInputRegisters))
        {
            throw new ArgumentOutOfRangeException(
                nameof(functionCode),
                functionCode,
                "ReadRegisters supports only ReadHoldingRegisters and ReadInputRegisters.");
        }

        byte[] payload = Transact(slaveId, functionCode, startAddress, quantity);

        if (payload.Length != quantity * 2)
        {
            throw new ModbusFramingException(
                $"Expected {quantity * 2} data bytes, received {payload.Length}.");
        }

        ushort[] registers = new ushort[quantity];

        for (int i = 0; i < quantity; i++)
        {
            registers[i] = BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(i * 2, 2));
        }

        return registers;
    }

    public bool[] ReadBits(
        byte slaveId,
        FunctionCode functionCode,
        ushort startAddress,
        ushort quantity)
    {
        if (!functionCode.IsBitFunction())
        {
            throw new ArgumentOutOfRangeException(
                nameof(functionCode),
                functionCode,
                "ReadBits supports only ReadCoils and ReadDiscreteInputs.");
        }

        byte[] payload = Transact(slaveId, functionCode, startAddress, quantity);
        int expectedBytes = (quantity + 7) / 8;

        if (payload.Length != expectedBytes)
        {
            throw new ModbusFramingException(
                $"Expected {expectedBytes} data bytes, received {payload.Length}.");
        }

        bool[] bits = new bool[quantity];

        for (int i = 0; i < quantity; i++)
        {
            bits[i] = (payload[i / 8] & (1 << (i % 8))) != 0;
        }

        return bits;
    }

    private byte[] Transact(
        byte slaveId,
        FunctionCode functionCode,
        ushort startAddress,
        ushort quantity) =>
        Transact(
            RtuFramer.BuildReadRequest(slaveId, functionCode, startAddress, quantity),
            slaveId,
            functionCode);

    /// <summary>
    /// FC 0x11. Reads only: it reports what the slave calls itself and whether it is
    /// running, and changes nothing. The response carries a byte count in the same
    /// position as a register read, so it parses through the same path.
    /// </summary>
    public byte[] ReportServerId(byte slaveId) =>
        Transact(
            RtuFramer.BuildReportServerIdRequest(slaveId),
            slaveId,
            FunctionCode.ReportServerId);

    private byte[] Transact(byte[] request, byte slaveId, FunctionCode functionCode)
    {
        transport.DiscardBuffers();
        transport.Write(request);

        // The response length is unknown until the header is in hand, because an
        // exception response is shorter than any successful one.
        byte[] header = ReadExactly(HeaderLength);

        if (RtuFramer.IsExceptionFunctionCode(header[1]))
        {
            byte[] rest = ReadExactly(ExceptionFrameLength - HeaderLength);
            return RtuFramer.ParseReadResponse([.. header, .. rest], slaveId, functionCode);
        }

        byte[] body = ReadExactly(header[2] + CrcLength);
        return RtuFramer.ParseReadResponse([.. header, .. body], slaveId, functionCode);
    }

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

    private byte[] ReadExactly(int count)
    {
        byte[] buffer = new byte[count];
        int total = 0;

        while (total < count)
        {
            int read = transport.Read(buffer, total, count - total, responseTimeout);

            if (read <= 0)
            {
                throw new ModbusTimeoutException(
                    $"Received {total} of {count} expected bytes before the timeout elapsed.");
            }

            total += read;
        }

        return buffer;
    }
}
