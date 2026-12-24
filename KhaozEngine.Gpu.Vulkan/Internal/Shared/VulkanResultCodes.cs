using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>Names the results of Vulkan calls.</summary>
    internal static partial class VulkanResultCodes
    {
        /// <summary>Whether <paramref name="result"/> IS a device loss, which is the one failure that latches.
        /// Every other failure is the caller's to report or throw, because only the caller knows whether its own
        /// failed call is recoverable.
        /// <para>
        /// <c>VK_ERROR_DEVICE_LOST</c> and nothing else. Vulkan has no equivalent of the Direct3D
        /// <c>DEVICE_RESET</c> and <c>DEVICE_HUNG</c> split: the reason a device went is reported through
        /// <c>VK_EXT_device_fault</c> when the driver supports it, not through the result code.
        /// </para></summary>
        internal static bool IsDeviceLoss(Result result) => result == Result.ErrorDeviceLost;

        internal static string Token(int result) => Token((Result)result);

        /// <summary>The stable token for a result, for a telemetry header field that has to group cleanly across
        /// sessions. The spec's own spelling, so it can be searched for.</summary>
        internal static string Token(Result result) => result switch
        {
            Result.Success => "VK_SUCCESS",
            Result.ErrorDeviceLost => "VK_ERROR_DEVICE_LOST",
            Result.ErrorOutOfHostMemory => "VK_ERROR_OUT_OF_HOST_MEMORY",
            Result.ErrorOutOfDeviceMemory => "VK_ERROR_OUT_OF_DEVICE_MEMORY",
            Result.ErrorInitializationFailed => "VK_ERROR_INITIALIZATION_FAILED",
            Result.ErrorLayerNotPresent => "VK_ERROR_LAYER_NOT_PRESENT",
            Result.ErrorExtensionNotPresent => "VK_ERROR_EXTENSION_NOT_PRESENT",
            Result.ErrorFeatureNotPresent => "VK_ERROR_FEATURE_NOT_PRESENT",
            Result.ErrorIncompatibleDriver => "VK_ERROR_INCOMPATIBLE_DRIVER",
            Result.ErrorTooManyObjects => "VK_ERROR_TOO_MANY_OBJECTS",
            _ => result.ToString(),
        };
    }
}
