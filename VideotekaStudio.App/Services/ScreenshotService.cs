using System.Diagnostics;
using System.Globalization;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Media.Imaging;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

public sealed class ScreenshotService
{
    private const int OutputWidth = 1920;
    private const int OutputHeight = 1080;
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> FrameGates = new();

    internal async Task<string> GetProcessedFramePathAsync(ProjectScreenshot screenshot, CancellationToken token,
        IProgress<ExportProgress>? progress = null)
    {
        if (screenshot.Processing is not { } settings) return screenshot.SourcePath;
        var source = new FileInfo(screenshot.SourcePath);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            "processed-still-v2|" + source.FullName + "|" + source.Length + "|" + source.LastWriteTimeUtc.Ticks + "|" +
            screenshot.PositionSeconds.ToString("R", CultureInfo.InvariantCulture) + "|" + JsonSerializer.Serialize(settings))));
        var directory = Path.Combine(ExportToolPaths.FrameCache, key[..2]);
        var path = Path.Combine(directory, key + ".png");
        if (File.Exists(path)) return path;
        var gate = FrameGates.GetOrAdd(key, _ => new SemaphoreSlim(1));
        await gate.WaitAsync(token);
        try
        {
            if (File.Exists(path)) return path;
            Directory.CreateDirectory(directory);
            var temporary = Path.Combine(directory, key + ".tmp.png");
            try
            {
                var media = await new FfprobeService().ProbeAsync(screenshot.SourcePath, token);
                await new ExportService().RenderStillAsync(media, screenshot.PositionSeconds, settings, temporary, token, progress);
                token.ThrowIfCancellationRequested();
                File.Move(temporary, path, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            return path;
        }
        finally { gate.Release(); }
    }

    public async Task<Bitmap> CreateThumbnailAsync(ProjectScreenshot screenshot,
        CancellationToken cancellationToken = default, IProgress<ExportProgress>? progress = null)
    {
        var input = await GetProcessedFramePathAsync(screenshot, cancellationToken, progress);
        var processed = screenshot.Processing is not null;
        var info = NewFfmpegProcess();
        if (!processed) AddArguments(info, "-ss", Format(screenshot.PositionSeconds));
        AddArguments(info,
            "-hide_banner", "-loglevel", "error", "-i", input, "-map", "0:v:0", "-an", "-frames:v", "1", "-vf",
            (processed ? "" : "bwdif=mode=send_frame:parity=tff:deint=all,") +
            "scale=640:-2,setsar=1",
            "-f", "image2pipe", "-vcodec", "png", "pipe:1");

        using var process = Process.Start(info) ?? throw new InvalidOperationException("FFmpeg screenshot capture could not be started.");
        using var registration = cancellationToken.Register(() => Kill(process));
        await using var imageStream = new MemoryStream();
        var copyTask = process.StandardOutput.BaseStream.CopyToAsync(imageStream, cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await Task.WhenAll(copyTask, process.WaitForExitAsync(cancellationToken));
        var error = await errorTask;
        if (process.ExitCode != 0 || imageStream.Length == 0)
            throw new InvalidOperationException($"Screenshot capture failed: {error}");
        imageStream.Position = 0;
        return new Bitmap(imageStream);
    }

    public async Task ExportYouTubeAsync(IReadOnlyList<ProjectScreenshot> screenshots, string outputPath,
        string? dividerPath, double dividerScale, string? watermarkPath, ThumbnailWatermarkLayout watermarkLayout,
        CancellationToken cancellationToken = default)
    {
        if (screenshots.Count is < 1 or > 3)
            throw new ArgumentOutOfRangeException(nameof(screenshots), "One to three screenshots are required.");

        var info = NewFfmpegProcess();
        AddArguments(info, "-hide_banner", "-loglevel", "error", "-y");
        foreach (var screenshot in screenshots)
        {
            var input = await GetProcessedFramePathAsync(screenshot, cancellationToken);
            if (screenshot.Processing is null) AddArguments(info, "-ss", Format(screenshot.PositionSeconds));
            AddArguments(info, "-i", input);
        }
        var hasDivider = screenshots.Count > 1 && !string.IsNullOrWhiteSpace(dividerPath) && File.Exists(dividerPath);
        if (hasDivider) AddArguments(info, "-i", dividerPath!);
        var hasWatermark = watermarkLayout.Enabled && !string.IsNullOrWhiteSpace(watermarkPath) && File.Exists(watermarkPath);
        if (hasWatermark) AddArguments(info, "-i", watermarkPath!);

        var chains = new List<string>();
        for (var index = 0; index < screenshots.Count; index++)
        {
            var bounds = ThumbnailLayout.RegionBounds(index, screenshots.Count, OutputWidth, OutputHeight);
            var left = Math.Clamp((int)Math.Floor(bounds.Left), 0, OutputWidth - 1);
            var right = Math.Clamp((int)Math.Ceiling(bounds.Right), left + 1, OutputWidth);
            var regionWidth = right - left;
            var offsetX = Format(Math.Clamp(screenshots[index].OffsetX, -1, 1));
            var offsetY = Format(Math.Clamp(screenshots[index].OffsetY, -1, 1));
            var zoom = Math.Clamp(screenshots[index].Zoom, 0.1, 3);
            var scaledWidth = Math.Max(2, (int)Math.Round(regionWidth * zoom));
            var scaledHeight = Math.Max(2, (int)Math.Round(OutputHeight * zoom));
            chains.Add($"[{index}:v]" + (screenshots[index].Processing is null ? "bwdif=mode=send_frame:parity=tff:deint=all," : "") +
                       $"scale={scaledWidth}:{scaledHeight}:force_original_aspect_ratio=increase," +
                       $"pad=w='max(iw,{regionWidth})':h='max(ih,{OutputHeight})':" +
                       $"x=(ow-iw)/2+{offsetX}*(ow-iw)/2:y=(oh-ih)/2+{offsetY}*(oh-ih)/2:color=black," +
                       $"crop={regionWidth}:{OutputHeight}:" +
                       $"x=(iw-ow)/2-{offsetX}*(iw-ow)/2:y=(ih-oh)/2-{offsetY}*(ih-oh)/2," +
                       $"pad={OutputWidth}:{OutputHeight}:{left}:0:black,setsar=1,setpts=PTS-STARTPTS[s{index}]");
        }

        string compositeLabel;
        if (screenshots.Count == 1)
        {
            chains.Add("[s0]null[composite]");
            compositeLabel = "composite";
        }
        else if (screenshots.Count == 2)
        {
            chains.Add("[s0][s1]blend=all_expr=if(lt(X\\,W/2-0.25*(Y-H/2))\\,A\\,B)[composite]");
            compositeLabel = "composite";
        }
        else
        {
            chains.Add("[s0][s1]blend=all_expr=if(lt(X\\,W/3-0.25*(Y-H/2))\\,A\\,B)[left]");
            chains.Add("[left][s2]blend=all_expr=if(lt(X\\,2*W/3-0.25*(Y-H/2))\\,A\\,B)[composite]");
            compositeLabel = "composite";
        }

        if (hasDivider)
        {
            var dividerInput = screenshots.Count;
            using var dividerBitmap = new Bitmap(dividerPath!);
            var horizontalImage = dividerBitmap.PixelSize.Width >= dividerBitmap.PixelSize.Height;
            var edgeTrim = ThumbnailLayout.DividerEdgeTrim(dividerBitmap.PixelSize.Width,
                dividerBitmap.PixelSize.Height);
            var sourceWidth = dividerBitmap.PixelSize.Width - (horizontalImage ? 0 : edgeTrim * 2);
            var sourceHeight = dividerBitmap.PixelSize.Height - (horizontalImage ? edgeTrim * 2 : 0);
            var longAxis = Math.Max(sourceWidth, sourceHeight);
            var multiplier = ThumbnailLayout.DividerLength(OutputHeight) * Math.Clamp(dividerScale, 0.5, 1.5) /
                Math.Max(1, longAxis);
            var dividerWidth = Math.Max(1, (int)Math.Round(sourceWidth * multiplier));
            var dividerHeight = Math.Max(1, (int)Math.Round(sourceHeight * multiplier));
            var angle = ThumbnailLayout.DividerAngleRadians(horizontalImage)
                .ToString("0.########", CultureInfo.InvariantCulture);
            var crop = edgeTrim == 0 ? string.Empty : horizontalImage
                ? $"crop=iw:ih-{edgeTrim * 2}:0:{edgeTrim},"
                : $"crop=iw-{edgeTrim * 2}:ih:{edgeTrim}:0,";
            chains.Add($"[{dividerInput}:v]{crop}scale={dividerWidth}:{dividerHeight}:flags=lanczos," +
                       $"format=rgba,rotate={angle}:ow=rotw({angle}):oh=roth({angle}):c=none[divider]");
            if (screenshots.Count == 2)
            {
                var center = Format(ThumbnailLayout.DividerCenterX(0, screenshots.Count,
                    OutputWidth, OutputHeight));
                chains.Add($"[{compositeLabel}][divider]overlay=" +
                           $"x={center}-overlay_w/2:y=main_h/2-overlay_h/2:format=auto[assembled]");
            }
            else
            {
                chains.Add("[divider]split=2[divider0][divider1]");
                var firstCenter = Format(ThumbnailLayout.DividerCenterX(0, screenshots.Count,
                    OutputWidth, OutputHeight));
                var secondCenter = Format(ThumbnailLayout.DividerCenterX(1, screenshots.Count,
                    OutputWidth, OutputHeight));
                chains.Add($"[{compositeLabel}][divider0]overlay=" +
                           $"x={firstCenter}-overlay_w/2:y=main_h/2-overlay_h/2:format=auto[divided0]");
                chains.Add($"[divided0][divider1]overlay=" +
                           $"x={secondCenter}-overlay_w/2:y=main_h/2-overlay_h/2:format=auto[assembled]");
            }
        }
        else
        {
            chains.Add($"[{compositeLabel}]null[assembled]");
        }

        if (hasWatermark)
        {
            var watermarkInput = screenshots.Count + (hasDivider ? 1 : 0);
            using var watermarkBitmap = new Bitmap(watermarkPath!);
            var crop = watermarkLayout.CropPixels(watermarkBitmap.PixelSize.Width,
                watermarkBitmap.PixelSize.Height);
            var watermarkHeight = Math.Max(1, (int)Math.Round(watermarkLayout.TargetHeight(OutputWidth,
                OutputHeight, crop.Width, crop.Height)));
            var watermarkTop = (int)Math.Round(watermarkLayout.TargetTop(OutputHeight, watermarkHeight));
            chains.Add($"[{watermarkInput}:v]format=rgba," +
                       $"crop={crop.Width}:{crop.Height}:{crop.Left}:{crop.Top}," +
                       $"scale={OutputWidth}:{watermarkHeight}:flags=lanczos," +
                       "setpts=PTS-STARTPTS[bottomWatermark]");
            chains.Add($"[assembled][bottomWatermark]overlay=x=0:y={watermarkTop}:format=auto[out]");
        }
        else
        {
            chains.Add("[assembled]null[out]");
        }

        AddArguments(info, "-filter_complex", string.Join(';', chains), "-map", "[out]", "-frames:v", "1",
            "-pix_fmt", "rgb24", "-compression_level", "4", outputPath);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("FFmpeg screenshot export could not be started.");
        using var registration = cancellationToken.Register(() => Kill(process));
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        var error = await errorTask;
        if (process.ExitCode != 0) throw new InvalidOperationException($"Screenshot export failed: {error}");
    }

    private static ProcessStartInfo NewFfmpegProcess() => new(ExportToolPaths.Ffmpeg)
    {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true
    };

    private static void AddArguments(ProcessStartInfo info, params string[] arguments)
    {
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
    }

    private static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
    }
}
