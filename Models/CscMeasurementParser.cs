using System.Buffers.Binary;

namespace IndoorRide.Models;

public sealed class CscMeasurementParser(double wheelCircumferenceMeters = 2.105)
{
    private uint? _previousWheelRevolutions;
    private uint? _firstWheelRevolutions;
    private ushort? _previousWheelEventTime;
    private ushort? _previousCrankRevolutions;
    private ushort? _previousCrankEventTime;

    public BikeTelemetry Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 1)
        {
            throw new FormatException("CSC Measurement benötigt mindestens ein Byte.");
        }

        var flags = data[0];
        var offset = 1;
        double? distanceMeters = null;
        double? speedKph = null;
        int? cadenceRpm = null;

        if ((flags & 0x01) != 0)
        {
            EnsureAvailable(data, offset, 6);
            var revolutions = BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
            var eventTime = BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + 4)..]);
            offset += 6;
            _firstWheelRevolutions ??= revolutions;
            var sessionRevolutions = unchecked(revolutions - _firstWheelRevolutions.Value);
            distanceMeters = sessionRevolutions * wheelCircumferenceMeters;

            if (_previousWheelRevolutions is { } previousRevolutions &&
                _previousWheelEventTime is { } previousTime)
            {
                var revolutionDelta = unchecked(revolutions - previousRevolutions);
                var timeDelta = unchecked((ushort)(eventTime - previousTime));
                if (timeDelta > 0)
                {
                    speedKph = revolutionDelta * wheelCircumferenceMeters * 1024d / timeDelta * 3.6d;
                }
            }

            _previousWheelRevolutions = revolutions;
            _previousWheelEventTime = eventTime;
        }

        if ((flags & 0x02) != 0)
        {
            EnsureAvailable(data, offset, 4);
            var revolutions = BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
            var eventTime = BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + 2)..]);
            offset += 4;

            if (_previousCrankRevolutions is { } previousRevolutions &&
                _previousCrankEventTime is { } previousTime)
            {
                var revolutionDelta = unchecked((ushort)(revolutions - previousRevolutions));
                var timeDelta = unchecked((ushort)(eventTime - previousTime));
                if (timeDelta > 0)
                {
                    cadenceRpm = (int)Math.Round(revolutionDelta * 60d * 1024d / timeDelta);
                }
            }

            _previousCrankRevolutions = revolutions;
            _previousCrankEventTime = eventTime;
        }

        if (offset != data.Length)
        {
            throw new FormatException("CSC Measurement enthält unerwartete zusätzliche Bytes.");
        }

        return new BikeTelemetry(null, cadenceRpm, speedKph, distanceMeters);
    }

    private static void EnsureAvailable(ReadOnlySpan<byte> data, int offset, int count)
    {
        if (data.Length - offset < count)
        {
            throw new FormatException("Das CSC-Measurement-Paket ist unvollständig.");
        }
    }
}
