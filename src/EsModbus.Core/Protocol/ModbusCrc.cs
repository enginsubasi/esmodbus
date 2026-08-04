namespace EsModbus.Core.Protocol;

/// <summary>CRC-16/Modbus: polynomial 0xA001 reflected, seed 0xFFFF.</summary>
public static class ModbusCrc
{
    public static ushort Compute(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;

        foreach (byte item in data)
        {
            crc ^= item;

            for (int bit = 0; bit < 8; bit++)
            {
                bool lsbSet = (crc & 0x0001) != 0;
                crc >>= 1;

                if (lsbSet)
                {
                    crc ^= 0xA001;
                }
            }
        }

        return crc;
    }

    public static byte[] Append(ReadOnlySpan<byte> payload)
    {
        byte[] frame = new byte[payload.Length + 2];
        payload.CopyTo(frame);

        ushort crc = Compute(payload);
        frame[^2] = (byte)(crc & 0xFF);
        frame[^1] = (byte)(crc >> 8);

        return frame;
    }

    public static bool IsValid(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 4)
        {
            return false;
        }

        ushort expected = Compute(frame[..^2]);
        ushort actual = (ushort)(frame[^2] | (frame[^1] << 8));
        return expected == actual;
    }
}
