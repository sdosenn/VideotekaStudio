using System.Globalization;
using System.Text;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

internal static class ExportSettingsDescription
{
    private static string N(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    internal static string Denoise(Hqdn3dPreset value) => Hqdn3dService.Normalize(value) switch
    {
        Hqdn3dPreset.Light => "HQDN3D Light", Hqdn3dPreset.Medium => "HQDN3D Medium", Hqdn3dPreset.Strong => "HQDN3D Strong",
        Hqdn3dPreset.MotionLight => "SMDegrain Light", Hqdn3dPreset.MotionMedium => "SMDegrain Medium", Hqdn3dPreset.MotionStrong => "SMDegrain Strong",
        Hqdn3dPreset.RfStrong => "RF Strong", Hqdn3dPreset.NoiseProfile => "Noise profile", _ => "Off"
    };

    internal static string Build(ExportSettings settings, IReadOnlyList<ProjectClip> clips, WatermarkSettings? watermark)
    {
        var text = new StringBuilder();
        text.AppendLine($"Export: {(settings.VideoCodec == "av1" ? "AV1" : "H.265 / HEVC")} · MKV · {settings.OutputWidth} × {settings.OutputHeight} · CQP {settings.EffectiveCqpQuality} · {settings.EncoderQuality}");
        text.AppendLine(settings.EnableDeinterlace
            ? $"Deinterlace: QTGMC {settings.QtgmcPreset} · SourceMatch {settings.SourceMatch} · sharpness {N(settings.QtgmcSharpness)}" +
                (settings.EnableQtgmcGpu ? $" · Vulkan interpolation GPU {settings.QtgmcGpuDeviceIndex}" : "")
            : "Deinterlace: Off");
        if (settings.AiUpscale.Enabled)
            text.AppendLine($"AI upscale: Real-ESRGAN General · strength {N(Math.Clamp(settings.AiUpscale.Strength, 0, 1) * 100)}% · " +
                $"{(AiUpscaleService.ResolveBackend(settings.AiUpscale) == AiUpscaleBackend.OpenVino ? "OpenVINO" : "Vulkan")} GPU {settings.AiUpscale.DeviceIndex}");
        text.AppendLine(settings.EnableFineSharp
            ? $"FineSharp: strength {N(settings.FineSharpStrength)} · equalization {N(settings.FineSharpEqualization)} · " +
                (settings.FineSharpBeforeUpscale || settings.AiUpscale.Enabled ? "before upscale" : "after upscale")
            : "FineSharp: Off");
        if (settings.CropLeft != 0 || settings.CropTop != 0 || settings.CropWidth != 1 || settings.CropHeight != 1)
            text.AppendLine($"Framing: x {N(settings.CropLeft * 100)}%, y {N(settings.CropTop * 100)}% · {N(settings.CropWidth * 100)}% × {N(settings.CropHeight * 100)}%");
        text.AppendLine(settings.EnableWatermark && watermark is not null && File.Exists(watermark.ImagePath)
            ? $"Watermark: {Path.GetFileName(watermark.ImagePath)} · position {N(watermark.CenterX * 100)}%, {N(watermark.CenterY * 100)}% · width {N(watermark.Width * 100)}% · rotation {N(watermark.RotationDegrees)}°"
            : "Watermark: Off");
        if (clips.Any(clip => clip.HasAudio)) text.AppendLine("Audio output: AAC 192 kb/s · 48 kHz stereo");
        foreach (var clip in clips)
        {
            text.AppendLine();
            var tracks = clip.HasVideo && clip.HasAudio ? "V1 + A1" : clip.HasVideo ? "V1" : "A1";
            text.AppendLine($"{clip.DisplayName} ({tracks})" + (clip.HasVideo
                ? $" · {N(clip.Media.FramesPerSecond * settings.FrameRateMultiplier)} fps" : ""));
            if (clip.HasVideo)
            {
                text.AppendLine($"  Color: brightness {N(VideoColorAdjustment.ClampBrightness(clip.Brightness) * 100)}% · contrast {N(VideoColorAdjustment.ClampContrast(clip.Contrast) * 100)}% · saturation {N(VideoColorAdjustment.ClampSaturation(clip.Saturation) * 100)}%");
                text.AppendLine($"  Video denoise: {Denoise(clip.Denoise)}");
                if (clip.Intro != IntroEffect.None)
                    text.AppendLine($"  Intro: {IntroEffects.Name(clip.Intro)} · {N(IntroEffects.ClampDuration(clip.IntroDuration))} s");
                foreach (var box in clip.Censors.Select(Censors.Normalize))
                    text.AppendLine($"  Censor: {Censors.Name(box.Style)} · {N(box.Start - clip.SourceIn)}–{N(box.End - clip.SourceIn)} s · " +
                        $"{N(box.Left * 100)}%, {N(box.Top * 100)}% · {N(box.Width * 100)}% × {N(box.Height * 100)}%{(box.ShowText ? " · CENSORED text" : "")}");
            }
            if (clip.HasAudio)
            {
                text.AppendLine($"  Audio: gain {N(clip.AudioGainDb)} dB · shift {clip.AudioShiftMilliseconds} ms");
                var audio = clip.AudioDenoise;
                text.AppendLine(!AudioDenoiseService.IsEnabled(audio) ? "  Audio denoise: Off"
                    : audio.Method == AudioDenoiseMethod.UvrDenoiseDebleed ? "  Audio denoise: UVR Denoise-Debleed (AI)"
                    : $"  Audio denoise: reduction {N(audio.ReductionDb)} dB · sensitivity {N(audio.Sensitivity)} · smoothing {audio.SmoothingBins} bins");
            }
        }
        return text.ToString().TrimEnd();
    }
}
