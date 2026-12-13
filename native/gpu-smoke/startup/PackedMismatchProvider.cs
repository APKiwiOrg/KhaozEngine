#if PACKED_GPU_SMOKE
using System;
using KhaozEngine.Gpu;

namespace KhaozEngine.Smoke.GpuStartup;

internal sealed class PackedMismatchProvider : IGpuBackendProvider
{
    public bool IsSupported() => false;

    public GpuProviderDevice CreateHeadless()
        => throw new InvalidOperationException("The qualification mismatch provider cannot create a graphics device.");

    public GpuProviderDevice CreateForWindow(in GpuWindowedDeviceRequest request)
        => throw new InvalidOperationException("The qualification mismatch provider cannot create a graphics device.");
}
#endif
