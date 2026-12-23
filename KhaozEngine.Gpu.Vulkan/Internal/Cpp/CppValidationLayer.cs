using System;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

/// <summary>Asks the Vulkan loader the native library opens for the Khronos validation layer.</summary>
internal static unsafe class CppValidationLayer
{
    const string LoaderOverride = "KHAOZ_NATIVE_VULKAN_LOADER";

    // The names native/src/gpu/vulkan/loader.cpp tries, in its order.
    static readonly string[] MacLoaders =
    [
        "libvulkan.dylib", "libvulkan.1.dylib", "/usr/local/lib/libvulkan.dylib",
        "libMoltenVK.dylib", "vulkan.framework/vulkan", "MoltenVK.framework/MoltenVK",
    ];
    static readonly string[] LinuxLoaders = ["libvulkan.so.1", "libvulkan.so"];

    /// <summary>True only when the loader lists its layers and the Khronos one is not among them.</summary>
    internal static bool IsMissing()
    {
        if (!TryOpenLoader(out nint loader)) return false;
        try
        {
            return NativeLibrary.TryGetExport(loader, VulkanGlobalEntryPoints.BootstrapName, out nint bootstrap)
                && IsMissing((delegate* unmanaged<nint, byte*, nint>)bootstrap);
        }
        finally
        {
            NativeLibrary.Free(loader);
        }
    }

    static bool IsMissing(delegate* unmanaged<nint, byte*, nint> resolve)
    {
        delegate* unmanaged<uint*, LayerProperties*, Result> enumerate;
        fixed (byte* name = "vkEnumerateInstanceLayerProperties\0"u8)
            enumerate = (delegate* unmanaged<uint*, LayerProperties*, Result>)resolve(0, name);
        uint count = 0;
        if (enumerate == null || enumerate(&count, null) != Result.Success) return false;

        var layers = new LayerProperties[count];
        fixed (LayerProperties* rows = layers)
        {
            if (enumerate(&count, rows) != Result.Success) return false;
            for (int i = 0; i < layers.Length; i++)
                if (Marshal.PtrToStringUTF8((nint)rows[i].LayerName) == VulkanValidation.LayerName) return false;
        }
        return true;
    }

    static bool TryOpenLoader(out nint loader)
    {
        if (Environment.GetEnvironmentVariable(LoaderOverride) is { } path)
            return NativeLibrary.TryLoad(path, out loader);
        if (OperatingSystem.IsWindows())
            return NativeLibrary.TryLoad("vulkan-1.dll", typeof(CppValidationLayer).Assembly, DllImportSearchPath.System32, out loader);
        foreach (string name in OperatingSystem.IsMacOS() ? MacLoaders : LinuxLoaders)
            if (NativeLibrary.TryLoad(name, out loader)) return true;
        loader = 0;
        return false;
    }
}
