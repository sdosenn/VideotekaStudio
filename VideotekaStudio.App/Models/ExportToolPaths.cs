using VideotekaStudio.App.Services;

namespace VideotekaStudio.App.Models;

// The GPU encoder tools/setup.py installed: rigaya's QSVEncC, NVEncC or VCEEncC share most options.
public enum EncoderVendor { Intel, Nvidia, Amd }

public static class ExportToolPaths
{
    private static readonly Lazy<string> ToolsDirectory = new(FindToolsDirectory);

    // tools/setup.py installs everything under .tools; system tools are the fallback.
    public static readonly string SystemVspipe = OperatingSystem.IsWindows() ? WindowsVspipe : "/usr/bin/vspipe";
    // Scripts\vspipe.exe is a pip launcher that starts Python, which starts this vspipe: killing the launcher
    // (Cancel, a failed encoder) left the real vspipe running and holding the pipes, so call it directly.
    private static string WindowsVspipe =>
        Path.Combine(ToolsDirectory.Value, "vs", "Lib", "site-packages", "vapoursynth", "vspipe.exe");
    private static string Exe(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;
    private static string VenvBin => Path.Combine(ToolsDirectory.Value, "vs", OperatingSystem.IsWindows() ? "Scripts" : "bin");
    private static string Local(string path, string fallback) => File.Exists(path) ? path : fallback;

    public static string Vspipe => OperatingSystem.IsWindows() ? WindowsVspipe : Local(Path.Combine(VenvBin, "vspipe"), SystemVspipe);
    // Python with the vapoursynth module (noise profile measurement).
    public static string Python => Local(Path.Combine(VenvBin, Exe("python")), OperatingSystem.IsWindows() ? "python" : "python3");
    public static string Ffmpeg => Local(Path.Combine(ToolsDirectory.Value, "ffmpeg", "bin", Exe("ffmpeg")), "ffmpeg");
    public static string Ffprobe => Local(Path.Combine(ToolsDirectory.Value, "ffmpeg", "bin", Exe("ffprobe")), "ffprobe");
    public static string Ffplay => Local(Path.Combine(ToolsDirectory.Value, "ffmpeg", "bin", Exe("ffplay")), "ffplay");
    // Every encoder tools/setup.py installed (--gpu, --add-encoder): QSVEncC, NVEncC, VCEEncC.
    public static IReadOnlyList<string> InstalledEncoders => new[] { ("qsvencc", "QSVEncC64"), ("nvencc", "NVEncC64"), ("vceencc", "VCEEncC64") }
        .Select(tool => OperatingSystem.IsWindows()
            ? Path.Combine(ToolsDirectory.Value, tool.Item1, tool.Item2 + ".exe")
            : Path.Combine(ToolsDirectory.Value, tool.Item1, "usr", "bin", tool.Item1))
        .Where(File.Exists).ToArray();
    // The first encoder installed: the default until Preferences name another.
    public static string QsvEnc => InstalledEncoders.FirstOrDefault() ?? Path.Combine(ToolsDirectory.Value, "qsvencc", "usr", "bin", "qsvencc");
    // The encoder chosen in Preferences, which export and live capture both use.
    public static string? SelectedEncoder { get; set; }
    public static string Encoder => SelectedEncoder is { } selected && File.Exists(selected) ? selected : QsvEnc;
    public static EncoderVendor VendorOf(string encoderPath) => Path.GetFileName(encoderPath).ToLowerInvariant() switch
    {
        var name when name.StartsWith("nvenc") => EncoderVendor.Nvidia,
        var name when name.StartsWith("vceenc") => EncoderVendor.Amd,
        _ => EncoderVendor.Intel
    };
    public static string EncoderName(EncoderVendor vendor) => vendor switch
    {
        EncoderVendor.Nvidia => "NVEncC", EncoderVendor.Amd => "VCEEncC", _ => "QSVEncC"
    };
    public static string EncoderLabel(EncoderVendor vendor) => vendor switch
    {
        EncoderVendor.Nvidia => "NVIDIA NVENC", EncoderVendor.Amd => "AMD VCE", _ => "Intel QSV"
    };
    public static string EncoderFileTag(EncoderVendor vendor) => vendor switch
    {
        EncoderVendor.Nvidia => "NVENC", EncoderVendor.Amd => "VCE", _ => "QSV"
    };
    public static string Plugins => Path.Combine(ToolsDirectory.Value, "vapoursynth", "plugins");
    // Plug-ins installed as wheels into the venv, which VapourSynth autoloads.
    public static string VenvPlugins => OperatingSystem.IsWindows()
        ? Path.Combine(ToolsDirectory.Value, "vs", "Lib", "site-packages", "vapoursynth", "plugins")
        : Directory.Exists(Path.Combine(ToolsDirectory.Value, "vs", "lib"))
            ? Directory.EnumerateDirectories(Path.Combine(ToolsDirectory.Value, "vs", "lib"), "python3*")
                .Select(lib => Path.Combine(lib, "site-packages", "vapoursynth", "plugins")).FirstOrDefault(Directory.Exists) ?? string.Empty
            : string.Empty;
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
