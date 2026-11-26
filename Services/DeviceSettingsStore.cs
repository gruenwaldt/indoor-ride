using System.Text.Json;
using IndoorRide.Models;

namespace IndoorRide.Services;

public sealed class DeviceSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _filePath;

    public DeviceSettingsStore(string? filePath = null)
    {
        _filePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "indoor-ride",
            "config.json");
    }

    public DeviceSettings Load()
    {
        if (!File.Exists(_filePath))
        {
            return new DeviceSettings();
        }

        return JsonSerializer.Deserialize<DeviceSettings>(File.ReadAllText(_filePath)) ?? new DeviceSettings();
    }

    public void Save(DeviceSettings settings)
    {
        var directory = Path.GetDirectoryName(_filePath)
            ?? throw new InvalidOperationException("Der Konfigurationspfad hat kein Verzeichnis.");
        Directory.CreateDirectory(directory);
        File.WriteAllText(_filePath, JsonSerializer.Serialize(settings, JsonOptions));
    }
}
