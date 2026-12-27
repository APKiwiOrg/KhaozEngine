using System;

namespace KhaozEngine.Gpu.Vulkan.Internal;

/// <summary>What helps a Windows player whose graphics driver cannot run the platform's default backend.</summary>
internal static class VulkanDriverRemedy
{
    /// <summary>Ends a creation refusal with the remedy on Windows and returns it unchanged elsewhere.</summary>
    internal static string Append(string message)
        => !OperatingSystem.IsWindows() ? message : message.TrimEnd('.')
            + ". Install or update the graphics driver from the maker of the GPU. If the driver is current, the "
            + "graphics card may be too old for Vulkan 1.3, which a new driver does not change.";
}
