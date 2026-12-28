namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>The shared sampler pair. It wraps, while the engine statics with the same names clamp.</summary>
    internal static class VulkanSharedSamplers
    {
        /// <summary>The device's shared POINT sampler description: nearest on min, mag and mip, WRAP on all three
        /// axes. Mirrors <c>Veldrid.SamplerDescription.Point</c>.</summary>
        internal static GpuSamplerDescription Point => new(
            GpuSamplerFilter.MinPointMagPointMipPoint,
            GpuSamplerAddress.Wrap, GpuSamplerAddress.Wrap, GpuSamplerAddress.Wrap);

        /// <summary>The device's shared LINEAR sampler description: bilinear on min, mag and mip, WRAP on all three
        /// axes. Mirrors <c>Veldrid.SamplerDescription.Linear</c>.</summary>
        internal static GpuSamplerDescription Linear => new(
            GpuSamplerFilter.MinLinearMagLinearMipLinear,
            GpuSamplerAddress.Wrap, GpuSamplerAddress.Wrap, GpuSamplerAddress.Wrap);
    }
}
