namespace KhaozEngine.Gpu.Metal.Internal
{
    /// <summary>The device's shared samplers wrap on every axis, unlike the engine statics of the same names, which clamp.</summary>
    internal static class MetalSharedSamplers
    {
        /// <summary>The device's shared POINT sampler description: nearest on min, mag and mip, wrap on all three
        /// axes. Mirrors <c>Veldrid.SamplerDescription.Point</c>.</summary>
        internal static GpuSamplerDescription Point => new(
            GpuSamplerFilter.MinPointMagPointMipPoint,
            GpuSamplerAddress.Wrap, GpuSamplerAddress.Wrap, GpuSamplerAddress.Wrap);

        /// <summary>The device's shared LINEAR sampler description: bilinear on min, mag and mip, wrap on all
        /// three axes. Mirrors <c>Veldrid.SamplerDescription.Linear</c>.</summary>
        internal static GpuSamplerDescription Linear => new(
            GpuSamplerFilter.MinLinearMagLinearMipLinear,
            GpuSamplerAddress.Wrap, GpuSamplerAddress.Wrap, GpuSamplerAddress.Wrap);
    }
}
