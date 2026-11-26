using System.Diagnostics;

namespace IndoorRide.Services;

public sealed class DiagnosticLog
{
    private readonly object _sync = new();
    private readonly string _filePath;

    public DiagnosticLog()
    {
        var configuredPath = Environment.GetEnvironmentVariable("INDOOR_RIDE_LOG_PATH");
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            _filePath = Path.GetFullPath(configuredPath);
            return;
        }

        var localDataDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _filePath = Path.Combine(localDataDirectory, "indoor-ride", "logs", "indoor-ride.log");
    }

    public event Action<string>? EntryAdded;
    public string FilePath => _filePath;

    public void Write(string message)
    {
        var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} {message}";
        try
        {
            lock (_sync)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
                File.AppendAllText(_filePath, line + Environment.NewLine);
            }

            EntryAdded?.Invoke(line);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine($"Indoor Ride log write failed: {exception.Message}; {line}");
            EntryAdded?.Invoke($"{line} [Protokol-Datei nicht beschreibbar: {exception.Message}]");
        }
    }
}
