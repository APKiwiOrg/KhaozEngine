namespace KhaozEngine.Gpu.Internal;

internal readonly record struct GpuWindowHostRequest(GpuWindowedDeviceRequest Device, bool DrawableAvailable = false,
    bool PlatformOwned = false);

/// <summary>Creates on the host owner thread outside the context gate and owns backend serialization.</summary>
internal interface IGpuWindowHostPreparation
{
    GpuWindowHostRequest PrepareWindow(in GpuWindowHostRequest request);
    GpuProviderDevice CreateForPreparedWindow(in GpuWindowHostRequest request);
}
