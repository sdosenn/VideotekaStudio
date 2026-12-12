using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using VideotekaStudio.App.Models;
using VideotekaStudio.App.Services;

internal static class AudioTrackChecks
{
    private sealed class NoProgress : IProgress<ExportProgress>
    {
        public void Report(ExportProgress value) { }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static async Task<string> RunAsync(string program, params string[] arguments)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new Exception($"{program}: {await errors}");
        return await output + await errors;
    }

    private static async Task<byte[]> RunBytesAsync(string program, params string[] arguments)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        using var output = new MemoryStream();
        var errors = process.StandardError.ReadToEndAsync();
        await process.StandardOutput.BaseStream.CopyToAsync(output);
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new Exception($"{program}: {await errors}");
        return output.ToArray();
    }

    public static async Task RunAsync(bool integration)
    {
        var media = new MediaInfo("tape.mkv", "tape.mkv", 320, 240, 25, 30, "ffv1", "tff", "PCM");
        var music = media with { Path = "music.mp3", FileName = "music.mp3", Width = 0, Height = 0, HasVideoStream = false };
        var tape = new ProjectClip(media) { SourceOut = 10 };
        var a1 = new ProjectClip(media) { HasVideo = false, TimelineStart = 12, SourceOut = 4 };
        var a2 = new ProjectClip(music) { HasVideo = false, AudioTrack = 2, TimelineStart = 2, SourceOut = 5 };
        ProjectClip[] clips = [tape, a2, a1];
        Check(new ProjectClip(media) { AudioTrack = 2 }.AudioTrack == 1, "Audio of a clip with video must stay on A1.");
        Check(!TimelineComposition.SharesTrack(tape, a2) && TimelineComposition.SharesTrack(tape, a1),
            "A2 clips must not collide with A1 clips.");
        Check(TimelineComposition.NeighborBounds(clips, a2) == (0, double.PositiveInfinity),
            "A2 movement bounds must ignore A1.");
        var segments = TimelineComposition.Build(clips);
        var middle = segments.Single(segment => segment.Start == 2);
        Check(middle.Video == tape && middle.Audio == tape && middle.Audio2 == a2,
            "A timeline segment must carry the V1, A1 and A2 clips playing together.");
        Check(TimelineComposition.AudioAt(clips, 3, 2) == a2 && TimelineComposition.At(clips, 3, false) == tape,
            "A1 lookups must not return A2 clips.");
        var muted = TimelineComposition.WithoutMutedAudio(segments, [false, true]);
        Check(muted.Single(segment => segment.Start == 2) is { Audio: not null, Audio2: null } &&
              ReferenceEquals(TimelineComposition.WithoutMutedAudio(segments, [false, false]), segments),
            "Muting A2 must drop only A2 audio.");
        Check(TimelineComposition.VideoRuns(segments).All(run => run.Audio is null && run.Audio2 is null),
            "Video runs must not carry audio.");

        var list = new List<ProjectClip> { tape };
        var blocked = new ProjectClip(music) { HasVideo = false, SourceOut = 3 };
        Check(TimelineInsertion.InsertAudioAt(list, blocked, 1) < 0, "A1 insertion must reject a range used by tape audio.");
        blocked.AudioTrack = 2;
        Check(TimelineInsertion.InsertAudioAt(list, blocked, 1) >= 0 && blocked.TimelineStart == 1,
            "A2 insertion must accept the same range.");

        var legacy = JsonSerializer.Deserialize<ProjectDocument>("""{"Version":20,"TimelineClips":[{"SourcePath":"a.mkv"}]}""")!;
        Check(legacy.TimelineClips[0].AudioTrack == 1 && !legacy.MuteA1 && !legacy.MuteA2,
            "Older projects must load with all audio on A1 and nothing muted.");
        var saved = JsonSerializer.Deserialize<ProjectDocument>(JsonSerializer.Serialize(new ProjectDocument
            { MuteA2 = true, TimelineClips = [new() { SourcePath = "m.mp3", HasVideo = false, AudioTrack = 2 }] }))!;
        Check(saved is { Version: 25, MuteA2: true } && saved.TimelineClips[0].AudioTrack == 2,
            "A2 placement and track mutes must be saved with the project.");

        var directory = Path.Combine(Path.GetTempPath(), $"videoteka-audio-tracks-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            // MP3 with cover art: the picture stream must not turn music into a video clip.
            var cover = Path.Combine(directory, "cover.png");
            var mp3 = Path.Combine(directory, "music.mp3");
            await RunAsync("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "color=green:s=64x64:d=1", "-frames:v", "1", cover);
            await RunAsync("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "sine=frequency=300:sample_rate=44100:duration=3",
                "-i", cover, "-map", "0:a", "-map", "1:v", "-c:a", "libmp3lame", "-b:a", "128k", "-c:v", "png",
                "-disposition:v", "attached_pic", mp3);
            var probed = await new FfprobeService().ProbeAsync(mp3);
            Check(probed is { HasVideoStream: false, Width: 0 } && probed.AudioDescription.StartsWith("MP3") &&
                  Math.Abs(probed.DurationSeconds - 3) < .1, $"MP3 must import as audio-only media: {probed}.");
            // FLAC written through a pipe has no total sample count; its length must still be found.
            var piped = Path.Combine(directory, "piped.flac");
            var flacBytes = await RunBytesAsync("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "sine=frequency=300:sample_rate=44100:duration=7.5",
                "-ac", "2", "-f", "flac", "pipe:1");
            await File.WriteAllBytesAsync(piped, flacBytes);
            var flac = await new FfprobeService().ProbeAsync(piped);
            Check(flac is { HasVideoStream: false } && Math.Abs(flac.DurationSeconds - 7.5) < .05,
                $"A FLAC without a stored length must still get its full duration: {flac.DurationSeconds}.");
            if (integration) await ExportMixAsync(directory, mp3, probed);
        }
        finally { Directory.Delete(directory, recursive: true); }
        Console.WriteLine("PASS: A1/A2 tracks: independent lanes and insertion, segment composition, mute filtering, project save, MP3 cover art import, FLAC without stored length" +
            (integration ? ", and actual export mixing A1 + A2 with A2 muted on request." : "."));
    }

    private static async Task ExportMixAsync(string directory, string mp3, MediaInfo music)
    {
        var videoPath = Path.Combine(directory, "tape.mkv");
        await RunAsync("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "color=blue:s=160x128:r=25:d=2",
            "-f", "lavfi", "-i", "sine=frequency=1000:sample_rate=48000:duration=2",
            "-c:v", "ffv1", "-c:a", "pcm_s16le", videoPath);
        var encoderPath = Path.Combine(directory, "cpu-encoder.py");
        await File.WriteAllTextAsync(encoderPath, """
            #!/usr/bin/python3
            import os, sys
            args = sys.argv[1:]
            def value(key): return args[args.index(key) + 1]
            cmd = ['ffmpeg', '-v', 'error', '-y', '-f', 'rawvideo', '-pixel_format', 'yuv420p',
                '-video_size', value('--input-res'), '-r', value('--fps'), '-i', 'pipe:0']
            if '--audio-source' in args:
                cmd += ['-i', value('--audio-source'), '-map', '0:v', '-map', '1:a', '-c:a', 'copy']
            cmd += ['-c:v', 'ffv1', value('-o')]
            os.execvp(cmd[0], cmd)
            """);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(encoderPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var settings = new ExportSettings
        {
            EnableDeinterlace = false, EnableWatermark = false, OutputWidth = 160, OutputHeight = 128,
            QsvEncPath = encoderPath, QtgmcPreset = "Fast", SourceMatch = 0, EnableFineSharp = false
        };
        var tape = new ProjectClip(new MediaInfo(videoPath, "tape", 160, 128, 25, 2, "ffv1", "progressive", "PCM")) { SourceOut = 2 };
        var song = new ProjectClip(music) { HasVideo = false, AudioTrack = 2, TimelineStart = .5, SourceIn = 1, SourceOut = 2, AudioIn = 1, AudioOut = 2 };

        async Task<(double Tone1000, double Tone300)> LevelsAsync(string path, string at)
        {
            async Task<double> Band(int frequency)
            {
                var text = await RunAsync("ffmpeg", "-v", "info", "-hide_banner", "-ss", at, "-t", "0.3", "-i", path, "-vn",
                    "-af", $"bandpass=f={frequency}:width_type=q:w=8,bandpass=f={frequency}:width_type=q:w=8,astats=metadata=0:measure_overall=RMS_level",
                    "-f", "null", "-");
                var line = text.Split('\n').Last(row => row.Contains("RMS level dB:"));
                var db = line[(line.LastIndexOf(':') + 1)..].Trim();
                return db.Contains("inf") ? -200 : double.Parse(db, CultureInfo.InvariantCulture);
            }
            return (await Band(1000), await Band(300));
        }

        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var mixed = Path.Combine(directory, "mixed.mkv");
        await new ExportService().ExportSequenceAsync([tape, song], mixed, settings, null, new NoProgress(), cancellation.Token);
        var before = await LevelsAsync(mixed, "0.1");
        var during = await LevelsAsync(mixed, "0.9");
        Check(before.Tone1000 > -30 && before.Tone300 < -50 && during.Tone1000 > -30 && during.Tone300 > -30,
            $"Export must mix the A1 tape tone with the A2 music only where A2 plays: before={before}, during={during}.");

        var mutedPath = Path.Combine(directory, "a2-muted.mkv");
        await new ExportService().ExportSequenceAsync([tape, song], mutedPath, settings, null, new NoProgress(), cancellation.Token,
            mutedAudioTracks: [false, true]);
        var muted = await LevelsAsync(mutedPath, "0.9");
        Check(muted.Tone1000 > -30 && muted.Tone300 < -50, $"Muted A2 must not reach the export: {muted}.");
    }
}
