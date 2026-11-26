using Avalonia.Controls;
using Avalonia.Platform.Storage;
using System.ComponentModel;
using IndoorRide.Services;
using IndoorRide.ViewModels;

namespace IndoorRide;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private bool _shutdownInProgress;
    private bool _allowClose;

    public MainWindow()
    {
        InitializeComponent();
        var diagnosticLog = new DiagnosticLog();
        _viewModel = new MainWindowViewModel(
            new BluezFtmsBikeService(diagnosticLog),
            new DeviceSettingsStore(),
            diagnosticLog,
            PickSavePathAsync);
        DataContext = _viewModel;
        Opened += async (_, _) => await _viewModel.ConnectOnStartupAsync();
        Closing += OnClosing;
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
        {
            return;
        }

        e.Cancel = true;
        if (_shutdownInProgress)
        {
            return;
        }

        _shutdownInProgress = true;
        try
        {
            await _viewModel.DisposeAsync();
        }
        finally
        {
            _allowClose = true;
            Close();
        }
    }

    private async Task<string?> PickSavePathAsync(string suggestedName)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Indoor-Ride-TCX speichern",
            SuggestedFileName = suggestedName,
            DefaultExtension = "tcx",
            FileTypeChoices = [new FilePickerFileType("Training Center XML") { Patterns = ["*.tcx"] }]
        });
        return file?.Path.LocalPath;
    }
}
