using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using VideotekaStudio.App.Services;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App;

public partial class LiveCaptureWindow : Window
{
    private readonly LiveCaptureDeviceService _devices = new();
    private readonly LiveCapturePreferencesService _preferencesService = new();
    private readonly LiveCapturePreferences _savedPreferences;
    private readonly LiveCaptureSession _session = new();
    private WriteableBitmap _previewBitmap;
    private int _previewWidth = LiveCaptureSession.MaxPreviewWidth;
    private int _previewHeight = LiveCaptureSession.MaxPreviewHeight;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _monitorGainTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Stopwatch _recordingClock = new();
    private readonly Stopwatch _previewRateClock = Stopwatch.StartNew();
    private readonly SemaphoreSlim _previewGate = new(1, 1);
    private CapturePreviewFrame? _latestPreviewFrame;
    private int _frameDispatchQueued;
    private int _displayedFrames;
    private Process? _monitorProcess;
    private readonly LiveAudioLevelMonitor _levelMonitor = new();
    private string? _meteredSource;
    private double _meterLeft;
    private double _meterRight;
    private DateTime _clippedUntil;
    private string? _activeRecordingPath;
    private bool _loadingInputs;
    private bool _stoppingRecording;
    private bool _saving;
    private bool _closed;
    private bool _startingRecording;
    private bool _inputsLoaded;
    private string? _audioDiscoveryError;

    public Func<string, Task>? RecordingSavedAsync { get; set; }

    public string? PendingTemporaryPath { get; private set; }
    public double InputGainDb => InputGainSlider.Value;

    private static string VideoApi => OperatingSystem.IsWindows() ? "DirectShow" : "V4L2";

    public LiveCaptureWindow() : this(null)
    {
    }

