using System.Runtime.InteropServices;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using Silk.NET.Vulkan;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal unsafe partial class CppGpuDevice
{
    readonly VulkanDeviceLossLatch _loss = new(new DeviceLiveness());

    internal (string Call, int ResultCode)? ObservedDeviceLoss => _loss.PublishedLoss;

    /// <summary>Notes a loss the record names, then throws for any refused call.</summary>
    internal void Check(int status, in khaoz_gpu_refusal refusal, string operation, string? paramName = null,
        string kind = "buffer")
    {
        NoteLoss(in refusal);
        CppGpuCall.Check(status, in refusal, operation, paramName, kind);
    }

    // A call that a loss turned into nothing succeeds and still names the first call that reported the loss.
    internal void NoteLoss(in khaoz_gpu_refusal refusal)
    {
        if (refusal.reason == (uint)KHAOZ_GPU_REASON_DEVICE_LOST)
            NoteLoss(refusal.driver_result, refusal.driver_call);
    }

    void NoteLoss(int result, sbyte* call)
    {
        if (!_loss.IsLost) _loss.Check((Result)result, Marshal.PtrToStringUTF8((nint)call) ?? string.Empty);
    }

    void CheckMap(int status, in khaoz_gpu_refusal refusal, string operation, string paramName, string kind = "buffer")
    {
        if (refusal.reason != (uint)KHAOZ_GPU_REASON_DEVICE_LOST)
        {
            Check(status, in refusal, operation, paramName, kind);
            return;
        }
        NoteLoss(in refusal);
        // Another thread can hold the latch and not have stored the site yet. The record always has it.
        string? site = Marshal.PtrToStringUTF8((nint)refusal.driver_call);
        throw new VulkanDeviceMapException(VulkanDeviceMapRefusal.LossLatched, CppGpuCall.Message(operation))
        {
            LossReason = _loss.HeaderValue ?? $"{VulkanResultCodes.Token((Result)refusal.driver_result)} at {site}",
            LossSite = site,
            ResultCode = refusal.driver_result,
        };
    }

    string? ReadLossReason()
    {
        if (_loss.IsLost || IsDisposed || IsDisposing) return _loss.HeaderValue;
        var loss = new khaoz_gpu_device_loss
        {
            size = (uint)sizeof(khaoz_gpu_device_loss),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
        };
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_device_read_loss(Handle, &loss, &refusal), in refusal, nameof(Diagnostics));
        if (loss.lost != 0) NoteLoss(loss.driver_result, loss.driver_call);
        return _loss.HeaderValue;
    }
}
