using Avalonia;
using Avalonia.Controls;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App;

public partial class MainWindow
{
    // Default length of a new box, from the playhead.
    private const double NewCensorSeconds = 5;
    private bool _loadingCensorControls;

    private CensorBox? SelectedCensor =>
        SelectedClip is { HasVideo: true } clip && CensorList?.SelectedIndex is >= 0 and var index && index < clip.Censors.Count
            ? clip.Censors[index] : null;

    private void InitializeCensorOverlay()
    {
        CensorOverlay.BoxChanged += (_, box) =>
        {
            if (SelectedCensor is not { } censor) return;
            censor.Left = box.X; censor.Top = box.Y; censor.Width = box.Width; censor.Height = box.Height;
            if (_lastPreviewFrame is { } frame) PaintPreviewFrame(frame);
        };
        CensorOverlay.BoxCommitted += (_, _) =>
        {
            if (SelectedClip is { } clip) RefreshCensorList(clip);
            ScheduleEditCheckpoint();
        };
    }

    private double PlayheadSource(ProjectClip clip) =>
        Math.Clamp(clip.SourceIn + Timeline.Position - clip.TimelineStart, clip.SourceIn, clip.SourceOut);

    private void LoadCensorControls(ProjectClip? clip)
    {
        _loadingCensorControls = true;
        CensorList.ItemsSource = null;
        if (clip is { HasVideo: true }) RefreshCensorList(clip);
        CensorList.SelectedIndex = -1;
        _loadingCensorControls = false;
        UpdateCensorEditor();
    }

    private void RefreshCensorList(ProjectClip clip)
    {
        var selected = CensorList.SelectedIndex;
        var loading = _loadingCensorControls;
        _loadingCensorControls = true;
        CensorList.ItemsSource = clip.Censors.Select((box, index) =>
            $"{index + 1} · {box.Start - clip.SourceIn:0.00}–{box.End - clip.SourceIn:0.00} s · {Censors.Name(box.Style)}").ToList();
        CensorList.SelectedIndex = Math.Min(selected, clip.Censors.Count - 1);
        _loadingCensorControls = loading;
    }

    private void UpdateCensorEditor()
    {
        var clip = SelectedClip;
        var box = SelectedCensor;
        RemoveCensorButton.IsEnabled = box is not null;
        CensorEditor.IsEnabled = box is not null;
        if (clip is not null && box is not null)
        {
            _loadingCensorControls = true;
            CensorStyleCombo.SelectedIndex = (int)box.Style;
            CensorTextCheck.IsChecked = box.ShowText;
            CensorStartInput.Maximum = CensorEndInput.Maximum = (decimal)Math.Round(clip.SourceOut - clip.SourceIn, 2);
            CensorStartInput.Value = (decimal)Math.Round(box.Start - clip.SourceIn, 2);
            CensorEndInput.Value = (decimal)Math.Round(box.End - clip.SourceIn, 2);
            _loadingCensorControls = false;
        }
        UpdateCensorOverlay();
    }

    // The selected box is drawn and edited on the preview; the crop frame gives up the mouse meanwhile.
    private void UpdateCensorOverlay()
    {
        if (CensorOverlay is null) return;
        var clip = SelectedClip;
        var box = SelectedCensor;
        var editing = box is not null && clip is not null && !_fullscreenPreview && !_watermarkSelected;
        CensorOverlay.SourceWidth = _previewWidth;
        CensorOverlay.SourceHeight = _previewHeight;
        CensorOverlay.IsVisible = editing;
        FrameOverlay.IsHitTestVisible = !editing && !_watermarkSelected;
        CensorOverlay.Show(editing ? new Rect(box!.Left, box.Top, box.Width, box.Height) : null,
            editing && box!.IsActive(PlayheadSource(clip!)));
    }

    private void RepaintCensoredPreview()
    {
        if (_lastPreviewFrame is { } frame) PaintPreviewFrame(frame);
        else UpdateCensorOverlay();
    }

    private void CensorList_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingCensorControls || CensorEditor is null) return;
        UpdateCensorEditor();
    }

    private void AddCensor_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (SelectedClip is not { HasVideo: true } clip) return;
        var start = PlayheadSource(clip);
        if (start >= clip.SourceOut - 0.04) start = clip.SourceIn;
        clip.Censors.Add(new CensorBox { Start = start, End = Math.Min(clip.SourceOut, start + NewCensorSeconds) });
        RefreshCensorList(clip);
        CensorList.SelectedIndex = clip.Censors.Count - 1;
        ScheduleEditCheckpoint();
        RepaintCensoredPreview();
        ExportStatusText.Text = "Censor box added · drag on the preview to draw it.";
    }

    private void RemoveCensor_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (SelectedClip is not { } clip || SelectedCensor is not { } box) return;
        clip.Censors.Remove(box);
        RefreshCensorList(clip);
        CensorList.SelectedIndex = -1;
        UpdateCensorEditor();
        ScheduleEditCheckpoint();
        RepaintCensoredPreview();
    }

    private void CensorDone_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        CensorList.SelectedIndex = -1;
        UpdateCensorEditor();
    }

    private void CensorStyleCombo_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingCensorControls || SelectedClip is not { } clip || SelectedCensor is not { } box) return;
        box.Style = (CensorStyle)Math.Max(0, CensorStyleCombo.SelectedIndex);
        RefreshCensorList(clip);
        ScheduleEditCheckpoint();
        RepaintCensoredPreview();
    }

    private void CensorTextCheck_OnChanged(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_loadingCensorControls || SelectedCensor is not { } box) return;
        box.ShowText = CensorTextCheck.IsChecked == true;
        ScheduleEditCheckpoint();
        RepaintCensoredPreview();
    }

    private void CensorTimeInput_OnValueChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (_loadingCensorControls || SelectedClip is not { } clip || SelectedCensor is not { } box) return;
        SetCensorTimes(clip, box,
            clip.SourceIn + (double)(CensorStartInput.Value ?? 0), clip.SourceIn + (double)(CensorEndInput.Value ?? 0));
    }

    private void CensorStartFromPlayhead_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (SelectedClip is { } clip && SelectedCensor is { } box) SetCensorTimes(clip, box, PlayheadSource(clip), box.End);
    }

    private void CensorEndFromPlayhead_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (SelectedClip is { } clip && SelectedCensor is { } box) SetCensorTimes(clip, box, box.Start, PlayheadSource(clip));
    }

    private void SetCensorTimes(ProjectClip clip, CensorBox box, double start, double end)
    {
        box.Start = Math.Clamp(start, clip.SourceIn, clip.SourceOut);
        box.End = Math.Clamp(Math.Max(end, box.Start), clip.SourceIn, clip.SourceOut);
        RefreshCensorList(clip);
        UpdateCensorEditor();
        ScheduleEditCheckpoint();
        RepaintCensoredPreview();
    }
}
