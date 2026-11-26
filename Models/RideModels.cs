namespace IndoorRide.Models;

public sealed record DeviceSettings
{
    public string Name { get; init; } = "JOROTO X4S";
    public string MacAddress { get; init; } = "";
    public decimal PowerFactor { get; init; } = 0.3m;
}

public sealed record BikeTelemetry(
    int? RawWatts,
    int? CadenceRpm,
    double? SpeedKph,
    double? DistanceMeters);

public sealed record RideSample(
    DateTimeOffset Timestamp,
    TimeSpan ActiveTime,
    int? RawWatts,
    decimal? ScaledWatts,
    int? CadenceRpm,
    double? SpeedKph,
    double? DistanceMeters);

public sealed record RideSnapshot(DateTimeOffset StartedAt, IReadOnlyList<RideSample> Samples)
{
    public TimeSpan Duration => Samples.Count == 0 ? TimeSpan.Zero : Samples[^1].ActiveTime;
}
