using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_presentation_field;
using static KhaozEngine.Native.Interop.khaoz_gpu_presentation_flag;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe class CppMetalWindowDevice(ulong handle) : CppMetalDevice(handle), IGpuSwapchainCapture
{
    public bool SwapchainCopySourceRequested
    {
        get => HasFlag(ReadPresentation(), KHAOZ_GPU_PRESENTATION_CAPTURE_REQUESTED);
        set => ConfigurePresentation(KHAOZ_GPU_PRESENTATION_FIELD_CAPTURE, nameof(SwapchainCopySourceRequested),
            capture: value);
    }

    public bool SwapchainCopySupported => HasFlag(ReadPresentation(), KHAOZ_GPU_PRESENTATION_CAPTURE_SUPPORTED);

    public bool SwapchainCopyable => HasFlag(ReadPresentation(), KHAOZ_GPU_PRESENTATION_CAPTURE_ENABLED);

    public void CopySwapchainColor(IGpuCommandList commands, IGpuTexture destination)
    {
        const string operation = nameof(CopySwapchainColor);
        ulong device = RequireHandle();
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(destination);
        if (commands is not CppMetalCommands list || destination is not CppMetalTexture texture)
        {
            var frame = ReadPresentation();
            if (!HasFlag(frame, KHAOZ_GPU_PRESENTATION_CAPTURE_ENABLED)) throw NotCopyable();
            SwapchainCopyCheck.RequireDestination(frame.width, frame.height, (GpuPixelFormat)frame.format, destination);
            list = CppMetalResource.Require<CppMetalCommands>(commands, nameof(commands), "command list", operation);
            texture = CppMetalResource.Require<CppMetalTexture>(destination, nameof(destination), "texture", operation);
        }

        ulong target = texture.RequireHandle(operation);
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_copy_swapchain_color(device, list.RequireHandle(operation), target, &refusal);
        switch ((khaoz_gpu_reason)refusal.reason)
        {
            case KHAOZ_GPU_REASON_SWAPCHAIN_NOT_COPYABLE:
                throw NotCopyable();
            case KHAOZ_GPU_REASON_SWAPCHAIN_NOT_BOUND:
                SwapchainCopyCheck.RequireSwapchainBound(false);
                break;
            case KHAOZ_GPU_REASON_SWAPCHAIN_COPY_SHAPE:
                throw SwapchainCopyCheck.DestinationMismatch((uint)refusal.limit, refusal.invalid_value,
                    (GpuPixelFormat)refusal.actual_kind, destination);
        }

        bool destinationRefused = refusal.subject == target;
        Check(status, in refusal, operation, destinationRefused ? nameof(destination) : nameof(commands),
            destinationRefused ? "texture" : "command list");
    }

    public override void Present()
    {
        ulong device = RequireHandle();
        bool reserved = GpuFrameCapture.TryReserve(out string path, out ulong generation);
        nint utf8 = 0;
        uint consumed = 0;
        try
        {
            if (reserved) utf8 = Marshal.StringToCoTaskMemUTF8(path);
            khaoz_gpu_refusal refusal;
            int status = khaoz_gpu_device_frame_boundary_trace(device, (sbyte*)utf8, &consumed, &refusal);
            Check(status, in refusal, nameof(Present));
        }
        finally
        {
            Marshal.FreeCoTaskMem(utf8);
            if (reserved && consumed == 0) GpuFrameCapture.ReturnUnconsumedArm(path, generation);
        }
    }

    static bool HasFlag(khaoz_gpu_presentation_snapshot frame, khaoz_gpu_presentation_flag flag)
        => (frame.flags & (uint)flag) != 0;

    static GpuSwapchainCopyStateException NotCopyable()
        => new(GpuSwapchainCopyRefusal.SwapchainNotCopyable, "The device has no acquired copyable Metal drawable.")
        { Command = nameof(CopySwapchainColor) };
}
