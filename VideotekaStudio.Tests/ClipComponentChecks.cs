using System.Collections.Concurrent;
using System.Text.Json;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

internal static class ClipComponentChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static async Task RunAsync()
    {
        var diagnosticDirectory = Path.Combine(Path.GetTempPath(), $"videoteka-export-log-{Guid.NewGuid():N}");
        try
        {
            var indexing = string.Join("\n", Enumerable.Range(0, 100)
                .Select(percent => $"Information: VideoSource track #0 index progress {percent}%"));
            var failure = ExportDiagnostics.RenderFailure(indexing + "\nActual filter error", "Actual encoder error", null);
            Check(!failure.Message.Contains("index progress") && failure.Message.Contains("Actual filter error") &&
                  failure.Message.Contains("Actual encoder error"), "Indexing progress must not hide the actual export errors.");
            var log = ExportDiagnostics.SaveFailure(failure, diagnosticDirectory);
            Check(log is not null && File.ReadAllText(log).Contains("index progress 99%"),
                "The complete diagnostic log must retain progress and both pipeline error streams.");
        }
        finally { if (Directory.Exists(diagnosticDirectory)) Directory.Delete(diagnosticDirectory, true); }
        var legacy = JsonSerializer.Deserialize<ProjectClipState>("""{"SourcePath":"source.mkv","SourceOut":5}""")!;
        Check(legacy.HasVideo && legacy.HasAudio, "Older projects must retain both clip components.");
        var media = new MediaInfo("video.mkv", "video.mkv", 320, 240, 25, 30, "ffv1", "tff", "AAC");
        var video = new ProjectClip(media) { HasAudio = false, SourceOut = 10 };
        var audio = new ProjectClip(media with { Path = "audio.mkv" })
            { HasVideo = false, TimelineStart = 3, SourceIn = 5, SourceOut = 11 };
        var laterAudio = new ProjectClip(media) { HasVideo = false, TimelineStart = 15, SourceOut = 2 };
        ProjectClip[] clips = [video, audio, laterAudio];
        Check(!TimelineComposition.SharesTrack(video, audio) && TimelineComposition.SharesTrack(audio, laterAudio),
            "Video-only and audio-only clips must move independently, while clips on the same lane still collide.");
        Check(TimelineComposition.NeighborBounds(clips, audio) == (0, 15) &&
              TimelineComposition.NeighborBounds(clips, video) == (0, double.PositiveInfinity),
            "Movement and trimming bounds must ignore the other lane.");
        Check(TimelineSnapping.SnapMove(0, audio.Duration, 0, 0.1, 0, 9, true) == 0,
            "Audio must be allowed to snap to the beginning beneath an existing video.");
        var audioSelection = Array.IndexOf(clips, audio);
        foreach (var position in new[] { 4d, 0d, 12d, 16d, 17d })
        {
            var retained = TimelineNavigation.InspectorClipIndex(clips, audioSelection, position);
            Check(retained == audioSelection && clips[retained].HasAudio,
                "Releasing an audio edit, scrubbing, playing, or stopping must retain the selected A1 clip even outside its range.");
        }
        Check(TimelineNavigation.InspectorClipIndex(clips, -1, 4) == 0 &&
              TimelineNavigation.InspectorClipIndex(clips, clips.Length, 16) == 2 &&
              TimelineNavigation.InspectorClipIndex(clips, -1, 12) == -1,
            "Only a missing inspector selection may fall back to the active clip; empty gaps must stay unselected.");
        Check(TimelineNavigation.InspectorClipIndex(clips, 0, 16) == 0,
            "Playback must also preserve an explicitly selected video instead of selecting an unrelated audio clip.");
        var selectedAudio = clips[TimelineNavigation.InspectorClipIndex(clips, audioSelection, 4)];
        selectedAudio.AudioGainDb = 6;
        Check(audio.AudioGainDb == 6 && video.AudioGainDb == 0 && laterAudio.AudioGainDb == 0,
            "The gain inspector must modify only the selected audio clip beneath the video.");
        var segments = TimelineComposition.Build(clips);
        Check(segments.Select(segment => (segment.Start, segment.End)).SequenceEqual(
            new[] { (0d, 3d), (3d, 9d), (9d, 10d), (10d, 15d), (15d, 17d) }) &&
            segments[1].Video == video && segments[1].Audio == audio &&
            segments[3] is { Video: null, Audio: null } && segments[4].Audio == laterAudio,
            "Playback/export must compose overlapping tracks at each boundary rather than concatenate overlapping clips.");
        Check(TimelineNavigation.ClipAtPosition(new[] { audio, video }, 4) == 1 &&
              TimelineComposition.At(clips, 4, false) == audio && TimelineComposition.At(clips, 9, false) is null,
            "Preview must select V1 and A1 independently, with half-open shared boundaries.");
        var path = Path.Combine(Path.GetTempPath(), $"videoteka-components-{Guid.NewGuid():N}.srop");
        try
        {
            var files = new ProjectFileService();
            await files.SaveAsync(path, new ProjectDocument
            {
                TimelineClips =
                [
                    new() { SourcePath = "source.mkv", SourceOut = 2, HasAudio = false },
                    new() { SourcePath = "source.mkv", TimelineStart = 2, SourceIn = 1, SourceOut = 4, HasVideo = false }
                ]
            });
            var project = await files.LoadAsync(path);
            Check(project.Version == 25 && project.TimelineClips[0] is { HasVideo: true, HasAudio: false } &&
                  project.TimelineClips[1] is { HasVideo: false, HasAudio: true, SourceIn: 1, TimelineStart: 2 },
                "Saving and reopening must preserve the chosen streams and trim positions.");
        }
        finally { File.Delete(path); }

        using var preview = new PreviewPlayer();
        var frames = new ConcurrentQueue<PreviewFrameEventArgs>();
        var completed = false;
        preview.FrameReady += (_, frame) => frames.Enqueue(frame);
        preview.PlaybackFinished += (_, finish) => completed = finish.CompletedNormally;
        // An invalid video path proves that the disabled video stream is never decoded.
        await preview.ShowFrameAsync("/missing-video.mkv", 1.2, 320, 240, hasVideo: false);
        Check(frames.TryDequeue(out var still) && still.IsStillFrame && still.PositionSeconds == 1.2 &&
              still.Pixels.All(value => value == 0), "Audio-only scrubbing must clear the previous video image.");
        await preview.PlayAsync("/missing-video.mkv", 1, 1.16, 25, 320, 240, [], hasVideo: false)
            .WaitAsync(TimeSpan.FromSeconds(3));
        Check(completed && !preview.IsPlaying && frames.Count == 4 &&
              frames.All(frame => !frame.IsStillFrame && frame.Pixels.All(value => value == 0)) &&
              Math.Abs(frames.Last().PositionSeconds - 1.12) < 1e-9,
            "An audio-only interval must advance the playhead and complete without reading source video.");
        completed = false;
        var playing = preview.PlayAsync("/missing-video.mkv", 0, 5, 25, 320, 240, [], hasVideo: false);
        await Task.Delay(50);
        preview.Stop();
        await playing.WaitAsync(TimeSpan.FromSeconds(3));
        Check(!completed && !preview.IsPlaying, "Stopping an audio-only interval must cancel its playback clock.");
        var script = ExportService.BuildBlackVideoScript(50, 150, new ExportSettings { OutputWidth = 640, OutputHeight = 480 });
        Check(script.Contains("BlankClip(width=640, height=480") && script.Contains("length=150") &&
              script.Contains("fpsnum=50000000") && !script.Contains("VideoSource") && !script.Contains("QTGMC"),
            "Audio-only exports must generate black output frames without reading source video.");
        Console.WriteLine("PASS: persistent A1 inspector selection and gain targeting across navigation, independent V1/A1 overlap and collision bounds, composed playback/export intervals, saved stream selection, legacy projects, audio-only playback, and black-video export.");
    }
}
