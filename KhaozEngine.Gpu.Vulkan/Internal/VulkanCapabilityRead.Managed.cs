using System;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>
    /// DECISION V-G1's CAPABILITY ASSEMBLY, WITH NO DEVICE IN IT. Section 14 of
    /// <c>docs/design/VULKAN-NATIVE-BACKEND-DESIGN-2026-08-05.md</c> carries a member-by-member table saying where
    /// each <see cref="GpuCapabilities"/> member comes from on this backend, and five of the nine are CONSTANTS of
    /// the configuration this backend creates rather than answers a device gives. Those five, the device-name
    /// normalisation and the sample-count floor are all here, so every rule that decides what the engine believes
    /// about the device is a plain <c>[Fact]</c> on a machine with no Vulkan loader at all.
    /// <para>
    /// THE THREE ANSWERS A DEVICE ACTUALLY GIVES are the reported device name, <c>samplerAnisotropy</c> off the
    /// feature chain, and the <c>R32_SFLOAT</c> format-properties read behind
    /// <see cref="GpuCapabilities.SupportsShadowMaps"/> (colour attachment and sampled image, the pair
    /// <see cref="VulkanPhysicalDeviceReader.ShadowMapFormatFeatures"/> pins).
    /// <see cref="VulkanPhysicalDeviceReader"/> asks for those against a real <c>VkPhysicalDevice</c> and hands
    /// them here as plain data, which is the whole split.
    /// </para>
    /// <para>
    /// PARITY WITH THE INCUMBENT WAS THE POINT, AND ZERO MEMBERS WERE PERMITTED TO DIFFER (V-G1), which was a
    /// stricter bar than the Direct3D 11 backend's. Issue #853 later found one loss in the shared maximum-only
    /// capability model, where a sparse Vulkan sample-count mask could not survive into this answer. The other
    /// members still retain the parity recorded here. The original comparison was against
    /// <c>KhaozEngine.Gpu.Internal.VeldridMap.SupportsCompletionFences</c> (deleted in 18.0.0) already answered
    /// true for <c>GraphicsBackend.Vulkan</c>. <c>VeldridMap.ReadCapabilities</c> was what the incumbent
    /// answered and this read was matched against it member for member, with
    /// <c>NativeVsVeldridVulkanCapabilityParityTests</c> asserting it with nothing exempted. A difference that
    /// parity test found was a bug HERE until proven otherwise. The bar was met, and both went away with the
    /// incumbent in 18.0.0.
    /// </para>
    /// <para>
    /// <b>THE SAMPLE-COUNT SET IS PASSED IN.</b> The caller owns the per-format driver queries and
    /// <see cref="VulkanMsaaLimit.SupportedOverTheEngineTargets"/> owns their intersection. This type copies that
    /// set into the shared capability value and derives the compatibility maximum from it.
    /// </para>
    /// </summary>
    internal static partial class VulkanCapabilityRead
    {
        /// <summary>Every Vulkan implementation honours a sampler mip LOD bias: <c>mipLodBias</c> is a plain field
        /// of <c>VkSamplerCreateInfo</c> with no feature bit behind it, bounded only by the
        /// <c>maxSamplerLodBias</c> limit. There is no device to ask and no fallback to write.</summary>
        internal const bool SamplerLodBias = true;

        /// <summary>Compute shaders are core Vulkan rather than an optional feature: there is no feature bit to
        /// read and no device to ask, so this is a constant on both paths. The incumbent reported true for Vulkan
        /// through the same reasoning.</summary>
        internal const bool SupportsCompute = true;

        /// <summary>
        /// TRUE, unlike the Direct3D 11 native backend's, and this is where V-G1's zero-permitted-difference bar
        /// comes from. A fence handed to <c>Submit</c> is a value on the device's one timeline semaphore that
        /// <c>vkQueueSubmit</c> itself signals on GPU completion (V-F1), and the incumbent answered true for
        /// Vulkan too, so the member that had to be exempted on the other backend is identical here.
        /// </summary>
        internal const bool SupportsCompletionFences = true;

        /// <summary>One sample, which is how "no MSAA" is spelled everywhere in the seam, and the floor
        /// <see cref="VulkanMsaaLimit.Reduce"/> answers with for a mask carrying no recognised bit.</summary>
        internal const int NoMultisampling = 1;

        /// <summary>How many colour attachments one framebuffer and one pipeline may write at once: the smaller of
        /// the device's <c>maxColorAttachments</c> and <c>maxFragmentOutputAttachments</c>. The fragment shader writes
        /// each attachment through its own output, so both limits bind.</summary>
        internal static uint ColorAttachmentLimit(uint maxColorAttachments, uint maxFragmentOutputAttachments)
            => Math.Min(maxColorAttachments, maxFragmentOutputAttachments);

        /// <summary>
        /// Section 14's table, assembled. Everything not passed in is a constant above, and every constant is
        /// asserted BY VALUE in the parity test rather than read back from here, so a change to one fails that
        /// test rather than agreeing with itself.
        /// </summary>
        /// <param name="deviceName">The driver's own <c>VkPhysicalDeviceProperties.deviceName</c>, before the
        /// loggable substitution.</param>
        /// <param name="samplerAnisotropy">The device's <c>samplerAnisotropy</c> feature bit, which is also
        /// whether this backend asked <c>vkCreateDevice</c> for it.</param>
        /// <param name="supportsShadowMaps">Whether <c>R32_SFLOAT</c> can be both a colour attachment and a
        /// sampled image, off <c>vkGetPhysicalDeviceFormatProperties</c>. That pair, and not the depth-stencil one
        /// the capability's name suggests, is what the shadow pass needs and what the incumbent asked
        /// (<see cref="VulkanPhysicalDeviceReader.ShadowMapFormatFeatures"/>).</param>
        /// <param name="supportedMsaaSampleCounts">Sample counts shared by every engine MRT attachment.</param>
        /// <param name="maxColorAttachments">The device's colour attachment limit
        /// (<see cref="ColorAttachmentLimit"/>).</param>
        /// <param name="timestamps">The selected queue's valid bits and the device's timestamp period.</param>
        /// <param name="maxFragmentStorageBuffers">The selected device's per-stage storage buffer limit.</param>
        /// <param name="maxStorageBufferRangeBytes">The selected physical device's maxStorageBufferRange.</param>
        /// <param name="signedZeroInfNanPreserveFloat32">Requested per-stage arithmetic policy or float-control capability.</param>
        /// <param name="maxRenderTexture2DDimension">The smaller of the image and both framebuffer axis limits.</param>
        internal static GpuCapabilities Assemble(
            string? deviceName,
            bool samplerAnisotropy,
            bool supportsShadowMaps,
            GpuSampleCounts supportedMsaaSampleCounts,
            int maxColorAttachments, VulkanTimestampSupport timestamps = default, int maxFragmentStorageBuffers = 4,
            uint maxStorageBufferRangeBytes = 0, bool signedZeroInfNanPreserveFloat32 = false,
            uint maxRenderTexture2DDimension = 0)
            => GpuCapabilities.FromSupportedMsaaSampleCounts(
                clipSpaceYInverted: ClipSpaceYInverted,
                depthRangeZeroToOne: DepthRangeZeroToOne,
                supportedMsaaSampleCounts: supportedMsaaSampleCounts,
                deviceName: ReportedDeviceName(deviceName),
                samplerAnisotropy: samplerAnisotropy,
                samplerLodBias: SamplerLodBias,
                supportsShadowMaps: supportsShadowMaps,
                supportsCompute: SupportsCompute,
                supportsCompletionFences: SupportsCompletionFences) with
            {
                MaxColorAttachments = maxColorAttachments,
                MaxRenderTexture2DDimension = maxRenderTexture2DDimension,
                SupportsShaderFloatControls = signedZeroInfNanPreserveFloat32,
                MaxFragmentStorageBuffers = maxFragmentStorageBuffers,
                SupportsTimestamps = timestamps.IsSupported,
                MaxStorageBufferRangeBytes = maxStorageBufferRangeBytes,
            };
    }
}
