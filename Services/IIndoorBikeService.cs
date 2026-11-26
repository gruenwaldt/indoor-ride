using IndoorRide.Models;

namespace IndoorRide.Services;

public interface IIndoorBikeService
{
    event Action<string>? StatusChanged;
    event Action<BikeTelemetry>? TelemetryReceived;

    Task RunAsync(DeviceSettings settings, CancellationToken cancellationToken);
}
