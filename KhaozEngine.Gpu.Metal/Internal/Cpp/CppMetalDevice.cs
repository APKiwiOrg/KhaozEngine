using System;
using System.Runtime.InteropServices;
using System.Threading;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_device_feature;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal unsafe partial class CppMetalDevice : IGpuDevice, IGpuFencedReadback, IGpuDeviceDiagnosticConfiguration,
    IGpuWindowHostClose, IGpuCloseDrain, IGpuDeviceCloseState, INativeGpuToken
{
    ulong INativeGpuToken.NativeToken => HandleOrZero;
    GpuDeviceCloseState? IGpuDeviceCloseState.FailedClose => _failedClose;

    readonly object _lifetime = new();
    ulong _handle;
    bool _fencePollTerminal;
    GpuDeviceCloseState? _failedClose;
    volatile bool _syncToVerticalBlank;
    readonly bool _softwareAdapter;

    internal CppMetalDevice(ulong handle, GpuEffectiveDiagnosticConfiguration? configuration = null)
    {
        _handle = handle;
        Identity = handle;
        FrozenDiagnosticConfiguration = configuration;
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
        };
        _softwareAdapter = facts.software_adapter != 0;
        Factory = new CppMetalFactory(this);
    }

    internal ulong Identity { get; }
    internal MetalDeviceIdentity ObservedIdentity { get; init; }
    internal GpuEffectiveDiagnosticConfiguration? FrozenDiagnosticConfiguration { get; }
    public GpuEffectiveDiagnosticConfiguration DiagnosticConfiguration => FrozenDiagnosticConfiguration
        ?? throw new InvalidOperationException("This device did not use explicit frozen diagnostic settings.");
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
                if (!_loss.IsLost) ReadLoss();
                return new(_softwareAdapter, _loss.HeaderValue);
            }
        }
    }
    public IGpuResourceFactory Factory { get; }
    internal void RequireLive() => _ = RequireHandle();

    public void Dispose() => Dispose(null);

    internal void Dispose(Action? beforeDestroy)
    {
        if (_presentation is not null)
        {
            DisposePresentation(beforeDestroy);
            return;
        }
        lock (_lifetime)
            Destroy(beforeDestroy);
    }

    void Destroy(Action? beforeDestroy)
    {
        _failedClose = null;
        if (HandleOrZero is not 0 and var open) _closedCounters = ReadCounters(open);
        if (!_loss.IsLost) ReadLoss();
        ulong handle = Interlocked.Exchange(ref _handle, 0);
        if (handle == 0) return;
        try
        {
            beforeDestroy?.Invoke();
            khaoz_gpu_refusal refusal;
            int status = khaoz_gpu_device_destroy(handle, &refusal);
            NoteLoss(in refusal);
            CppMetalCall.CheckDestroy(status, in refusal, windowed: _presentation is not null, out _failedClose);
            Volatile.Write(ref _fencePollTerminal, true);
        }
        catch
        {
            if (!FencePollTerminal) Volatile.Write(ref _handle, handle);
            throw;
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
}
