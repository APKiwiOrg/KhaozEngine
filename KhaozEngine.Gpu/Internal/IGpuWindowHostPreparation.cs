namespace KhaozEngine.Gpu.Internal;

/// <summary>A window for a new device. A nonzero platform window token owns the handles, and zero means the caller owns them.</summary>
internal readonly record struct GpuWindowHostRequest(GpuWindowedDeviceRequest Device, bool DrawableAvailable = false,
    nint PlatformWindow = 0);

/// <summary>Creates on the host owner thread outside the context gate and owns backend serialization.</summary>
internal interface IGpuWindowHostPreparation
{
    GpuWindowHostRequest PrepareWindow(in GpuWindowHostRequest request);
    GpuProviderDevice CreateForPreparedWindow(in GpuWindowHostRequest request);
}
