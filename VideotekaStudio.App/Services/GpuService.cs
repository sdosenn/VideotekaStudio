using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

// A GPU as Vulkan numbers it (NNEDI3 Vulkan's device_index), with the name and vendor the system gives it.
public sealed record GpuDevice(int VulkanIndex, string Name, EncoderVendor? Vendor)
{
    public override string ToString() => Name;
}

// The export GPU: its vendor's encoder, QTGMC's Vulkan interpolation, UVR and live capture's H.264 all use it.
public static partial class GpuService
{
    private static Task<IReadOnlyList<GpuDevice>>? _devices;

    public static Task<IReadOnlyList<GpuDevice>> ListAsync() => _devices ??= Task.Run(Enumerate);

    private static async Task<IReadOnlyList<GpuDevice>> Enumerate()
    {
        try
        {
            // FFmpeg's Vulkan device listing uses the same loader and order as NNEDI3 Vulkan.
            var info = new ProcessStartInfo(ExportToolPaths.Ffmpeg)
            {
                RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
            };
            foreach (var argument in new[] { "-hide_banner", "-nostdin", "-v", "verbose", "-init_hw_device", "vulkan",
                         "-f", "lavfi", "-i", "nullsrc=s=16x16", "-frames:v", "1", "-f", "null", "-" })
                info.ArgumentList.Add(argument);
            using var process = Process.Start(info);
            if (process is null) return [];
            var log = process.StandardError.ReadToEndAsync();
            _ = process.StandardOutput.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { process.Kill(true); }
            return Parse(await log, SystemGpu);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            Debug.WriteLine($"GPU listing: {exception.Message}");
            return [];
        }
    }

    [GeneratedRegex(@"^\[Vulkan @ [^\]]+\]\s+(\d+): (.+) \((discrete|integrated|virtual|cpu|other)\) \(0x([0-9a-fA-F]+)\)\s*$", RegexOptions.Multiline)]
    private static partial Regex VulkanDevice();

    // ffmpeg -init_hw_device vulkan's "GPU listing" lines; lookup gives the system's vendor and name for a PCI device id.
    internal static IReadOnlyList<GpuDevice> Parse(string log, Func<int, (EncoderVendor? Vendor, string? Name)> lookup)
    {
        var devices = new List<GpuDevice>();
        foreach (Match match in VulkanDevice().Matches(log))
        {
            if (match.Groups[3].Value == "cpu") continue;   // llvmpipe, SwiftShader
            var index = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            if (devices.Any(device => device.VulkanIndex == index)) continue;
            var vulkanName = match.Groups[2].Value.Trim();
            var (vendor, systemName) = lookup(int.Parse(match.Groups[4].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            var name = systemName ?? vulkanName;
            var same = devices.Count(device => device.Name == name || device.Name.StartsWith(name + " #", StringComparison.Ordinal));
            devices.Add(new GpuDevice(index, same == 0 ? name : $"{name} #{same + 1}", vendor ?? VendorFromName(vulkanName)));
        }
        return devices;
    }

    internal static EncoderVendor? VendorOfPci(int vendorId) => vendorId switch
    {
        0x8086 => EncoderVendor.Intel, 0x1002 => EncoderVendor.Amd, 0x10de => EncoderVendor.Nvidia, _ => null
    };

    internal static EncoderVendor? VendorFromName(string name) =>
        name.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? EncoderVendor.Intel
        : name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || name.Contains("GeForce", StringComparison.OrdinalIgnoreCase) ? EncoderVendor.Nvidia
        : name.Contains("AMD", StringComparison.OrdinalIgnoreCase) || name.Contains("Radeon", StringComparison.OrdinalIgnoreCase) ||
          name.Contains("Ryzen", StringComparison.OrdinalIgnoreCase) ? EncoderVendor.Amd
        : null;

    // Windows: the PCI device's name in the registry ("AMD Radeon 740M Graphics" where Vulkan says "Ryzen 5").
    // Linux: the vendor of the DRM device with this PCI id; the Vulkan driver's name is already descriptive.
    private static (EncoderVendor?, string?) SystemGpu(int deviceId)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // Device Manager's name (DeviceDesc "@oem46.inf,%amd15c8.5%;AMD Radeon 740M Graphics");
                // the display class key's DriverDesc can be as short as Vulkan's.
                using var pci = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI");
                foreach (var key in pci?.GetSubKeyNames() ?? [])
                {
                    var match = Regex.Match(key, @"^VEN_([0-9A-F]{4})&DEV_([0-9A-F]{4})", RegexOptions.IgnoreCase);
                    if (!match.Success || int.Parse(match.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) != deviceId) continue;
                    using var device = pci!.OpenSubKey(key);
                    foreach (var instance in device?.GetSubKeyNames() ?? [])
                    {
                        using var entry = device!.OpenSubKey(instance);
                        if (entry?.GetValue("Driver") is not string driver ||
                            !driver.StartsWith("{4d36e968-e325-11ce-bfc1-08002be10318}", StringComparison.OrdinalIgnoreCase)) continue;
                        var name = entry.GetValue("FriendlyName") as string is { Length: > 0 } friendly ? friendly
                            : (entry.GetValue("DeviceDesc") as string)?.Split(';')[^1].Trim();
                        return (VendorOfPci(int.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)),
                            string.IsNullOrWhiteSpace(name) ? null : name);
                    }
                }
            }
            else if (Directory.Exists("/sys/class/drm"))
            {
                foreach (var card in Directory.GetDirectories("/sys/class/drm", "card*"))
                {
                    var device = Path.Combine(card, "device");
                    if (!File.Exists(Path.Combine(device, "device")) || !File.Exists(Path.Combine(device, "vendor"))) continue;
                    if (Convert.ToInt32(File.ReadAllText(Path.Combine(device, "device")).Trim(), 16) == deviceId)
                        return (VendorOfPci(Convert.ToInt32(File.ReadAllText(Path.Combine(device, "vendor")).Trim(), 16)), null);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException or System.Security.SecurityException)
        {
            Debug.WriteLine($"GPU lookup: {exception.Message}");
        }
        return (null, null);
    }

    // The encoder tools/setup.py installed for this GPU's vendor, if any.
    public static string? EncoderFor(GpuDevice gpu) => ExportToolPaths.InstalledEncoders
        .FirstOrDefault(path => gpu.Vendor is { } vendor && ExportToolPaths.VendorOf(path) == vendor);

    public static string SetupName(EncoderVendor vendor) => vendor switch
    {
        EncoderVendor.Nvidia => "nvidia", EncoderVendor.Amd => "amd", _ => "intel"
    };
}
