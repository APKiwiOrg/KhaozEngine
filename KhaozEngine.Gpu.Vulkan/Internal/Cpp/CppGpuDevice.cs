using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal unsafe partial class CppGpuDevice : IGpuDevice, IGpuFencedReadback, IGpuCloseDrain, IGpuDeviceCloseState, INativeGpuToken
{
    ulong INativeGpuToken.NativeToken => Volatile.Read(ref _handle);
    GpuDeviceCloseState? IGpuDeviceCloseState.FailedClose => _failedClose;

    static readonly ILogger SurfaceLog = Log.Get(VulkanSurfaceLoss.LoggerName);

    ulong _handle;
    Queue<ulong>? _deferredChildReleases;
    readonly bool _softwareAdapter;
    readonly CppValidationDelivery? _validation;
    readonly GpuWindowKind? _windowKind;
    GpuDeviceCloseState? _failedClose;

    internal CppGpuDevice(ulong handle, CppValidationDelivery? validation, GpuPipelineDiagnosticRequest diagnostics,
        VulkanValidationMode validationMode, string? pipelineCache, bool frameFixture = false, GpuWindowKind? windowKind = null)
    {
        _handle = handle;
        _validation = validation;
        _windowKind = windowKind;
        PipelineCache = CppPipelineCache.Open(handle, pipelineCache);
        var current = Describe();
        var info = current.legacy;
        Capabilities = CppGpuCapabilityRead.Read(in current);
        SupportsPipelineDiagnostics = current.diagnostics_available != 0;
        DiagnosticConfiguration = ReadDiagnosticConfiguration(diagnostics, validationMode, info.validation_armed != 0);
        PipelineEvidence = VulkanPipelineDiagnostics.Production.WithConfiguration(DiagnosticConfiguration);
        SupportsExplicitResolve = CppGpuCapabilityRead.Has(in current,
            khaoz_gpu_device_feature.KHAOZ_GPU_FEATURE_EXPLICIT_RESOLVE);
        var factory = new CppGpuFactory(this);
        Factory = factory;
        PointSampler = factory.CreateSampler(VulkanSharedSamplers.Point, ownsSampler: false);
        LinearSampler = factory.CreateSampler(VulkanSharedSamplers.Linear, ownsSampler: false);
        _softwareAdapter = info.software_adapter != 0;
        if (frameFixture)
        {
            var presentation = ReadPresentation();
            if (presentation.framebuffer != 0)
                SwapchainFramebuffer = new CppGpuPresentationFramebuffer(this, in presentation);
            _syncToVerticalBlank = (presentation.flags &
                (uint)khaoz_gpu_presentation_flag.KHAOZ_GPU_PRESENTATION_VSYNC) != 0;
        }
    }

    internal bool SupportsExplicitResolve { get; }
    internal bool SupportsPipelineDiagnostics { get; }
    internal CppPipelineCache? PipelineCache { get; }

    internal object Lifetime { get; } = new();
    internal ulong Handle
    {
        get
        {
            ulong handle = Volatile.Read(ref _handle);
            return handle != 0 ? handle : throw new ObjectDisposedException(nameof(CppGpuDevice));
        }
    }
    internal bool IsDisposed => Volatile.Read(ref _handle) == 0;
    internal bool IsDisposing { get; private set; }
    public GpuBackendKind Backend => GpuBackendKind.VulkanNative;
    public GpuCapabilities Capabilities { get; }
    public GpuDeviceDiagnostics Diagnostics
    {
        get
        {
            lock (Lifetime)
            {
                return new GpuDeviceDiagnostics(_softwareAdapter, ReadLossReason());
            }
        }
    }
    public IGpuResourceFactory Factory { get; }
    public IGpuFramebuffer? SwapchainFramebuffer { get; }
    public IGpuSampler PointSampler { get; }
    public IGpuSampler LinearSampler { get; }

    internal (bool Armed, uint Errors) ValidationState
    {
        get
        {
            lock (Lifetime)
            {
                if (IsDisposed || IsDisposing) return (_validation is not null, (uint)(_validation?.ErrorCount ?? 0));
                var info = Describe().legacy;
                return (info.validation_armed != 0, info.validation_errors);
            }
        }
    }

    khaoz_gpu_device_info_v3 Describe()
    {
        var info = new khaoz_gpu_device_info_v3
        {
            size = (uint)sizeof(khaoz_gpu_device_info_v3),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
        };
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_device_describe_v3(Handle, &info, &refusal), in refusal, nameof(Describe));
        return info;
    }

    public void Dispose()
    {
        ulong handle;
        lock (Lifetime)
        {
            if (IsDisposed)
            {
                _failedClose = null;
                return;
            }
            if (IsDisposing)
                throw new VulkanResultException(VulkanResultRefusal.CandidateDeviceFaulted, "The Vulkan device is already closing.")
                { Call = nameof(Dispose), CloseRefusal = GpuCloseRefusal.DeviceBusy, WindowKind = _windowKind };
            _failedClose = null;
            handle = _handle;
            IsDisposing = true;
            Monitor.PulseAll(Lifetime);
        }

        try
        {
            PipelineCache?.Persist(handle, windowed: SwapchainFramebuffer is not null);
            khaoz_gpu_refusal refusal;
            CheckDestroy(khaoz_gpu_device_destroy(handle, &refusal), in refusal, _windowKind, out _failedClose);
            lock (Lifetime)
            {
                Volatile.Write(ref _handle, 0);
                _deferredChildReleases?.Clear();
            }
            _validation?.Dispose();
        }
        finally
        {
            lock (Lifetime) IsDisposing = false;
        }
    }

    internal void ReleaseChild(ulong child)
    {
        if (IsDisposed) return;
        if (IsDisposing)
        {
            (_deferredChildReleases ??= new Queue<ulong>()).Enqueue(child);
            return;
        }

        DestroyChild(child);
    }

    void DestroyChild(ulong child)
    {
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_resource_destroy(Handle, child, &refusal), in refusal, nameof(Dispose));
    }

    void ReleaseDeferredChildren()
    {
        lock (Lifetime)
        {
            if (IsDisposed || IsDisposing || _deferredChildReleases is not { } releases) return;
            while (releases.TryPeek(out ulong child))
            {
                DestroyChild(child);
                releases.Dequeue();
            }
        }
    }

    void IGpuCloseDrain.DrainForClose() => DrainForClose(ulong.MaxValue);

    internal void DrainForClose(ulong timeoutNanoseconds)
    {
        const string operation = nameof(IGpuCloseDrain.DrainForClose);
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_device_drain_for_close(Handle, timeoutNanoseconds, &refusal), in refusal, operation);
        _validation?.ThrowIfLatched(operation);
    }

    public void WaitForIdle()
    {
        if (!TryWaitForIdle(ulong.MaxValue))
            throw new VulkanResultException(VulkanResultRefusal.CompletionWaitInconclusive, "GPU completion was inconclusive.")
            { Call = nameof(WaitForIdle), ResultToken = "Timeout" };
    }

    internal bool TryWaitForIdle(ulong timeoutNanoseconds)
    {
        if (IsDisposed) return true;
        if (timeoutNanoseconds == ulong.MaxValue) ReleaseDeferredChildren();
        uint completed;
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_device_wait(Handle, timeoutNanoseconds, &completed, &refusal), in refusal, nameof(WaitForIdle));
        _validation?.ThrowIfLatched(nameof(WaitForIdle));
        return completed != 0;
    }

    public void Submit(IGpuCommandList cl)
    {
        var commands = CppGpuResource.Require<CppGpuCommands>(cl, nameof(cl), nameof(Submit));
        Submit(commands, [], null);
    }

    public void Submit(IGpuCommandList cl, IGpuFence fence)
    {
        var commands = CppGpuResource.Require<CppGpuCommands>(cl, nameof(cl), nameof(Submit));
        var completion = CppGpuResource.Require<CppGpuFence>(fence, nameof(fence), nameof(Submit));
        Submit(commands, [completion.Handle], nameof(fence));
    }

    public void Submit(IGpuCommandList cl, ReadOnlySpan<IGpuFence> completions)
    {
        GpuCompletionFences.Validate(completions);
        var commands = CppGpuResource.Require<CppGpuCommands>(cl, nameof(cl), nameof(Submit));
        Span<ulong> ids = completions.Length <= 16 ? stackalloc ulong[completions.Length] : new ulong[completions.Length];
        for (int i = 0; i < completions.Length; i++)
            ids[i] = CppGpuResource.Require<CppGpuFence>(completions[i], nameof(completions), nameof(Submit)).Handle;
        Submit(commands, ids, nameof(completions));
    }

    void Submit(CppGpuCommands commands, ReadOnlySpan<ulong> fences, string? completionParameter)
    {
        ulong commandHandle = commands.Handle;
        khaoz_gpu_refusal refusal;
        fixed (ulong* fenceIds = fences)
        {
            int status = khaoz_gpu_submit(Handle, commandHandle, fenceIds, (uint)fences.Length, &refusal);
            string? parameter = ((khaoz_gpu_kind)refusal.actual_kind, refusal.subject) switch
            {
                (khaoz_gpu_kind.KHAOZ_GPU_KIND_COMMANDS, var subject) when subject == commandHandle => "cl",
                (khaoz_gpu_kind.KHAOZ_GPU_KIND_FENCE, var subject) when fences.Contains(subject) => completionParameter,
                _ => null,
            };
            Check(status, in refusal, nameof(Submit), parameter);
        }
        _validation?.ThrowIfLatched(nameof(Submit));
    }

    public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, ReadOnlySpan<T> data) where T : unmanaged
    {
        var target = CppGpuResource.Require<CppGpuBuffer>(b, nameof(b), nameof(UpdateBuffer));
        var bytes = MemoryMarshal.AsBytes(data);
        target.RequireWindow(offsetBytes, (uint)bytes.Length, nameof(data), "destination");
        khaoz_gpu_refusal refusal;
        fixed (byte* source = bytes)
            Check(khaoz_gpu_buffer_update(Handle, target.Handle, offsetBytes, source, (uint)bytes.Length, &refusal),
                in refusal, nameof(UpdateBuffer), nameof(b));
    }

    public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, T[] data) where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(data);
        UpdateBuffer<T>(b, offsetBytes, data.AsSpan());
    }

    public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, in T data) where T : unmanaged
        => UpdateBuffer(b, offsetBytes, MemoryMarshal.CreateReadOnlySpan(in data, 1));

    public MappedData Map(IGpuBuffer staging, GpuMapMode mode)
    {
        var buffer = CppGpuResource.Require<CppGpuBuffer>(staging, nameof(staging), nameof(Map));
        void* mapped;
        khaoz_gpu_refusal refusal;
        CheckMap(khaoz_gpu_buffer_map(Handle, buffer.Handle, (uint)mode, &mapped, &refusal),
            in refusal, nameof(Map), nameof(staging));
        return new((nint)mapped, buffer.SizeInBytes, buffer.SizeInBytes);
    }

    public void Unmap(IGpuBuffer staging)
    {
        var buffer = CppGpuResource.Require<CppGpuBuffer>(staging, nameof(staging), nameof(Unmap));
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_buffer_unmap(Handle, buffer.Handle, &refusal), in refusal, nameof(Unmap), nameof(staging));
    }

    public bool TryReadBuffer(IGpuBuffer staging, IGpuFence completion, uint offsetBytes, Span<byte> destination)
    {
        var buffer = CppGpuResource.Require<CppGpuBuffer>(staging, nameof(staging), nameof(TryReadBuffer));
        var fence = CppGpuResource.Require<CppGpuFence>(completion, nameof(completion), nameof(TryReadBuffer));
        GpuReadWindow.Require(buffer.SizeInBytes, offsetBytes, destination.Length);
        uint completed;
        khaoz_gpu_refusal refusal;
        ulong completionHandle = fence.Handle;
        fixed (byte* target = destination)
        {
            int status = khaoz_gpu_buffer_try_read(Handle, buffer.Handle, completionHandle, offsetBytes, target,
                (uint)destination.Length, &completed, &refusal);
            string parameter = refusal.subject == completionHandle
                && refusal.actual_kind == (uint)khaoz_gpu_kind.KHAOZ_GPU_KIND_FENCE ? nameof(completion) : nameof(staging);
            CheckMap(status, in refusal, nameof(TryReadBuffer), parameter);
        }
        return completed != 0;
    }

    public void Present()
    {
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_device_frame_boundary(Handle, &refusal), in refusal, nameof(Present));
        if (refusal.reason == (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_WINDOW_SURFACE_LOST)
            SurfaceLog.Error(VulkanSurfaceLoss.Message(Marshal.PtrToStringUTF8((nint)refusal.driver_call)!));
        if (SwapchainFramebuffer is not null)
            _validation?.ThrowIfLatched(nameof(Present));
    }
}
