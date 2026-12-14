using VideotekaStudio.App.Services;

namespace VideotekaStudio.App.Models;

public static class ExportToolPaths
{
    private static readonly Lazy<string> ToolsDirectory = new(FindToolsDirectory);

    // tools/setup.py installs everything under .tools; system tools are the fallback.
    public const string SystemVspipe = "/usr/bin/vspipe";
    private static string Exe(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;
    private static string VenvBin => Path.Combine(ToolsDirectory.Value, "vs", OperatingSystem.IsWindows() ? "Scripts" : "bin");
    private static string Local(string path, string fallback) => File.Exists(path) ? path : fallback;

    public static string Vspipe => Local(Path.Combine(VenvBin, Exe("vspipe")), SystemVspipe);
    // Python with the vapoursynth module (noise profile measurement).
    public static string Python => Local(Path.Combine(VenvBin, Exe("python")), OperatingSystem.IsWindows() ? "python" : "python3");
    public static string Ffmpeg => Local(Path.Combine(ToolsDirectory.Value, "ffmpeg", "bin", Exe("ffmpeg")), "ffmpeg");
    public static string Ffprobe => Local(Path.Combine(ToolsDirectory.Value, "ffmpeg", "bin", Exe("ffprobe")), "ffprobe");
    public static string Ffplay => Local(Path.Combine(ToolsDirectory.Value, "ffmpeg", "bin", Exe("ffplay")), "ffplay");
    // The first encoder installed: QSVEncC (Intel), NVEncC (NVIDIA) or VCEEncC (AMD).
    public static string QsvEnc => new[] { ("qsvencc", "QSVEncC64"), ("nvencc", "NVEncC64"), ("vceencc", "VCEEncC64") }
        .Select(tool => OperatingSystem.IsWindows()
            ? Path.Combine(ToolsDirectory.Value, tool.Item1, tool.Item2 + ".exe")
            : Path.Combine(ToolsDirectory.Value, tool.Item1, "usr", "bin", tool.Item1))
        .FirstOrDefault(File.Exists) ?? Path.Combine(ToolsDirectory.Value, "qsvencc", "usr", "bin", "qsvencc");
    public static string Plugins => Path.Combine(ToolsDirectory.Value, "vapoursynth", "plugins");
    public static string PythonModules => Path.Combine(ToolsDirectory.Value, "python");
    public static string QtgmcGpuPlugin => Path.Combine(ToolsDirectory.Value, "qtgmc-gpu", "vapoursynth", "plugins", "nnedi3vk",
        OperatingSystem.IsWindows() ? "nnedi3vk.dll" : "nnedi3vk.so");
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
