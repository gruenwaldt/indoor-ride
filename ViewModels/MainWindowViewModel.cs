using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Avalonia.Threading;
using IndoorRide.Models;
using IndoorRide.Services;

namespace IndoorRide.ViewModels;

public sealed class MainWindowViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly IIndoorBikeService _bike;
    private readonly DeviceSettingsStore _settingsStore;
    private readonly DiagnosticLog _diagnosticLog;
    private readonly RideRecorder _recorder = new();
    private readonly Func<string, Task<string?>> _savePathPicker;
    private readonly DispatcherTimer _timer;
    private CancellationTokenSource? _connectionCancellation;
    private Task? _connectionTask;
    private string _deviceName;
    private string _macAddress;
    private decimal _powerFactor;
    private string _connectionStatus = "Getrennt";
    private string _statusMessage = "Bike verbinden, Aufzeichnung starten und anschließend als TCX speichern.";
    private string _cadenceText = "—";
    private string _speedText = "—";
    private string _distanceText = "—";
    private string _elapsedText = "00:00:00";
    private string _diagnosticText = "";
    private string _telemetryStatus = "Warte auf Sensordaten";
    private bool _isConnected;
    private bool _isConnecting;
    private bool _isRecording;
    private bool _isPaused;
    private bool _hasSession;
    private bool _pausedForInactivity;
    private bool _sessionStopped;
    private bool _stationaryIndicatorsCleared;
    private DateTimeOffset? _lastMotionAt;
    private double? _lastRecordedDistanceMeters;
    private string? _recoveryFilePath;
    private int _lastRecoverySampleCount;
    private bool _recoveryFileLogged;
    private readonly Queue<double> _cadenceHistory = new();
    private IReadOnlyList<double> _cadenceGraphValues = Array.Empty<double>();

    public MainWindowViewModel(
        IIndoorBikeService bike,
        DeviceSettingsStore settingsStore,
        DiagnosticLog diagnosticLog,
        Func<string, Task<string?>> savePathPicker)
    {
        _bike = bike;
        _settingsStore = settingsStore;
        _diagnosticLog = diagnosticLog;
        _savePathPicker = savePathPicker;

        DeviceSettings settings;
        try
        {
            settings = settingsStore.Load();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            settings = new DeviceSettings();
            _statusMessage = $"Konfiguration konnte nicht gelesen werden: {exception.Message}";
        }

        _deviceName = settings.Name;
        _macAddress = settings.MacAddress;
        _powerFactor = Math.Clamp(settings.PowerFactor, 0.01m, 5m);

        ConnectCommand = new AsyncCommand(() => ConnectAsync(), () => !IsConnecting && !IsConnected);
        DisconnectCommand = new AsyncCommand(DisconnectAsync, () => IsConnecting || IsConnected);
        StartCommand = new RelayCommand(Start, () => IsConnected && !IsRecording);
        PauseCommand = new RelayCommand(Pause, () => IsRecording || _pausedForInactivity);
        ResumeCommand = new RelayCommand(Resume, () => IsPaused);
        StopCommand = new AsyncCommand(StopAsync, () => HasSession && (IsRecording || IsPaused));
        SaveCommand = new AsyncCommand(SaveAsync, () => HasSession);

        _bike.StatusChanged += OnConnectionStatusChanged;
        _bike.TelemetryReceived += OnTelemetryReceived;
        _diagnosticLog.EntryAdded += OnDiagnosticEntryAdded;
        _diagnosticLog.Write($"Anwendung gestartet. Logdatei: {_diagnosticLog.FilePath}");
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => UpdateElapsed();
        _timer.Start();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ICommand ConnectCommand { get; }
    public ICommand DisconnectCommand { get; }
    public ICommand StartCommand { get; }
    public ICommand PauseCommand { get; }
    public ICommand ResumeCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand SaveCommand { get; }
    public ObservableCollection<string> DiagnosticEntries { get; } = [];
    public string DiagnosticLogPath => _diagnosticLog.FilePath;

    public string DeviceName
    {
        get => _deviceName;
        set => SetField(ref _deviceName, value);
    }

    public string MacAddress
    {
        get => _macAddress;
        set => SetField(ref _macAddress, value);
    }

    public decimal PowerFactor
    {
        get => _powerFactor;
        set
        {
            var boundedValue = Math.Clamp(value, 0.01m, 5m);
            if (SetField(ref _powerFactor, boundedValue))
            {
                SaveSettings();
            }
        }
    }

    public string ConnectionStatus
    {
        get => _connectionStatus;
        private set
        {
            if (SetField(ref _connectionStatus, value))
            {
                IsConnected = value.StartsWith("Verbunden", StringComparison.Ordinal);
            }
        }
    }

    public string StatusMessage { get => _statusMessage; private set => SetField(ref _statusMessage, value); }
    public string CadenceText { get => _cadenceText; private set => SetField(ref _cadenceText, value); }
    public IReadOnlyList<double> CadenceGraphValues
    {
        get => _cadenceGraphValues;
        private set => SetField(ref _cadenceGraphValues, value);
    }
    public string SpeedText { get => _speedText; private set => SetField(ref _speedText, value); }
    public string DistanceText { get => _distanceText; private set => SetField(ref _distanceText, value); }
    public string ElapsedText { get => _elapsedText; private set => SetField(ref _elapsedText, value); }
    public string DiagnosticText { get => _diagnosticText; private set => SetField(ref _diagnosticText, value); }
    public string TelemetryStatus { get => _telemetryStatus; private set => SetField(ref _telemetryStatus, value); }

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (SetField(ref _isConnected, value))
            {
                RefreshCommands();
            }
        }
    }

    public bool IsConnecting
    {
        get => _isConnecting;
        private set
        {
            if (SetField(ref _isConnecting, value))
            {
                RefreshCommands();
            }
        }
    }

    public bool IsRecording
    {
        get => _isRecording;
        private set
        {
            if (SetField(ref _isRecording, value))
            {
                RefreshCommands();
            }
        }
    }

    public bool IsPaused
    {
        get => _isPaused;
        private set
        {
            if (SetField(ref _isPaused, value))
            {
                RefreshCommands();
            }
        }
    }

    public bool HasSession
    {
        get => _hasSession;
        private set
        {
            if (SetField(ref _hasSession, value))
            {
                RefreshCommands();
            }
        }
    }

    public Task ConnectOnStartupAsync() => ConnectAsync(startup: true);

    private async Task ConnectAsync(bool startup = false)
    {
        SaveSettings();
        _diagnosticLog.Write(startup
            ? "Automatische Verbindung beim Anwendungsstart angefordert."
            : "Verbinden-Schaltfläche betätigt.");
        IsConnecting = true;
        _connectionCancellation = new CancellationTokenSource();
        _connectionTask = RunConnectionAsync(
            new DeviceSettings { Name = DeviceName.Trim(), MacAddress = MacAddress.Trim(), PowerFactor = PowerFactor },
            _connectionCancellation.Token);
        await Task.Yield();
    }

    private async Task RunConnectionAsync(DeviceSettings settings, CancellationToken cancellationToken)
    {
        try
        {
            await _bike.RunAsync(settings, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            _diagnosticLog.Write($"Unerwarteter Verbindungsfehler: {exception}");
            Dispatcher.UIThread.Post(() =>
            {
                ConnectionStatus = "Getrennt";
                StatusMessage = $"Verbindungsfehler: {exception.Message}";
            });
        }
        finally
        {
            Dispatcher.UIThread.Post(() => IsConnecting = false);
        }
    }

    private async Task DisconnectAsync()
    {
        await StopAndExportAsync();

        _connectionCancellation?.Cancel();
        if (_connectionTask is not null)
        {
            await _connectionTask;
        }

        _connectionCancellation?.Dispose();
        _connectionCancellation = null;
        _connectionTask = null;
        IsConnected = false;
        IsConnecting = false;
        ConnectionStatus = "Getrennt";
    }

    private void Start()
    {
        _recorder.Start();
        _recoveryFilePath = null;
        _lastRecoverySampleCount = 0;
        _recoveryFileLogged = false;
        _lastMotionAt = DateTimeOffset.UtcNow;
        _stationaryIndicatorsCleared = false;
        _pausedForInactivity = false;
        _sessionStopped = false;
        IsRecording = true;
        IsPaused = false;
        HasSession = true;
        StatusMessage = "Aufzeichnung läuft – warte auf Sensordaten.";
        _diagnosticLog.Write("Aufzeichnung gestartet.");
        UpdateElapsed();
    }

    private void Pause()
    {
        _recorder.Pause();
        PersistRecoverySnapshot(force: true);
        _pausedForInactivity = false;
        RefreshCommands();
        IsRecording = false;
        IsPaused = true;
        StatusMessage = $"Aufzeichnung pausiert. Gespeicherte Messpunkte: {_recorder.SampleCount}.";
        _diagnosticLog.Write($"Aufzeichnung pausiert; {_recorder.SampleCount} Messpunkte.");
        UpdateElapsed();
    }

    private void Resume()
    {
        _recorder.Resume();
        _lastMotionAt = DateTimeOffset.UtcNow;
        _stationaryIndicatorsCleared = false;
        _pausedForInactivity = false;
        IsRecording = true;
        IsPaused = false;
        StatusMessage = "Aufzeichnung läuft – warte auf Sensordaten.";
        _diagnosticLog.Write("Aufzeichnung fortgesetzt.");
    }

    private async Task StopAsync()
    {
        await StopAndExportAsync();
    }

    private async Task StopAndExportAsync()
    {
        if (!HasSession || _sessionStopped)
        {
            return;
        }

        _recorder.Stop();
        PersistRecoverySnapshot(force: true);
        _pausedForInactivity = false;
        _sessionStopped = true;
        IsRecording = false;
        IsPaused = false;
        HasSession = true;
        StatusMessage = $"Aufzeichnung gestoppt: {_recorder.SampleCount} Messpunkte. TCX-Export läuft …";
        _diagnosticLog.Write($"Aufzeichnung gestoppt; {_recorder.SampleCount} Messpunkte.");
        UpdateElapsed();
        await ExportAutomaticallyAsync();
    }

    private async Task ExportAutomaticallyAsync()
    {
        var snapshot = _recorder.Snapshot();
        try
        {
            var downloadsPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            Directory.CreateDirectory(downloadsPath);
            var baseName = $"indoor-ride-{snapshot.StartedAt.ToLocalTime():yyyy-MM-dd-HHmmss}";
            var filePath = Path.Combine(downloadsPath, $"{baseName}.tcx");
            for (var suffix = 1; File.Exists(filePath); suffix++)
            {
                filePath = Path.Combine(downloadsPath, $"{baseName}-{suffix:00}.tcx");
            }

            TcxExporter.Export(snapshot, filePath);
            var recoveryRemoved = RemoveRecoveryFile();
            StatusMessage = recoveryRemoved
                ? $"TCX automatisch gespeichert: {filePath}"
                : $"TCX gespeichert: {filePath}. Wiederherstellungsdatei bleibt erhalten: {_recoveryFilePath}";
            _diagnosticLog.Write($"TCX automatisch exportiert: {filePath}; {snapshot.Samples.Count} Messpunkte.");
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            StatusMessage = $"Automatischer TCX-Export fehlgeschlagen: {exception.Message}";
            if (_recoveryFilePath is not null && File.Exists(_recoveryFilePath))
            {
                StatusMessage += $" Wiederherstellungsdatei bleibt erhalten: {_recoveryFilePath}";
            }
            _diagnosticLog.Write($"Automatischer TCX-Export fehlgeschlagen: {exception}");
        }
    }

    private void PersistRecoverySnapshot(bool force = false)
    {
        var sampleCount = _recorder.SampleCount;
        if (sampleCount == 0 || (!force && sampleCount - _lastRecoverySampleCount < 5))
        {
            return;
        }

        try
        {
            var snapshot = _recorder.Snapshot();
            var downloadsPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            Directory.CreateDirectory(downloadsPath);
            _recoveryFilePath ??= GetAvailableRecoveryPath(downloadsPath, snapshot.StartedAt);
            TcxExporter.ExportAtomically(snapshot, _recoveryFilePath);
            _lastRecoverySampleCount = sampleCount;
            if (!_recoveryFileLogged)
            {
                _diagnosticLog.Write($"Wiederherstellungs-TCX aktualisiert: {_recoveryFilePath}; {sampleCount} Messpunkte.");
                _recoveryFileLogged = true;
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            StatusMessage = $"Wiederherstellungsdatei konnte nicht aktualisiert werden: {exception.Message}";
            _diagnosticLog.Write($"Wiederherstellungs-TCX fehlgeschlagen: {exception}");
        }
    }

    private static string GetAvailableRecoveryPath(string directory, DateTimeOffset startedAt)
    {
        var baseName = $"indoor-ride-{startedAt.ToLocalTime():yyyy-MM-dd-HHmmss}-recovery";
        var filePath = Path.Combine(directory, $"{baseName}.tcx");
        for (var suffix = 1; File.Exists(filePath); suffix++)
        {
            filePath = Path.Combine(directory, $"{baseName}-{suffix:00}.tcx");
        }

        return filePath;
    }

    private bool RemoveRecoveryFile()
    {
        if (_recoveryFilePath is null)
        {
            return true;
        }

        if (!File.Exists(_recoveryFilePath))
        {
            _recoveryFilePath = null;
            _lastRecoverySampleCount = 0;
            _recoveryFileLogged = false;
            return true;
        }

        try
        {
            File.Delete(_recoveryFilePath);
            _diagnosticLog.Write($"Wiederherstellungs-TCX nach erfolgreichem Export entfernt: {_recoveryFilePath}");
            _recoveryFilePath = null;
            _lastRecoverySampleCount = 0;
            _recoveryFileLogged = false;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _diagnosticLog.Write($"Wiederherstellungs-TCX konnte nicht entfernt werden: {exception}");
            return false;
        }
    }

    private async Task SaveAsync()
    {
        try
        {
            var defaultName = $"indoor-ride-{DateTime.Now:yyyy-MM-dd-HHmm}.tcx";
            var path = await _savePathPicker(defaultName);
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            TcxExporter.Export(_recorder.Snapshot(), path);
            StatusMessage = $"TCX-Datei gespeichert: {path}";
            _diagnosticLog.Write($"TCX exportiert: {path}; {_recorder.SampleCount} Messpunkte.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusMessage = $"Datei konnte nicht gespeichert werden: {exception.Message}";
        }
    }

    private void OnConnectionStatusChanged(string status) =>
        Dispatcher.UIThread.Post(() =>
        {
            _diagnosticLog.Write($"Verbindungsstatus: {status}");
            ConnectionStatus = status;
            if (status.Contains("CSC", StringComparison.OrdinalIgnoreCase))
            {
                TelemetryStatus = "CSC aktiv – warte auf Pedal-/Radumdrehungen";
                StatusMessage = "Mit CSC verbunden. Kadenz und ggf. Geschwindigkeit werden aufgezeichnet; CSC liefert keine Wattwerte.";
            }

            if (!status.StartsWith("Verbunden", StringComparison.Ordinal))
            {
                StatusMessage = status;
            }
        });

    private void OnDiagnosticEntryAdded(string entry) =>
        Dispatcher.UIThread.Post(() =>
        {
            DiagnosticEntries.Add(entry);
            while (DiagnosticEntries.Count > 150)
            {
                DiagnosticEntries.RemoveAt(0);
            }

            DiagnosticText = string.Join(Environment.NewLine, DiagnosticEntries);
        });

    private void OnTelemetryReceived(BikeTelemetry telemetry) =>
        Dispatcher.UIThread.Post(() =>
        {
            var now = DateTimeOffset.UtcNow;
            var hasMovement = telemetry.CadenceRpm is > 0 ||
                              telemetry.SpeedKph is > 0 ||
                              telemetry.DistanceMeters is { } movementDistance &&
                              _lastRecordedDistanceMeters is { } previousDistance &&
                              movementDistance > previousDistance;

            if (telemetry.DistanceMeters is { } currentDistance)
            {
                _lastRecordedDistanceMeters = currentDistance;
            }

            if (hasMovement)
            {
                _lastMotionAt = now;
                _stationaryIndicatorsCleared = false;
                if (!HasSession && !_sessionStopped)
                {
                    _recorder.Start();
                    HasSession = true;
                    IsRecording = true;
                    IsPaused = false;
                    _diagnosticLog.Write("Bewegung erkannt; Aufzeichnung automatisch gestartet.");
                    StatusMessage = "Bewegung erkannt – Aufzeichnung läuft automatisch.";
                }
                else if (_pausedForInactivity)
                {
                    _recorder.Resume();
                    _pausedForInactivity = false;
                    IsRecording = true;
                    IsPaused = false;
                    _diagnosticLog.Write("Bewegung wieder erkannt; Aufzeichnung automatisch fortgesetzt.");
                    StatusMessage = "Bewegung wieder erkannt – Aufzeichnung fortgesetzt.";
                }
            }

            if (IsRecording && hasMovement)
            {
                _recorder.Add(telemetry, PowerFactor);
                PersistRecoverySnapshot();
            }

            if (hasMovement && telemetry.CadenceRpm is { } cadence)
            {
                CadenceText = cadence.ToString(CultureInfo.InvariantCulture);
            }

            if (telemetry.CadenceRpm is { } graphCadence)
            {
                AddCadenceSample(hasMovement ? graphCadence : 0);
            }

            if (hasMovement && telemetry.SpeedKph is { } speed)
            {
                var approximation = ConnectionStatus.Contains("CSC", StringComparison.OrdinalIgnoreCase) ? "~" : "";
                SpeedText = $"{approximation}{speed:0.0} km/h";
            }

            if (telemetry.DistanceMeters is { } distance)
            {
                DistanceText = $"{distance / 1000d:0.00} km";
            }

            if (hasMovement)
            {
                TelemetryStatus = $"Bewegung erkannt · {_recorder.SampleCount} Messpunkte";
            }
        });

    private void UpdateElapsed()
    {
        var elapsed = _recorder.Elapsed;
        ElapsedText = $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";

        if (IsConnected && !_stationaryIndicatorsCleared && _lastMotionAt is { } lastMotion &&
            DateTimeOffset.UtcNow - lastMotion >= TimeSpan.FromSeconds(5))
        {
            _stationaryIndicatorsCleared = true;
            CadenceText = "0";
            AddCadenceSample(0);
            var approximation = ConnectionStatus.Contains("CSC", StringComparison.OrdinalIgnoreCase) ? "~" : "";
            SpeedText = $"{approximation}0.0 km/h";
            TelemetryStatus = "Stillstand erkannt · keine Bewegung seit 5 s";
            if (IsRecording)
            {
                _recorder.Pause();
                PersistRecoverySnapshot(force: true);
                _pausedForInactivity = true;
                IsRecording = false;
                IsPaused = true;
                StatusMessage = $"Keine Bewegung seit 5 s – Aufzeichnung pausiert. " +
                                $"Gespeicherte Messpunkte: {_recorder.SampleCount}.";
                _diagnosticLog.Write(
                    $"Seit 5 s keine Bewegung; Aufzeichnung automatisch pausiert bei {_recorder.SampleCount} Messpunkten.");
            }
            else
            {
                _diagnosticLog.Write("Seit 5 s keine Bewegung; Live-Kadenz und -Geschwindigkeit auf 0 gesetzt.");
            }
        }
    }

    private void AddCadenceSample(double cadence)
    {
        _cadenceHistory.Enqueue(Math.Max(0, cadence));
        while (_cadenceHistory.Count > 60)
        {
            _cadenceHistory.Dequeue();
        }

        CadenceGraphValues = _cadenceHistory.ToArray();
    }

    private void SaveSettings()
    {
        try
        {
            _settingsStore.Save(new DeviceSettings
            {
                Name = DeviceName.Trim(),
                MacAddress = MacAddress.Trim(),
                PowerFactor = PowerFactor
            });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusMessage = $"Konfiguration konnte nicht gespeichert werden: {exception.Message}";
        }
    }

    private void RefreshCommands()
    {
        ((AsyncCommand)ConnectCommand).RaiseCanExecuteChanged();
        ((AsyncCommand)DisconnectCommand).RaiseCanExecuteChanged();
        ((RelayCommand)StartCommand).RaiseCanExecuteChanged();
        ((RelayCommand)PauseCommand).RaiseCanExecuteChanged();
        ((RelayCommand)ResumeCommand).RaiseCanExecuteChanged();
        ((AsyncCommand)StopCommand).RaiseCanExecuteChanged();
        ((AsyncCommand)SaveCommand).RaiseCanExecuteChanged();
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        _timer.Stop();
        _bike.StatusChanged -= OnConnectionStatusChanged;
        _bike.TelemetryReceived -= OnTelemetryReceived;
        _diagnosticLog.EntryAdded -= OnDiagnosticEntryAdded;
        _diagnosticLog.Write("Anwendung wird beendet.");
        await DisconnectAsync();
    }
}

public sealed class RelayCommand(Action execute, Func<bool> canExecute) : ICommand
{
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => canExecute();
    public void Execute(object? parameter) => execute();
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public sealed class AsyncCommand(Func<Task> execute, Func<bool> canExecute) : ICommand
{
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => canExecute();
    public async void Execute(object? parameter) => await execute();
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