    public LiveCaptureWindow(double? inputGainDb)
    {
        _savedPreferences = _preferencesService.Load();
        InitializeComponent();
        if (OperatingSystem.IsWindows())
        {
            CaptureApiText.Text = "DirectShow video · DirectShow sound";
            PreviewHintText.Text = $"Select a {VideoApi} video input";
        }
        InputGainSlider.Value = LiveCaptureSession.ClampInputGain(inputGainDb ?? _savedPreferences.InputGainDb);
        _previewBitmap = new WriteableBitmap(
            new PixelSize(_previewWidth, _previewHeight),
            new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        CapturePreviewImage.Source = _previewBitmap;
        _session.FrameReady += Session_OnFrameReady;
        _levelMonitor.LevelsReady += (_, levels) => Dispatcher.UIThread.Post(() =>
        {
            if (!_closed) ShowInputLevels(levels);
        });
        _timer.Tick += Timer_OnTick;
        _monitorGainTimer.Tick += (_, _) =>
        {
            _monitorGainTimer.Stop();
            UpdateAudioMonitor();
        };
        _timer.Start();
        Opened += async (_, _) => await RefreshInputsAsync();
        Closing += (_, e) =>
        {
            if (_session.IsRecording || _startingRecording || _stoppingRecording || _saving)
            {
                e.Cancel = true;
                CaptureStatusText.Text = "Stop and save the recording before closing this window.";
                return;
            }
            SavePreferences();
            _closed = true;
            _timer.Stop();
            _monitorGainTimer.Stop();
            StopAudioMonitor();
            StopLevelMeter();
            _ = _session.StopPreviewAsync();
            _previewBitmap.Dispose();
        };
    }

    private async void RefreshInputsButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await RefreshInputsAsync();

    private async Task RefreshInputsAsync()
    {
        if (_session.IsRecording || _saving) return;
        var previousVideo = VideoInputCombo.SelectedItem as CaptureVideoInput;
        var previousMode = VideoModeCombo.SelectedItem as CaptureVideoMode;
        var preferredVideoPath = previousVideo?.Path ?? _savedPreferences.VideoDevicePath;
        var preferredAudioName = (AudioInputCombo.SelectedItem as CaptureAudioInput)?.Name ??
            _savedPreferences.AudioSourceName;
        var monitorRequested = _inputsLoaded ? MonitorAudioCheck.IsChecked == true : _savedPreferences.MonitorAudio;
        RefreshInputsButton.IsEnabled = false;
        CaptureStatusText.Text = $"Finding {VideoApi} and audio inputs…";
        await _previewGate.WaitAsync();
        try
        {
            await _session.StopPreviewAsync();
            StopAudioMonitor();
            StopLevelMeter();
            _loadingInputs = true;
            var videoInputs = await _devices.ListVideoInputsAsync();
            VideoInputCombo.ItemsSource = videoInputs;
            VideoInputCombo.SelectedItem = videoInputs.FirstOrDefault(video => video.Path == preferredVideoPath)
                ?? videoInputs.FirstOrDefault();
            SelectVideoModes(previousVideo?.Path == (VideoInputCombo.SelectedItem as CaptureVideoInput)?.Path
                ? previousMode : null);
            _audioDiscoveryError = null;
            try
            {
                var audioInputs = await _devices.ListAudioInputsAsync();
                AudioInputCombo.ItemsSource = audioInputs;
                AudioInputCombo.SelectedItem = audioInputs.FirstOrDefault(input => input.Name == preferredAudioName)
                    ?? audioInputs.FirstOrDefault(input =>
                    input.Name.StartsWith("alsa_input.", StringComparison.OrdinalIgnoreCase)) ??
                    LiveCaptureDeviceService.PreferredDirectShowAudio(audioInputs) ??
                    audioInputs.FirstOrDefault(input => !input.IsNone &&
                        !input.Name.EndsWith(".monitor", StringComparison.OrdinalIgnoreCase)) ?? audioInputs[0];
            }
            catch (Exception exception)
            {
                AudioInputCombo.ItemsSource = new[] { new CaptureAudioInput("No audio", true) };
                AudioInputCombo.SelectedIndex = 0;
                _audioDiscoveryError = exception.Message;
            }
            StartRecordingButton.IsEnabled = videoInputs.Count > 0 && VideoModeCombo.SelectedItem is CaptureVideoMode &&
                PendingTemporaryPath is null;
            UpdateVideoModeText();
            if (videoInputs.Count == 0) CaptureStatusText.Text = $"No {VideoApi} video input found. Connect a camera and refresh.";
            else CaptureStatusText.Text = _audioDiscoveryError is null
                ? "Inputs ready · choose Record to start"
                : $"Video ready, audio unavailable: {_audioDiscoveryError}";
        }
        catch (Exception exception)
        {
            VideoInputCombo.ItemsSource = Array.Empty<CaptureVideoInput>();
            VideoModeCombo.ItemsSource = Array.Empty<CaptureVideoMode>();
            StartRecordingButton.IsEnabled = false;
            CaptureStatusText.Text = $"Input discovery failed: {exception.Message}";
        }
        finally
        {
            MonitorAudioCheck.IsChecked = monitorRequested;
            _loadingInputs = false;
            _inputsLoaded = true;
            RefreshInputsButton.IsEnabled = true;
            _previewGate.Release();
        }
        if (!_closed) await RestartPreviewAsync();
        UpdateAudioMonitor();
        UpdateLevelMeter();
    }

    private async void VideoInputCombo_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingInputs || _closed) return;
        _loadingInputs = true;
        SelectVideoModes();
        _loadingInputs = false;
        UpdateVideoModeText();
        StartRecordingButton.IsEnabled = VideoModeCombo.SelectedItem is CaptureVideoMode && PendingTemporaryPath is null;
        await RestartPreviewAsync();
    }

    private async void VideoModeCombo_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingInputs || _closed) return;
        UpdateVideoModeText();
        StartRecordingButton.IsEnabled = VideoModeCombo.SelectedItem is CaptureVideoMode && PendingTemporaryPath is null;
        await RestartPreviewAsync();
    }

    private void SelectVideoModes(CaptureVideoMode? preferredMode = null)
    {
        var modes = VideoInputCombo.SelectedItem is CaptureVideoInput video
            ? video.Modes : Array.Empty<CaptureVideoMode>();
        VideoModeCombo.ItemsSource = modes;
        VideoModeCombo.SelectedItem = modes.FirstOrDefault(mode =>
            preferredMode is not null && SameMode(mode, preferredMode))
            ?? modes.FirstOrDefault(mode =>
                VideoInputCombo.SelectedItem is CaptureVideoInput video &&
                video.Path == _savedPreferences.VideoDevicePath &&
                mode.PixelFormat == _savedPreferences.VideoPixelFormat &&
                mode.Width == _savedPreferences.VideoWidth && mode.Height == _savedPreferences.VideoHeight &&
                Math.Abs(mode.Fps - _savedPreferences.VideoFps) < 0.01)
            ?? modes.FirstOrDefault(mode => mode.Fps is >= 25 and <= 30)
            ?? modes.FirstOrDefault();
    }

    private static bool SameMode(CaptureVideoMode left, CaptureVideoMode right) =>
        left.PixelFormat == right.PixelFormat && left.Width == right.Width && left.Height == right.Height &&
        Math.Abs(left.Fps - right.Fps) < 0.01;

    private void UpdateVideoModeText()
    {
        VideoModeText.Text = VideoModeCombo.SelectedItem is not CaptureVideoMode mode
            ? $"No supported {VideoApi} mode found"
            : mode.CopyVideo ? "Original compressed stream · no video re-encode"
                : $"Raw input · {LiveCaptureSession.RawRecordingLabel} recording";
    }

    private async Task RestartPreviewAsync()
    {
        if (_closed || _session.IsRecording ||
            VideoInputCombo.SelectedItem is not CaptureVideoInput video ||
            VideoModeCombo.SelectedItem is not CaptureVideoMode mode) return;
        await _previewGate.WaitAsync();
        try
        {
            if (_closed || _session.IsRecording) return;
            PreviewHintText.Text = "Opening video input…";
            PreviewHintText.IsVisible = true;
            await _session.StartPreviewAsync(video, mode);
            CaptureStatusText.Text = _audioDiscoveryError is null
                ? $"Preview · {video.Name}"
                : $"Preview · {video.Name} · audio unavailable: {_audioDiscoveryError}";
        }
        catch (Exception exception)
        {
            CaptureStatusText.Text = $"Preview error: {exception.Message}";
        }
        finally
        {
            _previewGate.Release();
        }
    }

    private void AudioInputCombo_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingInputs) return;
        UpdateAudioMonitor();
        UpdateLevelMeter();
    }

    private void MonitorAudioCheck_OnChanged(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!_loadingInputs) UpdateAudioMonitor();
    }

    private void SavePreferences()
    {
        var video = VideoInputCombo.SelectedItem as CaptureVideoInput;
        var mode = VideoModeCombo.SelectedItem as CaptureVideoMode;
        var audio = AudioInputCombo.SelectedItem as CaptureAudioInput;
        try
        {
            _preferencesService.Save(new LiveCapturePreferences
            {
                VideoDevicePath = video?.Path,
                VideoPixelFormat = mode?.PixelFormat,
                VideoWidth = mode?.Width ?? 0,
                VideoHeight = mode?.Height ?? 0,
                VideoFps = mode?.Fps ?? 0,
                AudioSourceName = audio?.Name,
                InputGainDb = InputGainDb,
                MonitorAudio = MonitorAudioCheck.IsChecked == true,
                LineTbc = _savedPreferences.LineTbc ?? new()
            });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Live capture preferences could not be saved: {exception.Message}");
        }
    }

    private void InputGainSlider_OnValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (InputGainSlider is null || InputGainValueText is null) return;
        InputGainValueText.Text = $"{InputGainSlider.Value.ToString("0.0", CultureInfo.InvariantCulture)} dB";
        if (MonitorAudioCheck?.IsChecked == true)
        {
            _monitorGainTimer.Stop();
            _monitorGainTimer.Start();
        }
    }

    private void UpdateAudioMonitor()
    {
        StopAudioMonitor();
        if (MonitorAudioCheck is null || AudioInputCombo is null) return;
        var hasAudio = AudioInputCombo.SelectedItem is CaptureAudioInput { IsNone: false };
        MonitorAudioCheck.IsEnabled = hasAudio;
        InputGainSlider.IsEnabled = hasAudio && !_session.IsRecording;
        if (!hasAudio && MonitorAudioCheck.IsChecked == true)
        {
            MonitorAudioCheck.IsChecked = false;
            return;
        }
        if (_closed || MonitorAudioCheck?.IsChecked != true ||
            AudioInputCombo.SelectedItem is not CaptureAudioInput { IsNone: false } audio) return;
        try
        {
            var info = new ProcessStartInfo(ExportToolPaths.Ffplay)
            {
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var argument in new[]
            {
                "-hide_banner", "-loglevel", "error", "-nodisp",
                "-f", OperatingSystem.IsWindows() ? "dshow" : "pulse",
                "-i", OperatingSystem.IsWindows() ? $"audio={audio.Name}" : audio.Name,
                "-af", $"volume={InputGainDb.ToString("0.0", CultureInfo.InvariantCulture)}dB"
            }) info.ArgumentList.Add(argument);
            _monitorProcess = Process.Start(info);
            if (_monitorProcess is not null) _ = _monitorProcess.StandardError.ReadToEndAsync();
        }
        catch (Exception exception)
        {
            MonitorAudioCheck.IsChecked = false;
            CaptureStatusText.Text = $"Audio monitoring failed: {exception.Message}";
        }
    }

    private void UpdateLevelMeter()
    {
        var source = _closed ? null : (AudioInputCombo.SelectedItem as CaptureAudioInput) is { IsNone: false } audio ? audio.Name : null;
        if (source == _meteredSource) return;
        StopLevelMeter();
        if (source is null) return;
        try
        {
            _levelMonitor.Start(source);
            _meteredSource = source;
        }
        catch (Exception exception)
        {
            CaptureStatusText.Text = $"Input level meter failed: {exception.Message}";
        }
    }

    private void StopLevelMeter()
    {
        _levelMonitor.Stop();
        _meteredSource = null;
        _meterLeft = _meterRight = 0;
        _clippedUntil = default;
        ShowInputLevels(new CaptureAudioLevels(0, 0));
    }

    private void ShowInputLevels(CaptureAudioLevels levels)
    {
        // The recording applies the same gain, so the meter shows what ends up in the file.
        var gain = Math.Pow(10, InputGainDb / 20);
        var left = levels.Left * gain;
        var right = levels.Right * gain;
        if (left >= 1 || right >= 1) _clippedUntil = DateTime.UtcNow.AddSeconds(2);
        _meterLeft = Math.Max(left, _meterLeft * 0.8);
        _meterRight = Math.Max(right, _meterRight * 0.8);
        InputVuLeft.Value = AudioLevelMeter.Position(_meterLeft);
        InputVuRight.Value = AudioLevelMeter.Position(_meterRight);
        InputVuLeft.Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(AudioLevelMeter.Color(_meterLeft)));
        InputVuRight.Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(AudioLevelMeter.Color(_meterRight)));
        InputVuLeftText.Text = AudioLevelMeter.Label(_meterLeft);
        InputVuRightText.Text = AudioLevelMeter.Label(_meterRight);
        InputClipText.IsVisible = DateTime.UtcNow < _clippedUntil;
    }

    private void StopAudioMonitor()
    {
        if (_monitorProcess is null) return;
        try
        {
            if (!_monitorProcess.HasExited) _monitorProcess.Kill(entireProcessTree: true);
        }
        catch
        {
        }
        _monitorProcess.Dispose();
        _monitorProcess = null;
    }

    private async void StartRecordingButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (VideoInputCombo.SelectedItem is not CaptureVideoInput video ||
            VideoModeCombo.SelectedItem is not CaptureVideoMode mode ||
            AudioInputCombo.SelectedItem is not CaptureAudioInput audio || PendingTemporaryPath is not null ||
            _startingRecording || _stoppingRecording || _saving || _session.IsRecording) return;
        _startingRecording = true;
        CloseCaptureButton.IsEnabled = false;
        StartRecordingButton.IsEnabled = false;
        RefreshInputsButton.IsEnabled = false;
        await _previewGate.WaitAsync();
        try
        {
            await _session.StopPreviewAsync();
            var directory = Path.Combine(Path.GetTempPath(), "VideotekaStudio", "Captures");
            Directory.CreateDirectory(directory);
            _activeRecordingPath = Path.Combine(directory,
                $"Capture-{DateTime.Now:yyyy-MM-dd-HH-mm-ss}-{Guid.NewGuid():N}.mkv");
            await _session.StartRecordingAsync(video, mode, audio, _activeRecordingPath, InputGainDb);
            _recordingClock.Restart();
            VideoInputCombo.IsEnabled = false;
            VideoModeCombo.IsEnabled = false;
            AudioInputCombo.IsEnabled = false;
            InputGainSlider.IsEnabled = false;
            StopRecordingButton.IsEnabled = true;
            TemporaryPathText.Text = _activeRecordingPath;
            CaptureStatusText.Text = "Recording to temporary MKV…";
        }
        catch (Exception exception)
        {
            _activeRecordingPath = null;
            VideoInputCombo.IsEnabled = true;
            VideoModeCombo.IsEnabled = true;
            AudioInputCombo.IsEnabled = true;
            InputGainSlider.IsEnabled = !audio.IsNone;
            RefreshInputsButton.IsEnabled = true;
            StartRecordingButton.IsEnabled = true;
            CaptureStatusText.Text = $"Recording could not start: {exception.Message}";
            await RestartPreviewAfterFailureAsync();
        }
        finally
        {
            _startingRecording = false;
            CloseCaptureButton.IsEnabled = !_session.IsRecording;
            _previewGate.Release();
        }
    }

    private async Task RestartPreviewAfterFailureAsync()
    {
        if (VideoInputCombo.SelectedItem is not CaptureVideoInput video ||
            VideoModeCombo.SelectedItem is not CaptureVideoMode mode) return;
        try { await _session.StartPreviewAsync(video, mode); }
        catch { }
    }

    private async void StopRecordingButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        await FinishRecordingAsync();

    private async Task FinishRecordingAsync()
    {
        if (!_session.IsRecording || _stoppingRecording) return;
        _stoppingRecording = true;
        StopRecordingButton.IsEnabled = false;
        CaptureStatusText.Text = "Finalizing recording…";
        try
        {
            await _session.StopRecordingAsync();
            if (_activeRecordingPath is null || !File.Exists(_activeRecordingPath) ||
                new FileInfo(_activeRecordingPath).Length == 0)
                throw new InvalidOperationException("FFmpeg did not produce a recording.");
            PendingTemporaryPath = _activeRecordingPath;
            CaptureStatusText.Text = "Recording finished · choose where to save it";
            await SaveRecordingAsync();
        }
        catch (Exception exception)
        {
            PendingTemporaryPath = _activeRecordingPath is not null && File.Exists(_activeRecordingPath)
                ? _activeRecordingPath : null;
            CaptureStatusText.Text = $"Capture error: {exception.Message}";
        }
        finally
        {
            _recordingClock.Stop();
            var status = CaptureStatusText.Text;
            try
            {
                await RestartPreviewAsync();
                if (CaptureStatusText.Text?.StartsWith("Preview error:", StringComparison.Ordinal) != true)
                    CaptureStatusText.Text = status;
            }
            finally
            {
                _stoppingRecording = false;
                UpdateCaptureControls();
            }
        }
    }

    private async void SaveRecordingButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await SaveRecordingAsync();
    }

    private void UpdateCaptureControls()
    {
        var busy = _startingRecording || _stoppingRecording || _saving || _session.IsRecording;
        VideoInputCombo.IsEnabled = !busy;
        VideoModeCombo.IsEnabled = !busy;
        AudioInputCombo.IsEnabled = !busy;
        RefreshInputsButton.IsEnabled = !busy;
        InputGainSlider.IsEnabled = !busy && AudioInputCombo.SelectedItem is CaptureAudioInput { IsNone: false };
        StartRecordingButton.IsEnabled = !busy && PendingTemporaryPath is null && VideoModeCombo.SelectedItem is CaptureVideoMode;
        StopRecordingButton.IsEnabled = _session.IsRecording && !_stoppingRecording;
        SaveRecordingButton.IsVisible = PendingTemporaryPath is not null;
        SaveRecordingButton.IsEnabled = !busy;
        CloseCaptureButton.IsEnabled = !busy;
    }

    private async Task SaveRecordingAsync()
    {
        if (PendingTemporaryPath is null || _saving) return;
        _saving = true;
        UpdateCaptureControls();
        string? partialPath = null;
        string? savedPath = null;
        try
        {
            var destination = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save captured video",
                SuggestedFileName = $"Capture-{DateTime.Now:yyyy-MM-dd-HH-mm-ss}.mkv",
                DefaultExtension = "mkv",
                FileTypeChoices = [new FilePickerFileType("Matroska video") { Patterns = ["*.mkv"] }]
            });
            var targetPath = destination?.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(targetPath))
            {
                CaptureStatusText.Text = "Recording kept in temporary file · choose Save Recording to retry.";
                return;
            }
            CaptureStatusText.Text = "Saving recording…";
            partialPath = targetPath + $".{Guid.NewGuid():N}.partial";
            await using (var source = new FileStream(PendingTemporaryPath, FileMode.Open, FileAccess.Read,
                             FileShare.Read, 1024 * 1024, FileOptions.Asynchronous))
            await using (var target = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write,
                             FileShare.None, 1024 * 1024, FileOptions.Asynchronous))
                await source.CopyToAsync(target);
            File.Move(partialPath, targetPath, overwrite: true);
            savedPath = targetPath;
            // Saving to the temporary path itself must not delete the newly saved recording.
            if (!string.Equals(Path.GetFullPath(PendingTemporaryPath), Path.GetFullPath(targetPath), StringComparison.Ordinal))
            {
                try { File.Delete(PendingTemporaryPath); }
                catch { }
            }
            PendingTemporaryPath = null;
            _activeRecordingPath = null;
            TemporaryPathText.Text = targetPath;
            CaptureStatusText.Text = "Recording saved · adding to Media Pool…";
            if (RecordingSavedAsync is not null) await RecordingSavedAsync(targetPath);
            CaptureStatusText.Text = $"Saved · {Path.GetFileName(targetPath)} · ready to record again";
        }
        catch (Exception exception)
        {
            try { if (partialPath is not null && File.Exists(partialPath)) File.Delete(partialPath); }
            catch { }
            CaptureStatusText.Text = savedPath is null ? $"Save failed: {exception.Message}"
                : $"Saved to {savedPath}, but import failed: {exception.Message}";
        }
        finally
        {
            _saving = false;
            UpdateCaptureControls();
        }
    }

    private void Session_OnFrameReady(object? sender, CapturePreviewFrame frame)
    {
        Interlocked.Exchange(ref _latestPreviewFrame, frame);
        QueuePreviewFrame();
    }

    private void QueuePreviewFrame()
    {
        if (Interlocked.CompareExchange(ref _frameDispatchQueued, 1, 0) == 0)
            Dispatcher.UIThread.Post(DisplayLatestPreviewFrame);
    }

    private void DisplayLatestPreviewFrame()
    {
        var frame = Interlocked.Exchange(ref _latestPreviewFrame, null);
        if (!_closed && frame is not null)
        {
            if (_previewWidth != frame.Width || _previewHeight != frame.Height)
            {
                _previewBitmap.Dispose();
                _previewWidth = frame.Width;
                _previewHeight = frame.Height;
                _previewBitmap = new WriteableBitmap(new PixelSize(_previewWidth, _previewHeight),
                    new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
                CapturePreviewImage.Source = _previewBitmap;
            }
            using var buffer = _previewBitmap.Lock();
            var rowBytes = frame.Width * 4;
            if (buffer.RowBytes == rowBytes)
                Marshal.Copy(frame.Pixels, 0, buffer.Address, frame.Pixels.Length);
            else
                for (var row = 0; row < frame.Height; row++)
                    Marshal.Copy(frame.Pixels, row * rowBytes, buffer.Address + row * buffer.RowBytes, rowBytes);
            CapturePreviewImage.InvalidateVisual();
            PreviewHintText.IsVisible = false;
            _displayedFrames++;

        }
        Interlocked.Exchange(ref _frameDispatchQueued, 0);
        if (!_closed && _latestPreviewFrame is not null) QueuePreviewFrame();
    }

    private async void Timer_OnTick(object? sender, EventArgs e)
    {
        if (_previewRateClock.Elapsed.TotalSeconds >= 1)
        {
            PreviewRateText.Text = $"Preview: {_displayedFrames / _previewRateClock.Elapsed.TotalSeconds:0} fps";
            _displayedFrames = 0;
            _previewRateClock.Restart();
        }
        if (_session.IsRecording)
        {
            RecordingTimeText.Text = _recordingClock.Elapsed.ToString(@"hh\:mm\:ss");
            if (_session.ProcessExited && !_stoppingRecording) await FinishRecordingAsync();
        }
        else if (_session.ProcessExited && _previewGate.CurrentCount > 0)
        {
            var error = await _session.StopPreviewAsync();
            PreviewHintText.IsVisible = true;
            CaptureStatusText.Text = $"Video preview stopped: {error?.Trim()}";
        }
        if (_monitorProcess is { HasExited: true })
        {
            StopAudioMonitor();
            MonitorAudioCheck.IsChecked = false;
            CaptureStatusText.Text = "Audio monitoring stopped. Check the selected source and output device.";
        }
    }

    private void CloseButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_session.IsRecording || _startingRecording || _stoppingRecording || _saving)
        {
            CaptureStatusText.Text = "Stop and save the recording before closing this window.";
            return;
        }
        Close();
    }
}
