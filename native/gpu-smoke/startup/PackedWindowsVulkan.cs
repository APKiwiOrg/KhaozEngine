#if PACKED_GPU_SMOKE
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using KhaozEngine.Gpu.Qualification;

namespace KhaozEngine.Smoke.GpuStartup;

internal sealed partial record PackedWindowsVulkan(PackedImage Loader, PackedImage Driver, PackedImage? Validation)
{
    [SupportedOSPlatform("windows")]
    internal static PackedWindowsVulkan Read(bool validationArmed, string driverName = "vulkan_lvp.dll") => new(
        ReadLoaded("vulkan-1.dll"), ReadLoaded(driverName),
        validationArmed ? ReadLoaded("VkLayer_khronos_validation.dll") : null);

    [SupportedOSPlatform("windows")]
    static PackedImage ReadLoaded(string name)
    {
        nint handle = GetModuleHandle(name);
        if (handle == 0) throw new InvalidOperationException($"Vulkan did not load {name}.");
        using var image = File.OpenRead(NativeModulePath.Windows(handle));
        return new(NativeModulePath.WindowsFinalPath(image.SafeFileHandle), Convert.ToHexStringLower(SHA256.HashData(image)));
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandle(string name);
}

internal sealed record PackedImage(string Path, string Sha256);
#endif
