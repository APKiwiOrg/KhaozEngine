using System.Runtime.InteropServices;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal.Internal.ObjC;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal unsafe partial class CppMetalDevice
{
    readonly MetalDeviceLossLatch _loss = new(new DeviceLiveness());

    /// <summary>Notes a loss the record names, then throws for any refused call.</summary>
    internal void Check(int status, in khaoz_gpu_refusal refusal, string command, string? parameter = null,
        string kind = "device")
    {
        NoteLoss(in refusal);
        CppMetalCall.Check(status, in refusal, command, parameter, kind);
    }

    // A call that a loss turned into nothing succeeds and still names the failure that lost the device.
    internal void NoteLoss(in khaoz_gpu_refusal refusal)
    {
        if (!CppMetalCall.IsLost(in refusal) || _loss.IsLost || ReadLoss()) return;
        // The destroy that met the loss already released the handle that carried Metal's own description.
        Latch(refusal.driver_result, refusal.driver_call, string.Empty);
    }

    bool ReadLoss()
    {
        ulong handle = HandleOrZero;
        if (handle == 0) return false;
        var loss = new khaoz_gpu_device_loss
        {
            size = (uint)sizeof(khaoz_gpu_device_loss),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
        };
        khaoz_gpu_refusal refusal;
        if (khaoz_gpu_device_read_loss(handle, &loss, &refusal) != 0 || loss.lost == 0) return false;
        Latch(loss.driver_result, loss.driver_call, Marshal.PtrToStringUTF8((nint)(&loss.detail.e0)) ?? string.Empty);
        return true;
    }

    void Latch(int code, sbyte* call, string description)
    {
        const int noError = -1;
        var error = code == noError ? MTLCommandBufferError.None : (MTLCommandBufferError)code;
        _loss.Check(new MetalCommandBufferFault(MTLCommandBufferStatus.Error, error, description),
            Marshal.PtrToStringUTF8((nint)call) ?? string.Empty);
    }
}
