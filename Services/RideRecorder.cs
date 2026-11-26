using IndoorRide.Models;

namespace IndoorRide.Services;

public sealed class RideRecorder
{
    private readonly List<RideSample> _samples = [];
    private DateTimeOffset _startedAt;
    private TimeSpan _elapsedBeforeCurrentRun;
    private DateTimeOffset _runStartedAt;
    private bool _isRunning;
    private bool _hasSession;

    public bool IsRunning => _isRunning;
    public bool HasSession => _hasSession;
    public int SampleCount => _samples.Count;
    public TimeSpan Elapsed => _isRunning ? _elapsedBeforeCurrentRun + (DateTimeOffset.UtcNow - _runStartedAt) : _elapsedBeforeCurrentRun;

    public void Start()
    {
        _samples.Clear();
        _startedAt = DateTimeOffset.UtcNow;
        _elapsedBeforeCurrentRun = TimeSpan.Zero;
        _runStartedAt = _startedAt;
        _isRunning = true;
        _hasSession = true;
    }

    public void Pause()
    {
        if (!_isRunning)
        {
            return;
        }

        _elapsedBeforeCurrentRun += DateTimeOffset.UtcNow - _runStartedAt;
        _isRunning = false;
    }

    public void Resume()
    {
        if (!_hasSession || _isRunning)
        {
            return;
        }

        _runStartedAt = DateTimeOffset.UtcNow;
        _isRunning = true;
    }

    public void Stop() => Pause();

    public void Add(BikeTelemetry telemetry, decimal factor)
    {
        if (!_isRunning ||
            (telemetry.RawWatts is null &&
             telemetry.CadenceRpm is null &&
             telemetry.SpeedKph is null &&
             telemetry.DistanceMeters is null))
        {
            return;
        }

        var rawWatts = telemetry.RawWatts;
        _samples.Add(new RideSample(
            DateTimeOffset.UtcNow,
            Elapsed,
            rawWatts,
            rawWatts is { } watts ? decimal.Round(watts * factor, 1) : null,
            telemetry.CadenceRpm,
            telemetry.SpeedKph,
            telemetry.DistanceMeters));
    }

    public RideSnapshot Snapshot() => new(_startedAt, _samples.ToArray());
}
