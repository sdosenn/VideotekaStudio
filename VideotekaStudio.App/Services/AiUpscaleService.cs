using System.Globalization;
using System.Text.Json;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

internal static class AiUpscaleService
{
    internal static string BackendName(AiUpscaleSettings settings) =>
        ResolveBackend(settings) == AiUpscaleBackend.OpenVino ? "OpenVINO" : "Vulkan NCNN";

    internal static AiUpscaleBackend ResolveBackend(AiUpscaleSettings settings, bool? intelGpu = null) => settings.Backend switch
    {
        AiUpscaleBackend.Auto => (intelGpu ?? HasIntelGpu()) ? AiUpscaleBackend.OpenVino : AiUpscaleBackend.Vulkan,
        AiUpscaleBackend.OpenVino => AiUpscaleBackend.OpenVino,
        AiUpscaleBackend.Vulkan => AiUpscaleBackend.Vulkan,
        _ => throw new ArgumentOutOfRangeException(nameof(settings), "Unknown AI backend.")
    };

    private static bool HasIntelGpu()
    {
        if (!OperatingSystem.IsLinux()) return false;
        try
        {
            return Directory.EnumerateDirectories("/sys/class/drm", "card*").Any(card =>
                File.Exists(Path.Combine(card, "device", "vendor")) &&
                File.ReadAllText(Path.Combine(card, "device", "vendor")).Trim().Equals("0x8086", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static void Validate(AiUpscaleSettings settings)
    {
        if (!settings.Enabled) return;
        var backend = ResolveBackend(settings);
        if (!File.Exists(ExportToolPaths.AiModel))
            throw new FileNotFoundException("AI upscale files are missing. Run python3 tools/install-ai-upscale.py, then try again.");
        if (backend == AiUpscaleBackend.OpenVino && !File.Exists(ExportToolPaths.AiOpenVinoPlugin))
            throw new FileNotFoundException("Intel AI upscale requires OpenVINO. Run python3 tools/install-ai-openvino.py, then try again.");
        if (backend == AiUpscaleBackend.Vulkan && !File.Exists(ExportToolPaths.AiPlugin))
            throw new FileNotFoundException("Vulkan AI upscale files are missing. Run python3 tools/install-ai-upscale.py, then try again.");
        if (settings.DeviceIndex < 0 || settings.DeviceIndex > 15)
            throw new ArgumentOutOfRangeException(nameof(settings), "AI GPU index must be between 0 and 15.");
        if (backend == AiUpscaleBackend.OpenVino) Directory.CreateDirectory(ExportToolPaths.AiOpenVinoCache);
    }

    internal static string ResizeScript(ExportSettings settings, bool bt709)
    {
        if (!settings.AiUpscale.Enabled)
            return $"clip = core.resize.Spline36(clip, {settings.OutputWidth}, {settings.OutputHeight})";
        var strength = Math.Clamp(settings.AiUpscale.Strength, 0, 1).ToString("0.########", CultureInfo.InvariantCulture);
        var tile = Math.Clamp(settings.AiUpscale.TileSize, 64, 512);
        var matrix = bt709 ? "709" : "470bg";
        var inference = ResolveBackend(settings.AiUpscale) == AiUpscaleBackend.OpenVino ? $$"""
            if not hasattr(core, "ov"):
                core.std.LoadPlugin({{JsonSerializer.Serialize(ExportToolPaths.AiOpenVinoPlugin)}})
            # Whole SD frames avoid tile overlap/dispatch overhead. Larger sources
            # use bounded tiles to control GPU memory. This is the same ONNX model.
            ai_tile_w, ai_tile_h = min(768, ai_source.width), min(768, ai_source.height)
            ai_overlap = 16 if ai_source.width > ai_tile_w or ai_source.height > ai_tile_h else 0
            ai_result = core.ov.Model([ai_source], network_path={{JsonSerializer.Serialize(ExportToolPaths.AiModel)}},
                tilesize=[ai_tile_w, ai_tile_h], overlap=[ai_overlap, ai_overlap],
                device="GPU.{{settings.AiUpscale.DeviceIndex}}", fp16=False,
                config=lambda: dict(INFERENCE_PRECISION_HINT="f16", NUM_STREAMS="1",
                    CACHE_DIR={{JsonSerializer.Serialize(ExportToolPaths.AiOpenVinoCache)}}))
            """ : $$"""
            if not hasattr(core, "ncnn"):
                core.std.LoadPlugin({{JsonSerializer.Serialize(ExportToolPaths.AiPlugin)}})
            ai_tile_w, ai_tile_h = min({{tile}}, ai_source.width), min({{tile}}, ai_source.height)
            ai_overlap = min(16, (min(ai_tile_w, ai_tile_h) - 1) // 2)
            # FP16 produced periodic stripes with NCNN on Arc/Mesa. This fallback stays FP32.
            ai_result = core.ncnn.Model([ai_source], network_path={{JsonSerializer.Serialize(ExportToolPaths.AiModel)}},
                tilesize=[ai_tile_w, ai_tile_h], overlap=[ai_overlap, ai_overlap],
                device_id={{settings.AiUpscale.DeviceIndex}}, num_streams=1, fp16=False)
            """;
        return $$"""
            # AI and the standard resize share exactly the same source, framing and target size.
            ai_format = clip.format.id
            ai_source = core.resize.Bicubic(clip, format=vs.RGBS, matrix_in_s="{{matrix}}")
            ai_base = core.resize.Spline36(clip, {{settings.OutputWidth}}, {{settings.OutputHeight}})
            {{inference}}
            ai_result = core.resize.Spline36(ai_result, {{settings.OutputWidth}}, {{settings.OutputHeight}})
            ai_result = core.std.Expr(ai_result, "x 0 max 1 min")
            ai_result = core.resize.Spline36(ai_result, format=ai_format, matrix_s="{{matrix}}", dither_type="error_diffusion")
            clip = core.std.Merge(ai_base, ai_result, weight={{strength}})
            """;
    }
}
