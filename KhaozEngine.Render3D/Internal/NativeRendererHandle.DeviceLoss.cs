using System;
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

    // A frame on a lost device reaches no native call, so a closed handle and a released device are refused here.
    internal void RequireLiveDevice()
    {
        ObjectDisposedException.ThrowIf(IsClosed, this);
        if (((INativeGpuToken)_device).NativeToken != _deviceToken)
            throw CreateRefusal(NativeRendererRefusal.DeviceTokenStale, "The renderer's GPU device has been released");
    }

    // A release on a lost device is a no-op everywhere else in the engine, and the native asset store refuses it.
    void CheckReleaseCall(int status, khaoz_render_refusal refusal)
    {
        try { CheckAssetCall(status, refusal); }
        catch (NativeRendererException error) when (LossExplains(_device, error)) { }
    }
}
