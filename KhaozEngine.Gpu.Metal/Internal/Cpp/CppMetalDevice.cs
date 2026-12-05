using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalCall;
using static KhaozEngine.Gpu.Metal.MetalCandidateOperationRefusal;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_device_feature;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe partial class CppMetalDevice : IGpuDevice, IGpuFencedReadback
{
    readonly object _lifetime = new();
    ulong _handle;
    bool _fencePollTerminal;
    GpuDeviceDiagnostics _diagnostics;

    internal CppMetalDevice(ulong handle)
    {
        _handle = handle;
        Identity = handle;
        Check(Describe(out var info, out var refusal), in refusal, nameof(khaoz_gpu_device_describe_v3));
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

    internal ulong Identity { get; }
    internal ulong HandleOrZero => Volatile.Read(ref _handle);
    internal bool FencePollTerminal => Volatile.Read(ref _fencePollTerminal);

    internal ulong RequireHandle()
    {
        ulong handle = HandleOrZero;
        ObjectDisposedException.ThrowIf(handle == 0, this);
        return handle;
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
                if (_handle != 0) CaptureDiagnostics();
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
    public void UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height)
        => throw Unsupported(TextureTransferNotImplemented);
    public void UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height,
        uint mipLevel, uint arrayLayer) => throw Unsupported(TextureTransferNotImplemented);
    public MappedData Map(IGpuTexture staging, GpuMapMode mode) => throw Unsupported(TextureTransferNotImplemented);
    public void Unmap(IGpuTexture staging) => throw Unsupported(TextureTransferNotImplemented);
    public void ResizeSwapchain(uint w, uint h) => throw Unsupported(PresentationNotImplemented);
    public void Present() => throw Unsupported(PresentationNotImplemented);

    internal MetalCandidateOperationUnsupportedException Unsupported(MetalCandidateOperationRefusal reason,
        [CallerMemberName] string command = "")
    {
        RequireLive();
        return new(reason, command);
    }

    internal void RequireLive() => _ = RequireHandle();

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
                Check(khaoz_gpu_resource_destroy(_handle, pool, &refusal), in refusal, command);
            else if (NativeGpuTimestampRefusal.Translate(in refusal, Backend, command,
                         NativeGpuApi.Message(command), nameof(capacity)) is { } translated)
                throw translated;
            else if (!NativeGpuApi.IsUnsupported(status, in refusal))
                Check(status, in refusal, command);

            throw NativeGpuTimestampRefusal.Unsupported(Backend, command, "The Metal candidate has no managed timestamp pool.");
        }
    }

    public void Dispose() => Dispose(null);

    internal void Dispose(Action? beforeDestroy)
    {
        lock (_lifetime)
        {
            ulong handle = Interlocked.Exchange(ref _handle, 0);
            if (handle == 0) return;
            try
            {
                beforeDestroy?.Invoke();
                khaoz_gpu_refusal refusal;
                int status = khaoz_gpu_device_destroy(handle, &refusal);
                bool lost = IsLost(in refusal);
                if (!lost) Check(status, in refusal, nameof(Dispose));
                Volatile.Write(ref _fencePollTerminal, true);
                if (lost) _diagnostics = new(_diagnostics.SoftwareAdapter, LossDescription(in refusal));
            }
            catch
            {
                if (!FencePollTerminal) Volatile.Write(ref _handle, handle);
                throw;
            }
        }
    }

    int Describe(out khaoz_gpu_device_info_v3 info, out khaoz_gpu_refusal refusal)
    {
        info = new()
        {
            size = (uint)sizeof(khaoz_gpu_device_info_v3),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
        };
        fixed (khaoz_gpu_device_info_v3* description = &info)
        fixed (khaoz_gpu_refusal* error = &refusal)
            return khaoz_gpu_device_describe_v3(_handle, description, error);
    }

    void CaptureDiagnostics()
    {
        if (Describe(out var info, out _) != 0) return;
        if (info.legacy.device_lost == 0) return;

        khaoz_gpu_refusal refusal;
        uint completed;
        khaoz_gpu_device_wait(_handle, 0, &completed, &refusal);
        _diagnostics = new(_diagnostics.SoftwareAdapter, IsLost(in refusal) ? LossDescription(in refusal)
            : "Metal command buffer failed");
    }

    static string LossDescription(in khaoz_gpu_refusal refusal)
        => $"Metal command buffer failed with error {refusal.driver_result}";

    static GpuDeviceDiagnostics ReadDiagnostics(in khaoz_gpu_device_info info)
        => new(info.software_adapter != 0, info.device_lost != 0 ? "Metal device lost" : null);

}
