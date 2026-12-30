namespace KhaozEngine.Gpu;

internal sealed record GpuDeviceCloseState(GpuCloseRefusal Reason, bool MayHideWindow, GpuWindowKind? WindowKind);

internal interface IGpuDeviceCloseState
{
    GpuDeviceCloseState? FailedClose { get; }
}
