using VideotekaStudio.App.Models;

// Stands in for QSVEncC in tests: a Python script, started directly on Linux and through a .cmd wrapper on Windows,
// where neither shebangs nor os.execvp replace the process.
internal static class CpuEncoder
{
    public static async Task<string> WriteAsync(string directory, string script)
    {
        var path = Path.Combine(directory, "cpu-encoder.py");
        await File.WriteAllTextAsync(path, "#!/usr/bin/env python3\n" + script);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return path;
        }
        var wrapper = Path.Combine(directory, "cpu-encoder.cmd");
        await File.WriteAllTextAsync(wrapper, $"@\"{ExportToolPaths.Python}\" \"{path}\" %*\r\n@exit /b %errorlevel%\r\n");
        return wrapper;
    }
}
