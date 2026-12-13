using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal static class CppNativeExports
{
    internal const uint ExpectedAbi = KHAOZ_NATIVE_ABI_VERSION;

    internal static void Require()
    {
        try
        {
            NativeGpuApi.Require(prelink: true);
        }
        catch (NativeLibraryUnavailableException ex)
        {
            throw new VulkanBackendCreationUnsupportedException(VulkanBackendCreationRefusal.NativeLibraryUnavailable,
                "The native Vulkan candidate cannot load the shared native runtime.", ex)
            {
                RuntimeIdentifier = ex.RuntimeIdentifier,
                ExpectedAbi = ex.ExpectedAbi,
                ActualAbi = ex.ActualAbi,
            };
        }
    }
}
