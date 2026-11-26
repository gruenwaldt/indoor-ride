using System.Buffers.Binary;

namespace IndoorRide.Models;

public static class FtmsIndoorBikeDataParser
{
    public static BikeTelemetry Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
        {
            throw new FormatException("FTMS Indoor Bike Data benötigt mindestens zwei Bytes.");
        }

        var flags = BinaryPrimitives.ReadUInt16LittleEndian(data);
        var offset = 2;
        double? speedKph = null;
        double? distanceMeters = null;
        int? cadenceRpm = null;
        int? rawWatts = null;

        if ((flags & (1 << 0)) == 0)
        {
            speedKph = ReadUInt16(data, ref offset) / 100d;
        }

        if ((flags & (1 << 1)) != 0)
        {
            Skip(data, ref offset, 2);
        }

        if ((flags & (1 << 2)) != 0)
        {
            cadenceRpm = (int)Math.Round(ReadUInt16(data, ref offset) / 2d);
        }

        if ((flags & (1 << 3)) != 0)
        {
            Skip(data, ref offset, 2);
        }

        if ((flags & (1 << 4)) != 0)
        {
            EnsureAvailable(data, offset, 3);
            distanceMeters = (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16));
            offset += 3;
        }

        if ((flags & (1 << 5)) != 0)
        {
            Skip(data, ref offset, 2);
        }

        if ((flags & (1 << 6)) != 0)
        {
            EnsureAvailable(data, offset, 2);
            rawWatts = BinaryPrimitives.ReadInt16LittleEndian(data[offset..]);
        }

        return new BikeTelemetry(rawWatts, cadenceRpm, speedKph, distanceMeters);
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> data, ref int offset)
    {
        EnsureAvailable(data, offset, 2);
        var value = BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
        offset += 2;
        return value;
    }

    private static void Skip(ReadOnlySpan<byte> data, ref int offset, int count)
    {
        EnsureAvailable(data, offset, count);
        offset += count;
    }

    private static void EnsureAvailable(ReadOnlySpan<byte> data, int offset, int count)
    {
        if (data.Length - offset < count)
        {
            throw new FormatException("Das FTMS-Paket ist unvollständig.");
        }
    }
}
