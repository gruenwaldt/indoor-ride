using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using IndoorRide.Models;
using Tmds.DBus;

namespace IndoorRide.Services;

public sealed class BluezFtmsBikeService : IIndoorBikeService
{
    private readonly DiagnosticLog _log;

    private static readonly Regex DeviceLine = new(
        @"Device\s+(?<mac>(?:[0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2})\s+(?<name>.+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex CharacteristicValue = new(
        @"""(?<uuid>[0-9a-fA-F-]{36})""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex CharacteristicPath = new(
        @"/char[0-9a-fA-F]+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ServicePath = new(
        @"/service[0-9a-fA-F]+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex CscMeasurementValuePath = new(
        @"/char[0-9a-fA-F]+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public event Action<string>? StatusChanged;
    public event Action<BikeTelemetry>? TelemetryReceived;

    public BluezFtmsBikeService(DiagnosticLog log) => _log = log;

    public async Task RunAsync(DeviceSettings settings, CancellationToken cancellationToken)
    {
        _log.Write($"Verbindungswunsch: Gerätename=\"{settings.Name}\", MAC=\"{settings.MacAddress}\".");
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                StatusChanged?.Invoke("Suche nach dem Bike …");
                _log.Write("Suche/Initialisierung gestartet.");
                var address = await FindDeviceAsync(settings, cancellationToken);
                StatusChanged?.Invoke("Verbinde … (BlueZ kann bis zu 25 s benötigen)");
                _log.Write($"Verbindungsaufbau zu {address}.");
                await RunDeviceAsync(address, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception) when (
                exception is IOException or InvalidOperationException or FormatException or DBusException)
            {
                _log.Write($"Verbindung fehlgeschlagen: {exception}");
                StatusChanged?.Invoke($"Getrennt – erneuter Versuch: {exception.Message}");
            }

            try
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }

        StatusChanged?.Invoke("Getrennt");
    }

    private async Task<string> FindDeviceAsync(DeviceSettings settings, CancellationToken cancellationToken)
    {
        var knownAddress = NormalizeAddress(settings.MacAddress);
        _log.Write($"Starte Bluetooth-Scan nach „{settings.Name}“ (12 Sekunden), bevor die Verbindung aufgebaut wird.");
        var scan = await RunProcessAsync(
            "bluetoothctl",
            ["--timeout", "12", "scan", "on"],
            cancellationToken,
            allowFailure: true,
            timeout: TimeSpan.FromSeconds(18));
        var discoveredDevices = DeviceLine.Matches(scan)
            .Select(match => (Address: NormalizeAddress(match.Groups["mac"].Value), Name: match.Groups["name"].Value.Trim()))
            .Where(device => device.Address.Length > 0)
            .ToArray();

        if (knownAddress.Length > 0)
        {
            var matchingAddress = discoveredDevices.FirstOrDefault(device =>
                string.Equals(device.Address, knownAddress, StringComparison.OrdinalIgnoreCase));
            if (matchingAddress.Address is not null)
            {
                _log.Write($"Konfigurierte MAC beim Scan gefunden: {matchingAddress.Address} ({matchingAddress.Name}).");
                return matchingAddress.Address;
            }
        }

        var matchingName = discoveredDevices.FirstOrDefault(device =>
            string.Equals(device.Name, settings.Name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (matchingName.Address is not null)
        {
            var addressNote = knownAddress.Length > 0 && !string.Equals(matchingName.Address, knownAddress, StringComparison.OrdinalIgnoreCase)
                ? $" (abweichend von konfigurierter MAC {knownAddress}; möglich ist eine private/wechselnde BLE-Adresse)"
                : "";
            _log.Write($"Bike beim Scan gefunden: {matchingName.Name} ({matchingName.Address}){addressNote}.");
            return matchingName.Address;
        }

        if (knownAddress.Length > 0)
        {
            _log.Write($"Gerät wurde beim Scan nicht gefunden; versuche konfigurierte MAC {knownAddress} als Fallback.");
            return knownAddress;
        }

        var scanDetails = FormatOutput(scan, "");
        _log.Write($"Scan-Ausgabe enthielt keinen Treffer für „{settings.Name}“.");
        throw new IOException(
            $"Gerät „{settings.Name}“ wurde beim Scan nicht gefunden." +
            (scanDetails.Length == 0 ? "" : $" Scan-Ausgabe: {scanDetails}"));
    }

    private async Task RunDeviceAsync(string address, CancellationToken cancellationToken)
    {
        try
        {
            var connectOutput = await RunProcessAsync(
                "bluetoothctl",
                ["--timeout", "20", "connect", address],
                cancellationToken,
                timeout: TimeSpan.FromSeconds(25));
            if (connectOutput.Contains("not available", StringComparison.OrdinalIgnoreCase) ||
                connectOutput.Contains("failed to connect", StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException($"BlueZ konnte {address} nicht verbinden: {FormatOutput(connectOutput, "")}");
            }

            var devicePath = await FindDevicePathAsync(address, cancellationToken);
            _log.Write($"BlueZ-Gerätepfad: {devicePath}.");
            var dataSource = await FindBikeDataCharacteristicAsync(devicePath, cancellationToken);
            _log.Write($"{dataSource.Protocol} gefunden: {dataSource.CharacteristicPath}.");
            await ReceiveNotificationsAsync(address, dataSource, cancellationToken);
        }
        finally
        {
            await RunProcessAsync(
                "bluetoothctl", ["disconnect", address], CancellationToken.None, allowFailure: true);
        }
    }

    private async Task ReceiveNotificationsAsync(
        string address,
        BikeDataSource dataSource,
        CancellationToken cancellationToken)
    {
        var connection = Connection.System;
        await connection.ConnectAsync();
        var objectPath = new ObjectPath(dataSource.CharacteristicPath);
        var characteristic = connection.CreateProxy<IGattCharacteristic>("org.bluez", objectPath);
        var cscParser = dataSource.IsFtms ? null : new CscMeasurementParser();
        var decodedMeasurementCount = 0;
        var malformedMeasurementCount = 0;
        var subscription = await characteristic.WatchPropertiesAsync(changes =>
        {
            if (changes.Changed.Length > 0)
            {
                _log.Write($"BlueZ PropertiesChanged: {string.Join(", ", changes.Changed.Select(change => change.Key))}.");
            }

            var notifying = changes.Changed.FirstOrDefault(change => change.Key == "Notifying");
            if (notifying.Key is not null)
            {
                _log.Write($"BlueZ Notifying-Status: {notifying.Value}.");
            }

            var changedValue = changes.Changed.FirstOrDefault(change => change.Key == "Value");
            if (changedValue.Key is null)
            {
                return;
            }

            if (changedValue.Value is not byte[] bytes)
            {
                _log.Write($"BlueZ Value-Signal enthält unerwarteten Typ: {changedValue.Value.GetType().FullName}.");
                return;
            }

            try
            {
                var telemetry = dataSource.IsFtms
                    ? FtmsIndoorBikeDataParser.Parse(bytes)
                    : cscParser!.Parse(bytes);
                TelemetryReceived?.Invoke(telemetry);
                decodedMeasurementCount++;
                _log.Write(
                    $"{dataSource.Protocol}-Messwert #{decodedMeasurementCount}: {Convert.ToHexString(bytes)}; " +
                    $"W={telemetry.RawWatts?.ToString(CultureInfo.InvariantCulture) ?? "n/v"}, " +
                    $"Kadenz={telemetry.CadenceRpm?.ToString(CultureInfo.InvariantCulture) ?? "n/v"} RPM, " +
                    $"Tempo={telemetry.SpeedKph?.ToString("0.0", CultureInfo.InvariantCulture) ?? "n/v"} km/h, " +
                    $"Distanz={telemetry.DistanceMeters?.ToString("0.0", CultureInfo.InvariantCulture) ?? "n/v"} m.");
                if (decodedMeasurementCount == 1)
                {
                    StatusChanged?.Invoke($"Verbunden – {address} ({dataSource.Protocol}, Daten empfangen)");
                }
                else if (decodedMeasurementCount % 25 == 0)
                {
                    _log.Write($"Telemetrie-Zwischenstand: {decodedMeasurementCount} Messungen.");
                }
            }
            catch (FormatException)
            {
                malformedMeasurementCount++;
                _log.Write(
                    $"Ungültige {dataSource.Protocol}-Benachrichtigung #{malformedMeasurementCount}: " +
                    $"{Convert.ToHexString(bytes)}.");
            }
        });

        try
        {
            await characteristic.StartNotifyAsync();
            StatusChanged?.Invoke($"Verbunden – {address} ({dataSource.Protocol})");
            _log.Write($"{dataSource.Protocol}-Benachrichtigungen aktiviert über dauerhaftes D-Bus-Abonnement für {address}.");
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
        finally
        {
            subscription.Dispose();
            try
            {
                await characteristic.StopNotifyAsync();
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _log.Write($"BlueZ StopNotify fehlgeschlagen: {exception.Message}");
            }

            _log.Write(
                $"D-Bus-Benachrichtigungen beendet: {decodedMeasurementCount} dekodierte Messungen, " +
                $"{malformedMeasurementCount} fehlerhafte Pakete.");
        }
    }

    private async Task<string> FindDevicePathAsync(string address, CancellationToken cancellationToken)
    {
        var targetSuffix = $"/dev_{address.Replace(':', '_')}";
        var tree = await RunProcessAsync("busctl", ["tree", "--list", "org.bluez"], cancellationToken);
        var devicePath = tree.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(path => path.EndsWith(targetSuffix, StringComparison.Ordinal));
        return devicePath ?? throw new IOException($"BlueZ hat das verbundene Gerät {address} nicht veröffentlicht.");
    }

    private async Task<BikeDataSource> FindBikeDataCharacteristicAsync(
        string devicePath,
        CancellationToken cancellationToken)
    {
        var tree = await RunProcessAsync("busctl", ["tree", "--list", "org.bluez"], cancellationToken);
        var paths = tree.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(path => path.StartsWith(devicePath + "/", StringComparison.Ordinal))
            .ToArray();

        var serviceUuids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var servicePath in paths.Where(path => ServicePath.IsMatch(path)))
        {
            var property = await RunProcessAsync(
                "busctl",
                ["get-property", "org.bluez", servicePath, "org.bluez.GattService1", "UUID"],
                cancellationToken,
                allowFailure: true);
            var match = CharacteristicValue.Match(property);
            if (match.Success)
            {
                serviceUuids[servicePath] = match.Groups["uuid"].Value;
            }
        }

        var characteristics = new List<(string Path, string Uuid, string ServiceUuid)>();
        foreach (var path in paths.Where(path => CscMeasurementValuePath.IsMatch(path)))
        {
            var servicePath = path[..path.LastIndexOf("/char", StringComparison.Ordinal)];
            if (!serviceUuids.TryGetValue(servicePath, out var serviceUuid))
            {
                continue;
            }

            var property = await RunProcessAsync(
                "busctl",
                ["get-property", "org.bluez", path, "org.bluez.GattCharacteristic1", "UUID"],
                cancellationToken,
                allowFailure: true);
            var match = CharacteristicValue.Match(property);
            if (match.Success)
            {
                characteristics.Add((path, match.Groups["uuid"].Value, serviceUuid));
            }
        }

        var ftms = characteristics.FirstOrDefault(item =>
            IsUuid(item.ServiceUuid, "1826") && IsUuid(item.Uuid, "2ad2"));
        if (ftms.Path is not null)
        {
            return new BikeDataSource(ftms.Path, true, "FTMS");
        }

        var csc = characteristics.FirstOrDefault(item =>
            IsUuid(item.ServiceUuid, "1816") && IsUuid(item.Uuid, "2a5b"));
        if (csc.Path is not null)
        {
            _log.Write("FTMS fehlt. Nutze CSC Measurement (0x2A5B); Watt werden vom Gerät nicht übertragen.");
            return new BikeDataSource(csc.Path, false, "CSC – Kadenz/Tempo");
        }

        var services = serviceUuids.Values.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var characteristicUuids = characteristics.Select(item => item.Uuid)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var serviceList = services.Length == 0
            ? "keine lesbaren Service-UUIDs"
            : string.Join(", ", services.Order(StringComparer.OrdinalIgnoreCase));
        var characteristicList = characteristicUuids.Length == 0
            ? "keine lesbaren Characteristic-UUIDs"
            : string.Join(", ", characteristicUuids.Order(StringComparer.OrdinalIgnoreCase));
        var errorMessage =
            "Weder FTMS (Service 0x1826 / Characteristic 0x2AD2) noch CSC Measurement " +
            $"(Service 0x1816 / Characteristic 0x2A5B) gefunden. " +
            $"Gefundene GATT-Services: {serviceList}. Gefundene Characteristics: {characteristicList}.";
        _log.Write(errorMessage);
        throw new IOException(errorMessage);
    }

    private static bool IsUuid(string value, string shortUuid) =>
        value.Equals(shortUuid, StringComparison.OrdinalIgnoreCase) ||
        value.Equals($"0000{shortUuid}-0000-1000-8000-00805f9b34fb", StringComparison.OrdinalIgnoreCase);

    private sealed record BikeDataSource(string CharacteristicPath, bool IsFtms, string Protocol);

    private async Task<string> RunProcessAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken,
        bool allowFailure = false,
        TimeSpan? timeout = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        _log.Write($"Starte Prozess: {fileName} {string.Join(' ', arguments)}");
        try
        {
            if (!process.Start())
            {
                throw new IOException($"Der Prozess „{fileName}“ konnte nicht gestartet werden.");
            }
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            throw new IOException($"„{fileName}“ wurde nicht gefunden. Prüfe die installierten BlueZ-Systempakete.", exception);
        }

        process.StandardInput.Close();
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        using var timeoutSource = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(30));
        using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, timeoutSource.Token);
        try
        {
            await process.WaitForExitAsync(linkedSource.Token);
        }
        catch (OperationCanceledException)
        {
            StopProcess(process);
            await process.WaitForExitAsync(CancellationToken.None);
            var timedOutOutput = await outputTask;
            var timedOutError = await errorTask;
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            var details = FormatOutput(timedOutOutput, timedOutError);
            _log.Write($"Zeitlimit ({timeout ?? TimeSpan.FromSeconds(30)}) überschritten: {fileName}; Ausgabe: {details}");
            throw new IOException(
                $"Zeitüberschreitung beim Aufruf von {fileName} nach {timeout ?? TimeSpan.FromSeconds(30)}." +
                (details.Length == 0 ? "" : $" Ausgabe: {details}"));
        }
        finally
        {
            StopProcess(process);
        }

        var output = await outputTask;
        var error = await errorTask;
        _log.Write($"Prozess beendet (Exit {process.ExitCode}): {fileName}; Ausgabe: {FormatOutput(output, error)}");
        if (process.ExitCode != 0 && !allowFailure)
        {
            throw new IOException(string.IsNullOrWhiteSpace(error) ? output.Trim() : error.Trim());
        }

        return output + Environment.NewLine + error;
    }

    private static string FormatOutput(string output, string error)
    {
        var combined = string.Join(" | ", new[] { output.Trim(), error.Trim() }.Where(value => value.Length > 0));
        return combined.Length <= 1200 ? combined : combined[..1200] + " … [gekürzt]";
    }

    private static void StopProcess(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
        }
    }

    private static string NormalizeAddress(string address) =>
        string.Concat(address.Where(char.IsAsciiHexDigit)).ToUpperInvariant() is { Length: 12 } normalized
            ? string.Join(':', Enumerable.Range(0, 6).Select(index => normalized.Substring(index * 2, 2)))
            : string.Empty;

    [DBusInterface("org.bluez.GattCharacteristic1")]
    public interface IGattCharacteristic : IDBusObject
    {
        Task StartNotifyAsync();
        Task StopNotifyAsync();
        Task<IDisposable> WatchPropertiesAsync(Action<PropertyChanges> handler);
    }
}
