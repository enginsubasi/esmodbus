using System.Buffers.Binary;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Protocol;

/// <summary>
/// Executes a single Modbus RTU read transaction over a transport. Performs no
/// retries and no scheduling; <c>ChannelWorker</c> owns both of those policies.
/// </summary>
public sealed class ModbusRtuClient(ISerialTransport transport, TimeSpan responseTimeout)
{
    private const int HeaderLength = 3;
    private const int CrcLength = 2;
    private const int ExceptionFrameLength = 5;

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
        ushort quantity)
    {
        transport.DiscardBuffers();
        transport.Write(RtuFramer.BuildReadRequest(slaveId, functionCode, startAddress, quantity));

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
