namespace KhaozEngine.Gpu.Internal;

internal readonly record struct GpuWindowHostRequest(GpuWindowedDeviceRequest Device, bool DrawableAvailable = false);

internal interface IGpuWindowHostPreparation
{
    GpuWindowHostRequest PrepareWindow(in GpuWindowHostRequest request);
    GpuProviderDevice CreateForPreparedWindow(in GpuWindowHostRequest request);
}
