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
    // The real vspipe inside the vapoursynth package; venv/bin/vspipe is a pip launcher with an absolute path.
    private static string LinuxVspipe => VenvPlugins is { Length: > 0 } plugins
        ? Local(Path.Combine(Path.GetDirectoryName(plugins)!, "vspipe"), Local(Path.Combine(VenvBin, "vspipe"), SystemVspipe))
        : Local(Path.Combine(VenvBin, "vspipe"), SystemVspipe);

    public static string Vspipe => OperatingSystem.IsWindows() ? WindowsVspipe : LinuxVspipe;
    // Python with the vapoursynth module (noise profile measurement): the venv's, or the standalone Python
    // of a release (tools/setup.py --portable).
    public static string Python => OperatingSystem.IsWindows()
        ? Local(Path.Combine(VenvBin, "python.exe"), Local(Path.Combine(ToolsDirectory.Value, "vs", "python.exe"), "python"))
        : Local(Path.Combine(VenvBin, "python"), Local(Path.Combine(VenvBin, "python3"), "python3"));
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
    // A release keeps its caches in the user's data folder: the app folder may not be writable.
    private static string CacheRoot => IsBundled ? Path.Combine(AppDataPaths.LocalData, "cache") : Path.Combine(ToolsDirectory.Value, "cache");
    public static string AudioCache => Path.Combine(CacheRoot, "audio-denoise");
    public static string FrameCache => Path.Combine(CacheRoot, "processed-stills");
    // A release downloads UVR on first use (the model has no license to bundle) into the user's data folder.
    public static string UvrDenoise => IsBundled ? Path.Combine(AppDataPaths.LocalData, "uvr-denoise") : Path.Combine(ToolsDirectory.Value, "uvr-denoise");
    public static string UvrInstaller => Path.Combine(Path.GetDirectoryName(ToolsDirectory.Value)!, "tools", "install-uvr-denoise.py");
    public static string NoiseProfileCache => Path.Combine(CacheRoot, "noise-profile");
    public static string UvrDenoiseScript => Path.Combine(Path.GetDirectoryName(ToolsDirectory.Value)!, "tools", "uvr-denoise", "uvr_denoise.py");

    // A release (tools/package-release.py): the tools folder beside the executable.
    private static string BundledTools => Path.Combine(AppContext.BaseDirectory, "tools");
    public static bool IsBundled => Directory.Exists(Path.Combine(BundledTools, "vs"));

    // vspipe finds Python through the user's vapoursynth.toml, keyed by this vsscript's path. On Linux
    // register the release's Python wherever it was unpacked (a Windows release finds it beside Lib by
    // itself). On Windows the development venv is registered whenever its entry is missing: tools/setup.py
    // run from a sandboxed (MSIX) app writes the toml into that app's private AppData, which no one else sees.
    public static void RegisterBundledPython()
    {
        if (OperatingSystem.IsWindows() ? IsBundled || HasWindowsVsscriptEntry() : !IsBundled)
            return;
        if (!File.Exists(Python))
            return;
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(Python)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
            };
            if (OperatingSystem.IsWindows()) { start.ArgumentList.Add("-m"); start.ArgumentList.Add("vapoursynth"); start.ArgumentList.Add("config"); }
            else { start.ArgumentList.Add("-c"); start.ArgumentList.Add(LinuxVapourSynthConfig); }
            using var process = System.Diagnostics.Process.Start(start);
            process?.WaitForExit(15000);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
        }
    }

    // tools/setup.py's VAPOURSYNTH_CONFIG: the standalone Python of a release is linked statically, so
    // `vapoursynth config` finds no libpython by itself; name its lib/libpython3.13.so.1.0.
    private const string LinuxVapourSynthConfig =
        "import pathlib, sys, sysconfig, vapoursynth._utils as u; " +
        "lib = pathlib.Path(sys.base_prefix, 'lib', sysconfig.get_config_var('INSTSONAME') or '-'); " +
        "u._find_python_symbol_path = (lambda: lib) if lib.is_file() else u._find_python_symbol_path; " +
        "u.vapoursynth_config()";

    private static bool HasWindowsVsscriptEntry()
    {
        var vsscript = Path.Combine(Path.GetDirectoryName(WindowsVspipe)!, "vsscript.dll");
        if (!File.Exists(vsscript))
            return true;
        var toml = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "vapoursynth", "vapoursynth.toml");
        try
        {
            return File.Exists(toml) && File.ReadAllText(toml).Contains(vsscript.ToLowerInvariant().Replace("\\", "\\\\"), StringComparison.Ordinal);
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static string FindToolsDirectory()
    {
        if (IsBundled)
            return BundledTools;
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "VideotekaStudio.slnx")))
                return Path.Combine(directory.FullName, ".tools");
        }

        return Path.Combine(AppDataPaths.LocalData, "tools");
    }
}
