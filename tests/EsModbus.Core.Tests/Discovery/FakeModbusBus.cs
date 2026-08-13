using System.Runtime.InteropServices;
using EsModbus.Core.Discovery;
using EsModbus.Core.Protocol;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Tests.Discovery;

/// <summary>
/// A virtual RS-485 segment. Each slave answers only at its own address and its own
/// line setting, and is silent everywhere else — which is exactly the behaviour that
/// makes the whole sweep necessary, and the only way to test a sweep of thousands of
/// probes without scripting every one of them.
/// </summary>
public sealed class FakeModbusBus
{
    public sealed record FakeSlave(byte Address, LineSetting LineSetting)
    {
        /// <summary>Answered to the FC 0x03 probe at address 0.</summary>
        public ushort[] HoldingRegisters { get; init; } = [42];

        /// <summary>When set, the slave rejects the probe instead of returning data.</summary>
        public ModbusExceptionCode RejectProbeWith { get; init; } = ModbusExceptionCode.None;

        /// <summary>
        /// 0 answers every request. 2 drops every second one, 3 every third, and so
        /// on — the marginal responder that answers a sweep probe and then fails a
        /// confirmation repetition, which is the path that produces an unconfirmed
        /// result. Dropping the FIRST request instead would make the device
        /// invisible to the sweep entirely, which is a different scenario.
        /// </summary>
        public int SilentEveryNth { get; init; }

        /// <summary>Null makes FC 0x11 unsupported, which is the common case.</summary>
        public string? ServerId { get; init; }

        /// <summary>
        /// When set, every reply carries this address instead of the one the request
        /// was sent to — a second master answering, or a device the sweep never
        /// asked about. That is a <see cref="ProbeResultKind.ForeignAddress"/>
        /// observation, which is free information and explicitly not a hit.
        /// </summary>
        public byte? RespondAsAddress { get; init; }
    }

    private sealed class BusTransport(FakeModbusBus bus, SerialSettings settings) : ISerialTransport
    {
        private readonly Queue<byte> pending = new();

        public bool IsOpen { get; private set; }

        public void Open()
        {
            IsOpen = true;
            bus.Opened.Add(settings);

            if (SerialFormats.TryFrom(settings, out CharacterFormat format)
                && bus.Unsolicited.TryGetValue(
                    new LineSetting(settings.BaudRate, format), out byte[]? bytes))
            {
                foreach (byte value in bytes)
                {
                    pending.Enqueue(value);
                }
            }
        }

        public void Close() => IsOpen = false;

        public void DiscardBuffers() => pending.Clear();

        public void Write(byte[] data)
        {
            if (!IsOpen)
            {
                throw new IOException("Port is not open.");
            }

            bus.Written.Add(data);

            foreach (byte value in bus.Respond(settings, data))
            {
                pending.Enqueue(value);
            }
        }

        public int Read(byte[] buffer, int offset, int count, TimeSpan timeout)
        {
            if (!IsOpen)
            {
                throw new IOException("Port is not open.");
            }

            int read = 0;

            while (read < count && pending.Count > 0)
            {
                buffer[offset + read] = pending.Dequeue();
                read++;
            }

            return read;
        }

        public void Dispose() => Close();
    }

    private readonly Dictionary<byte, int> seen = [];

    public List<FakeSlave> Slaves { get; } = [];

    /// <summary>Every settings instance a transport was opened with, in order.</summary>
    public List<SerialSettings> Opened { get; } = [];

    /// <summary>Every frame the finder put on the bus. Asserted against for the safety rules.</summary>
    public List<byte[]> Written { get; } = [];

    /// <summary>
    /// Bytes already on the wire when a transport is opened at that line setting, as
    /// a master polling the segment produces. Stage 1 exists to hear exactly this,
    /// and without it <see cref="PassiveListener.Listen"/> has nothing to parse.
    /// </summary>
    public Dictionary<LineSetting, byte[]> Unsolicited { get; } = [];

    public ISerialTransport Create(SerialSettings settings) => new BusTransport(this, settings);

    private byte[] Respond(SerialSettings settings, byte[] request)
    {
        if (request.Length < 4 || !ModbusCrc.IsValid(request))
        {
            return [];
        }

        if (!SerialFormats.TryFrom(settings, out CharacterFormat format))
        {
            return [];
        }

        var line = new LineSetting(settings.BaudRate, format);
        byte address = request[0];

        FakeSlave? slave = Slaves.FirstOrDefault(
            candidate => candidate.Address == address && candidate.LineSetting == line);

        if (slave is null)
        {
            // Silence: wrong address, or the right address at the wrong line
            // settings. Indistinguishable from the master's side, which is the
            // whole problem the finder exists to solve.
            return [];
        }

        seen[address] = seen.GetValueOrDefault(address) + 1;

        if (slave.SilentEveryNth > 1 && seen[address] % slave.SilentEveryNth == 0)
        {
            return [];
        }

        byte replying = slave.RespondAsAddress ?? address;

        return (FunctionCode)request[1] switch
        {
            FunctionCode.ReportServerId when slave.ServerId is not null =>
                ModbusCrc.Append(
                [
                    replying,
                    (byte)FunctionCode.ReportServerId,
                    (byte)slave.ServerId.Length,
                    .. slave.ServerId.Select(character => (byte)character),
                ]),
            FunctionCode.ReportServerId =>
                ModbusCrc.Append([replying, 0x91, (byte)ModbusExceptionCode.IllegalFunction]),
            FunctionCode.ReadHoldingRegisters or FunctionCode.ReadInputRegisters =>
                ReadResponse(slave, replying, request[1]),
            _ => ModbusCrc.Append(
                [replying, (byte)(request[1] | 0x80), (byte)ModbusExceptionCode.IllegalFunction]),
        };
    }

    private static byte[] ReadResponse(FakeSlave slave, byte address, byte functionCode)
    {
        if (slave.RejectProbeWith != ModbusExceptionCode.None)
        {
            return ModbusCrc.Append(
                [address, (byte)(functionCode | 0x80), (byte)slave.RejectProbeWith]);
        }

        List<byte> payload = [address, functionCode, (byte)(slave.HoldingRegisters.Length * 2)];

        foreach (ushort register in slave.HoldingRegisters)
        {
            payload.Add((byte)(register >> 8));
            payload.Add((byte)(register & 0xFF));
        }

        return ModbusCrc.Append(CollectionsMarshal.AsSpan(payload));
    }
}
