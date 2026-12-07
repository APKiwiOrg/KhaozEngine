using System;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>Creates and destroys Vulkan modules from bundled SPIR-V.</summary>
    internal interface IVulkanShaderApi
    {
        /// <summary><c>vkCreateShaderModule</c> over the SPIR-V bytes VERBATIM. The bytes are 4-byte aligned by
        /// construction (a SPIR-V module is a word stream) and are not inspected, rewritten or patched anywhere on
        /// this path.</summary>
        /// <param name="spirv">The module's SPIR-V, as the front end emitted it.</param>
        /// <returns>The <c>VkShaderModule</c> handle. Never 0 on success.</returns>
        ulong CreateShaderModule(ReadOnlySpan<byte> spirv);

        /// <summary><c>vkDestroyShaderModule</c>. Terminal, and skipped on a dead device, like every other destroy
        /// in this package.</summary>
        void DestroyShaderModule(ulong module);
    }
}
