using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using OmtCaptureStudio.ViewModels;
using OmtCaptureStudio.Views;

namespace OmtCaptureStudio;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;

    public MainWindow() : this(new MainWindowViewModel())
    {
    }

    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;

        // ADR-0011: only CAPTURE mode hosts a VideoSurface (viewport + VU meter). Broadcast mode shows
        // its compact control strip alone, so the window wires the capture surface when Capture mode is
        // live and NOTHING otherwise — the picker and Broadcast mode both yield null, leaving the
        // frame/level events unhooked. The ViewModel raises the same events as before; only their
        // destination moved.
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        WireVideoSurface();
        ApplyModeWindowSize();

        // Platform storage provider dialog hook
        _viewModel.PickFolderAsync = async currentFolder =>
        {
            var options = new FolderPickerOpenOptions
            {
                Title = "Select Destination Folder for Recordings",
                AllowMultiple = false
            };

            if (!string.IsNullOrWhiteSpace(currentFolder) && Directory.Exists(currentFolder))
            {
                var folder = await StorageProvider.TryGetFolderFromPathAsync(currentFolder);
                if (folder != null)
                {
                    options.SuggestedStartLocation = folder;
                }
            }

            var result = await StorageProvider.OpenFolderPickerAsync(options);
            return result is { Count: > 0 }
                ? result[0].TryGetLocalPath() ?? result[0].Path.LocalPath
                : null;
        };

        // Window close requested by ViewModel
        _viewModel.RequestClose += OnRequestClose;

        Closing += MainWindow_Closing;
        KeyDown += MainWindow_KeyDown;
    }

    private VideoSurface? _wiredSurface;

    // TASK-BROADCAST-WINDOW-CAP: Broadcast mode is capped at the owner's red-box size - a 421x478 content
    // region plus the 32px shared status bar, i.e. 421x510 of CLIENT area (Avalonia Width/Height are client
    // sizes, so the ~437x549 outer frame that follows is expected).
    private const double BroadcastCapWidth = 421;
    private const double BroadcastCapHeight = 510;

    private bool _broadcastWindowCapActive;
    private double _preCapWidth;
    private double _preWindowHeight;
    private double _preMinWidth;
    private double _preMinHeight;
    private double _preMaxWidth = double.PositiveInfinity;
    private double _preMaxHeight = double.PositiveInfinity;

    private void OnMonitoringToggled(bool enabled)
    {
        _viewModel.SetAudioMonitoring(enabled);
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.IsCaptureModeVisible)
            or nameof(MainWindowViewModel.IsBroadcastModeVisible))
        {
            WireVideoSurface();
            ApplyModeWindowSize();
        }
    }

    /// <summary>
    /// ADR-0011: points the frame/level events at the CAPTURE mode surface while Capture mode is showing.
    /// Idempotent — re-wiring to the same surface is a no-op, so a duplicate notification costs nothing.
    /// Broadcast mode and the picker host no VideoSurface, so they yield null and the events are unhooked.
    /// </summary>
    private void WireVideoSurface()
    {
        // TASK-BROADCAST-NO-SURFACE: Broadcast mode hosts no VideoSurface, so that arm is gone.
        // Capture mode is the ONLY mode that wires a surface; the picker and Broadcast mode both fall
        // through to null and the events stay unhooked.
        VideoSurface? surface = _viewModel.IsCaptureModeVisible ? CaptureView?.Surface : null;

        if (ReferenceEquals(surface, _wiredSurface))
        {
            return;
        }

        UnwireVideoSurface();
        _wiredSurface = surface;
        if (surface == null)
        {
            return;
        }

        _viewModel.VideoFrameReceived += surface.Viewport.UpdateFrame;
        _viewModel.ViewportClearRequested += surface.Viewport.Clear;
        _viewModel.AudioLevelsUpdated += surface.Meter.UpdateLevels;
        _viewModel.MetersResetRequested += surface.Meter.ResetMeters;
        surface.Meter.MonitoringToggled += OnMonitoringToggled;
    }

    private void UnwireVideoSurface()
    {
        if (_wiredSurface == null)
        {
            return;
        }

        _viewModel.VideoFrameReceived -= _wiredSurface.Viewport.UpdateFrame;
        _viewModel.ViewportClearRequested -= _wiredSurface.Viewport.Clear;
        _viewModel.AudioLevelsUpdated -= _wiredSurface.Meter.UpdateLevels;
        _viewModel.MetersResetRequested -= _wiredSurface.Meter.ResetMeters;
        _wiredSurface.Meter.MonitoringToggled -= OnMonitoringToggled;
        _wiredSurface = null;
    }

    /// <summary>
    /// ADR-0011: the ONE window is capped while Broadcast mode is showing, and returned to whatever the
    /// operator had before on the way out (picker or Capture). Idempotent, like <see cref="WireVideoSurface"/>:
    /// a duplicate PropertyChanged is a no-op, so re-entrant notifications cost nothing.
    /// <para>The pre-switch metrics are SAVED, not assumed: an operator who maximised or resized the Capture
    /// window gets that geometry back, and the 950x650 Capture floor is restored with it.</para>
    /// </summary>
    private void ApplyModeWindowSize()
    {
        bool cap = _viewModel.IsBroadcastModeVisible;
        if (cap == _broadcastWindowCapActive)
        {
            return;
        }

        if (cap)
        {
            _preCapWidth = Width;
            _preWindowHeight = Height;
            _preMinWidth = MinWidth;
            _preMinHeight = MinHeight;
            _preMaxWidth = MaxWidth;
            _preMaxHeight = MaxHeight;

            // Order matters: Min must drop below the cap BEFORE Width is assigned, or the 950x650 Capture
            // floor would clamp the window straight back up.
            MinWidth = BroadcastCapWidth;
            MinHeight = BroadcastCapHeight;
            MaxWidth = BroadcastCapWidth;
            MaxHeight = BroadcastCapHeight;
            Width = BroadcastCapWidth;
            Height = BroadcastCapHeight;
        }
        else
        {
            // Clear the caps FIRST so the restore is not clamped by the value being replaced.
            MaxWidth = _preMaxWidth;
            MaxHeight = _preMaxHeight;
            MinWidth = _preMinWidth;
            MinHeight = _preMinHeight;
            Width = _preCapWidth;
            Height = _preWindowHeight;
        }

        _broadcastWindowCapActive = cap;
    }

    private void OnRequestClose()
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Close();
        }
        else
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(Close);
        }
    }

    private void MainWindow_Closing(object? sender, WindowClosingEventArgs e)
    {
        if (_viewModel.IsRecording && !_viewModel.IsSafeExitConfirmed)
        {
            e.Cancel = true;
            _viewModel.IsRecordingCloseOverlayVisible = true;
            _viewModel.IsStopAndExitEnabled = true;
            _viewModel.IsKeepRecordingEnabled = true;
            _viewModel.StopAndExitButtonText = "Stop & Exit";
            BtnKeepRecording.Focus();
            _viewModel.StatusText = "Warning: Active recording in progress. Safe exit confirmation required.";
            return;
        }

        // Cleanly unhook all view event subscriptions to prevent memory leaks
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        UnwireVideoSurface();
        _viewModel.RequestClose -= OnRequestClose;
        Closing -= MainWindow_Closing;
        KeyDown -= MainWindow_KeyDown;
        _viewModel.PickFolderAsync = null;
        _viewModel.Dispose();
    }

    private void MainWindow_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled) return;

        if (_viewModel.IsRecordingCloseOverlayVisible)
        {
            if (e.Key == Key.Escape)
            {
                _viewModel.KeepRecordingCommand.Execute(null);
            }
            else if (e.Key == Key.Tab)
            {
                // Focus trap: toggle focus between the two modal buttons so Tab / Shift+Tab
                // cycles cleanly inside the dialog and never escapes to background controls.
                if (BtnKeepRecording.IsFocused)
                {
                    BtnStopAndExit.Focus();
                }
                else
                {
                    BtnKeepRecording.Focus();
                }
            }
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Control && (e.Key == Key.Enter || e.Key == Key.Return))
        {
            _viewModel.ToggleConnectCommand.Execute(null);
            e.Handled = true;
        }
    }
}
