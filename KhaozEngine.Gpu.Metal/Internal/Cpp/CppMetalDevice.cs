using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.MetalCandidateOperationRefusal;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_device_feature;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe class CppMetalDevice : IGpuDevice
{
    readonly object _lifetime = new();
    readonly bool _observe;
    ulong _handle;
    GpuDeviceDiagnostics _diagnostics;

    internal CppMetalDevice(ulong handle, bool observe)
    {
        _handle = handle;
        _observe = observe;
        Check(Describe(out var info), nameof(khaoz_gpu_device_describe_v3));
        uint features = info.features;
        bool Has(khaoz_gpu_device_feature feature) => (features & (uint)feature) != 0;
        var facts = info.legacy;
        ReportedSampleMask = info.sample_count_mask;
        ReportedColorAttachments = facts.max_color_attachments;
        Capabilities = GpuCapabilities.FromSupportedMsaaSampleCounts(
            clipSpaceYInverted: false, depthRangeZeroToOne: true,
            supportedMsaaSampleCounts: (GpuSampleCounts)info.sample_count_mask,
            deviceName: Marshal.PtrToStringUTF8((nint)(&facts.adapter_name.e0)) ?? string.Empty,
            samplerAnisotropy: facts.sampler_anisotropy != 0, samplerLodBias: facts.sampler_lod_bias != 0,
            supportsShadowMaps: Has(KHAOZ_GPU_FEATURE_SHADOW_MAPS), supportsCompute: Has(KHAOZ_GPU_FEATURE_COMPUTE),
            supportsCompletionFences: Has(KHAOZ_GPU_FEATURE_COMPLETION_FENCES)) with
        {
            SupportsTimestamps = Has(KHAOZ_GPU_FEATURE_TIMESTAMPS),
            SupportsShaderFloatControls = facts.shader_float_controls != 0,
            MaxFragmentStorageBuffers = (int)info.max_fragment_storage_buffers,
            MaxStorageBufferRangeBytes = info.max_storage_buffer_range_bytes,
            MaxColorAttachments = (int)facts.max_color_attachments,
            ReportsNoColorAttachments = facts.max_color_attachments == 0,
            ReportsNoAttachmentSampleCounts = info.sample_count_mask == 0,
            MaxRenderTexture2DDimension = facts.max_render_texture_dimension,
            AttachmentUsages = ImmutableDictionary<GpuPixelFormat, IReadOnlyList<GpuTextureUsage>>.Empty,
        };
        _diagnostics = ReadDiagnostics(in facts);
        Factory = new CppMetalFactory(this);
    }

    internal uint ReportedSampleMask { get; }
    internal uint ReportedColorAttachments { get; }

    public GpuBackendKind Backend => GpuBackendKind.MetalNative;
    public GpuCapabilities Capabilities { get; }
    public GpuDeviceDiagnostics Diagnostics
    {
        get
        {
            lock (_lifetime)
            {
                if (_observe && _handle != 0) CaptureDiagnostics();
                return _diagnostics;
            }
        }
    }
    public IGpuResourceFactory Factory { get; }
    public IGpuFramebuffer? SwapchainFramebuffer => null;
    public bool SyncToVerticalBlank
    {
        get => false;
        set => throw Unsupported(PresentationNotImplemented);
    }

    public IGpuSampler PointSampler => throw Unsupported(GraphicsResourcesNotImplemented);
    public IGpuSampler LinearSampler => throw Unsupported(GraphicsResourcesNotImplemented);
    public void WaitForIdle()
    {
        lock (_lifetime)
        {
            ObjectDisposedException.ThrowIf(_handle == 0, this);
            khaoz_gpu_refusal refusal;
            uint completed;
            int status = khaoz_gpu_device_wait(_handle, ulong.MaxValue, &completed, &refusal);
            if (NativeGpuApi.IsUnsupported(status, in refusal))
                throw new MetalCandidateOperationUnsupportedException(RecordingNotImplemented, nameof(WaitForIdle));
            Check(status, nameof(WaitForIdle));
        }
    }
    public void Submit(IGpuCommandList cl) => throw Unsupported(RecordingNotImplemented);
    public void Submit(IGpuCommandList cl, IGpuFence fence) => throw Unsupported(RecordingNotImplemented);
    public void Submit(IGpuCommandList cl, ReadOnlySpan<IGpuFence> completions) => throw Unsupported(RecordingNotImplemented);
    public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, ReadOnlySpan<T> data) where T : unmanaged
        => throw Unsupported(BufferTransferNotImplemented);
    public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, T[] data) where T : unmanaged
        => throw Unsupported(BufferTransferNotImplemented);
    public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, in T data) where T : unmanaged
        => throw Unsupported(BufferTransferNotImplemented);
    public void UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height)
        => throw Unsupported(TextureTransferNotImplemented);
    public void UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height,
        uint mipLevel, uint arrayLayer) => throw Unsupported(TextureTransferNotImplemented);
    public MappedData Map(IGpuTexture staging, GpuMapMode mode) => throw Unsupported(TextureTransferNotImplemented);
    public void Unmap(IGpuTexture staging) => throw Unsupported(TextureTransferNotImplemented);
    public MappedData Map(IGpuBuffer staging, GpuMapMode mode) => throw Unsupported(BufferTransferNotImplemented);
    public void Unmap(IGpuBuffer staging) => throw Unsupported(BufferTransferNotImplemented);
    public bool TryReadBuffer(IGpuBuffer staging, IGpuFence completion, uint offsetBytes, Span<byte> destination)
        => throw Unsupported(BufferTransferNotImplemented);
    public void ResizeSwapchain(uint w, uint h) => throw Unsupported(PresentationNotImplemented);
    public void Present() => throw Unsupported(RecordingNotImplemented);

    internal MetalCandidateOperationUnsupportedException Unsupported(MetalCandidateOperationRefusal reason,
        [CallerMemberName] string command = "")
    {
        RequireLive();
        return new(reason, command);
    }

    internal void RequireLive()
    {
        lock (_lifetime) ObjectDisposedException.ThrowIf(_handle == 0, this);
    }

    internal IGpuTimestampPool CreateTimestampPool(uint capacity)
    {
        const string command = nameof(CreateTimestampPool);
        lock (_lifetime)
        {
            ObjectDisposedException.ThrowIf(_handle == 0, this);
            var request = new khaoz_gpu_timestamp_pool_desc
            {
                size = (uint)sizeof(khaoz_gpu_timestamp_pool_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                capacity = capacity,
            };
            khaoz_gpu_refusal refusal;
            ulong pool;
            int status = khaoz_gpu_timestamp_pool_create(_handle, &request, &pool, &refusal);
            if (status == 0)
                Check(khaoz_gpu_resource_destroy(_handle, pool, &refusal), command);
            else if (NativeGpuTimestampRefusal.Translate(in refusal, Backend, command,
                         NativeGpuApi.Message(command), nameof(capacity)) is { } translated)
                throw translated;
            else if (!NativeGpuApi.IsUnsupported(status, in refusal))
                Check(status, command);

            throw NativeGpuTimestampRefusal.Unsupported(Backend, command, "The Metal candidate has no managed timestamp pool.");
        }
    }

    public void Dispose()
    {
        lock (_lifetime)
        {
            if (_handle == 0) return;
            if (_observe) CaptureDiagnostics();
            khaoz_gpu_refusal refusal;
            Check(khaoz_gpu_device_destroy(_handle, &refusal), nameof(Dispose));
            _handle = 0;
        }
    }

    int Describe(out khaoz_gpu_device_info_v3 info)
    {
        info = new()
        {
            size = (uint)sizeof(khaoz_gpu_device_info_v3),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
        };
        khaoz_gpu_refusal refusal;
        fixed (khaoz_gpu_device_info_v3* description = &info)
            return khaoz_gpu_device_describe_v3(_handle, description, &refusal);
    }

    void CaptureDiagnostics()
    {
        _diagnostics = Describe(out var info) == 0
            ? ReadDiagnostics(in info.legacy)
            : new(_diagnostics.SoftwareAdapter, "Metal device diagnostics unavailable");
    }

    static GpuDeviceDiagnostics ReadDiagnostics(in khaoz_gpu_device_info info)
        => new(info.software_adapter != 0, info.device_lost != 0 ? "Metal device lost" : null);

    static void Check(int status, string operation)
    {
        if (status != 0) throw new InvalidOperationException(NativeGpuApi.Message(operation));
    }
}
