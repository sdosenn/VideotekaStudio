using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

// A GPU as Vulkan numbers it (NNEDI3 Vulkan's device_index), with the name and vendor the system gives it.
public sealed record GpuDevice(int VulkanIndex, string Name, EncoderVendor? Vendor)
{
    public override string ToString() => Name;
}

// The export GPU: its vendor's encoder, QTGMC's Vulkan interpolation, UVR and live capture's H.264 all use it.
public static class GpuService
{
    private static Task<IReadOnlyList<GpuDevice>>? _devices;

    public static Task<IReadOnlyList<GpuDevice>> ListAsync() => _devices ??= Task.Run(Enumerate);

    private static IReadOnlyList<GpuDevice> Enumerate()
    {
        try
        {
            return Build(VulkanDevices(), SystemGpu);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or
                                          BadImageFormatException or InvalidOperationException)
        {
            Debug.WriteLine($"GPU listing: {exception.Message}");
            return [];
        }
    }

    internal readonly record struct VulkanDevice(int Index, string Name, int Type, int VendorId, int DeviceId);

    // lookup gives the system's vendor and name for a PCI device id ("AMD Radeon 740M Graphics" where Vulkan says "Ryzen 5").
    internal static IReadOnlyList<GpuDevice> Build(IEnumerable<VulkanDevice> vulkan, Func<int, (EncoderVendor? Vendor, string? Name)> lookup)
    {
        var devices = new List<GpuDevice>();
        foreach (var device in vulkan)
        {
            if (device.Type == 4) continue;   // VK_PHYSICAL_DEVICE_TYPE_CPU: llvmpipe, SwiftShader
            var (vendor, systemName) = lookup(device.DeviceId);
            var name = systemName ?? device.Name;
            var same = devices.Count(gpu => gpu.Name == name || gpu.Name.StartsWith(name + " #", StringComparison.Ordinal));
            devices.Add(new GpuDevice(device.Index, same == 0 ? name : $"{name} #{same + 1}",
                vendor ?? VendorOfPci(device.VendorId) ?? VendorFromName(device.Name)));
        }
        return devices;
    }

    // The Vulkan loader's physical devices, in the order NNEDI3 Vulkan's device_index counts them.
    private static List<VulkanDevice> VulkanDevices()
    {
        var library = NativeLibrary.Load(OperatingSystem.IsWindows() ? "vulkan-1.dll" : "libvulkan.so.1");
        try
        {
            var create = Function<CreateInstance>(library, "vkCreateInstance");
            var enumerate = Function<EnumeratePhysicalDevices>(library, "vkEnumeratePhysicalDevices");
            var properties = Function<GetPhysicalDeviceProperties>(library, "vkGetPhysicalDeviceProperties");
            var destroy = Function<DestroyInstance>(library, "vkDestroyInstance");
            var application = Marshal.StringToHGlobalAnsi("Videoteka Studio");
            var applicationInfo = Marshal.AllocHGlobal(Marshal.SizeOf<ApplicationInfo>());
            var buffer = Marshal.AllocHGlobal(4096);   // VkPhysicalDeviceProperties is about 820 bytes
            try
            {
                Marshal.StructureToPtr(new ApplicationInfo { Name = application, ApiVersion = 1 << 22 }, applicationInfo, false);
                var info = new InstanceCreateInfo { Type = 1, ApplicationInfo = applicationInfo };
                if (create(ref info, IntPtr.Zero, out var instance) != 0)
                    throw new InvalidOperationException("vkCreateInstance failed");
                try
                {
                    uint count = 0;
                    if (enumerate(instance, ref count, null) != 0 || count == 0) return [];
                    var handles = new IntPtr[count];
                    if (enumerate(instance, ref count, handles) < 0) return [];
                    var devices = new List<VulkanDevice>();
                    for (var index = 0; index < count; index++)
                    {
                        properties(handles[index], buffer);
                        devices.Add(new VulkanDevice(index, Marshal.PtrToStringUTF8(buffer + 20) ?? $"GPU {index}",
                            Marshal.ReadInt32(buffer, 16), Marshal.ReadInt32(buffer, 8), Marshal.ReadInt32(buffer, 12)));
                    }
                    return devices;
                }
                finally
                {
                    destroy(instance, IntPtr.Zero);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                Marshal.FreeHGlobal(applicationInfo);
                Marshal.FreeHGlobal(application);
            }
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    private static T Function<T>(IntPtr library, string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));

    private delegate int CreateInstance(ref InstanceCreateInfo info, IntPtr allocator, out IntPtr instance);
    private delegate int EnumeratePhysicalDevices(IntPtr instance, ref uint count, IntPtr[]? devices);
    private delegate void GetPhysicalDeviceProperties(IntPtr device, IntPtr properties);
    private delegate void DestroyInstance(IntPtr instance, IntPtr allocator);

    [StructLayout(LayoutKind.Sequential)]
    private struct ApplicationInfo
    {
        public int Type;   // VK_STRUCTURE_TYPE_APPLICATION_INFO
        public IntPtr Next, Name;
        public uint Version;
        public IntPtr EngineName;
        public uint EngineVersion, ApiVersion;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InstanceCreateInfo
    {
        public int Type;   // VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO
        public IntPtr Next;
        public uint Flags;
        public IntPtr ApplicationInfo;
        public uint LayerCount;
        public IntPtr Layers;
        public uint ExtensionCount;
        public IntPtr Extensions;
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
