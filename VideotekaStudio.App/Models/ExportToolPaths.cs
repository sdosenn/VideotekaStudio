using VideotekaStudio.App.Services;

namespace VideotekaStudio.App.Models;

public static class ExportToolPaths
{
    private static readonly Lazy<string> ToolsDirectory = new(FindToolsDirectory);

    public static string Vspipe => "/usr/bin/vspipe";
    public static string QsvEnc => Path.Combine(ToolsDirectory.Value, "qsvencc", "usr", "bin", "qsvencc");
    public static string Plugins => Path.Combine(ToolsDirectory.Value, "vapoursynth", "plugins");
    public static string PythonModules => Path.Combine(ToolsDirectory.Value, "python");
    public static string AiPlugin => Path.Combine(ToolsDirectory.Value, "ai-upscale", "runtime", "vapoursynth", "plugins", "libvsncnn.so");
    public static string AiModel => Path.Combine(ToolsDirectory.Value, "ai-upscale", "models", "realesr-general-x4v3.onnx");
    public static string AiOpenVinoPlugin => Path.Combine(ToolsDirectory.Value, "ai-upscale", "openvino", "vapoursynth", "plugins", "ov", "libvsov.so");
    public static string AiOpenVinoCache => Path.Combine(ToolsDirectory.Value, "cache", "ai-openvino");
    public static string QtgmcGpuPlugin => Path.Combine(ToolsDirectory.Value, "qtgmc-gpu", "vapoursynth", "plugins", "nnedi3vk", "nnedi3vk.so");
    public static string AudioCache => Path.Combine(ToolsDirectory.Value, "cache", "audio-denoise");
    public static string FrameCache => Path.Combine(ToolsDirectory.Value, "cache", "processed-stills");
    public static string UvrDenoise => Path.Combine(ToolsDirectory.Value, "uvr-denoise");
    public static string NoiseProfileCache => Path.Combine(ToolsDirectory.Value, "cache", "noise-profile");
    public static string UvrDenoiseScript => Path.Combine(Path.GetDirectoryName(ToolsDirectory.Value)!, "tools", "uvr-denoise", "uvr_denoise.py");

    private static string FindToolsDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "VideotekaStudio.slnx")))
                return Path.Combine(directory.FullName, ".tools");
        }

        return Path.Combine(AppDataPaths.LocalData, "tools");
    }
}
