using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal;

internal sealed partial class NativeRendererHandle
{
    /// <summary>Whether the loss of the device explains a refusal. A caller fault has its own reason and never counts.</summary>
    internal static bool LossExplains(IGpuDevice device, NativeRendererException refusal) =>
        refusal.Reason is NativeRendererRefusal.DeviceUnavailable or NativeRendererRefusal.RecordGpuFailure
            or NativeRendererRefusal.AssetGpuFailure or NativeRendererRefusal.ProgramCreation
            or NativeRendererRefusal.ResourceRetirement
        && device.Diagnostics.IsDeviceLost;

    // A release on a lost device is a no-op everywhere else in the engine, and the native asset store refuses it.
    void CheckReleaseCall(int status, khaoz_render_refusal refusal)
    {
        try { CheckAssetCall(status, refusal); }
        catch (NativeRendererException error) when (LossExplains(_device, error)) { }
    }
}
