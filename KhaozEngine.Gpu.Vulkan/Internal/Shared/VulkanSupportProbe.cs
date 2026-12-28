namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>What the support probe says about a machine with no Vulkan loader or no driver.</summary>
    internal static partial class VulkanSupportProbe
    {
        /// <summary>
        /// The sentence for a machine with NO Vulkan loader on it at all. A named constant rather than a literal
        /// because two readers need to recognise the state and not merely read it: the provider's creation
        /// refusal quotes it, and the integration test branches on it to assert the right half of the contract on
        /// whatever machine it is running on.
        /// </summary>
        internal const string NoLoaderResolved =
            "no Vulkan loader could be found on this machine, which is vulkan-1.dll on Windows and libvulkan "
            + "elsewhere";

        /// <summary>
        /// The sentence for a machine with a Vulkan LOADER and no DRIVER behind it, which is one machine state
        /// with two spellings: <c>vkCreateInstance</c> answering <c>VK_ERROR_INCOMPATIBLE_DRIVER</c>, and an
        /// instance that creates and then enumerates zero physical devices. Named once so the two paths cannot
        /// drift into describing the same machine two different ways, and so the reader is told the fix rather
        /// than only the fault.
        /// </summary>
        internal const string NoDriverInstalled =
            "a Vulkan loader is installed on this machine but no Vulkan driver (ICD) is, so there is nothing "
            + "behind the loader for an instance to run on. On a bare CI runner or a headless server that is the "
            + "expected state, and installing mesa-vulkan-drivers, which brings the lavapipe software "
            + "rasterizer, is what makes the native Vulkan backend real there";
    }
}
