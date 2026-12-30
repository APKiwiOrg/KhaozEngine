using System;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_presentation_flag;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe class CppGpuWindowDevice : CppGpuDevice, IGpuSwapchainCapture, IGpuWindowHostResume,
    IGpuPresentCount
{
    internal const string PresentFenceWarning = "Vulkan swapchain maintenance is unavailable. Present retirement uses "
        + "best-effort present queue idle, which cannot guarantee presentation engine completion.";

    internal static readonly ILogger LogSink = Log.For<CppGpuWindowDevice>();

    internal CppGpuWindowDevice(ulong handle, CppValidationDelivery? validation,
        GpuPipelineDiagnosticRequest diagnostics, VulkanValidationMode validationMode, string? pipelineCache, GpuWindowKind windowKind)
        : base(handle, validation, diagnostics, validationMode, pipelineCache, frameFixture: true, windowKind: windowKind)
    {
        const uint queueIdle = (uint)khaoz_gpu_window_device_feature.KHAOZ_GPU_WINDOW_DEVICE_PRESENT_QUEUE_IDLE;
        if ((ReadPresentationObservation().device_features & queueIdle) != 0)
            LogSink.Warn(PresentFenceWarning);
    }

    public bool SwapchainCopySourceRequested
    {
        get => HasFlag(ReadPresentation(), KHAOZ_GPU_PRESENTATION_CAPTURE_REQUESTED);
        set => ConfigurePresentation(khaoz_gpu_presentation_field.KHAOZ_GPU_PRESENTATION_FIELD_CAPTURE,
            nameof(SwapchainCopySourceRequested), capture: value);
    }

    public bool SwapchainCopySupported => HasFlag(ReadPresentation(), KHAOZ_GPU_PRESENTATION_CAPTURE_SUPPORTED);

    public bool SwapchainCopyable => HasFlag(ReadPresentation(), KHAOZ_GPU_PRESENTATION_CAPTURE_ENABLED);

    public void CopySwapchainColor(IGpuCommandList commands, IGpuTexture destination)
    {
        const string operation = nameof(CopySwapchainColor);
        ulong owner = Handle;
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(destination);

        if (commands is not CppGpuCommands list || destination is not CppGpuTexture texture)
        {
            var frame = ReadPresentation();
            if (!HasFlag(frame, KHAOZ_GPU_PRESENTATION_CAPTURE_ENABLED)) throw SwapchainNotCopyable();
            SwapchainCopyCheck.RequireDestination(frame.width, frame.height, (GpuPixelFormat)frame.format, destination);
            list = CppGpuResource.Require<CppGpuCommands>(commands, nameof(commands), operation, "command list");
            texture = CppGpuResource.Require<CppGpuTexture>(destination, nameof(destination), operation, "texture");
        }

        ulong target = texture.Handle;
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_copy_swapchain_color(owner, list.Handle, target, &refusal);
        switch ((khaoz_gpu_reason)refusal.reason)
        {
            case KHAOZ_GPU_REASON_SWAPCHAIN_NOT_COPYABLE:
                throw SwapchainNotCopyable();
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

    void IGpuWindowHostResume.ResumePresentation() => Present();

    ulong IGpuPresentCount.Presents => ReadPresentation().presents;

    static bool HasFlag(khaoz_gpu_presentation_snapshot frame, khaoz_gpu_presentation_flag flag)
        => (frame.flags & (uint)flag) != 0;

    static GpuSwapchainCopyStateException SwapchainNotCopyable()
        => new(GpuSwapchainCopyRefusal.SwapchainNotCopyable, "The device has no acquired copyable swapchain image.")
        { Command = nameof(CopySwapchainColor) };
}
