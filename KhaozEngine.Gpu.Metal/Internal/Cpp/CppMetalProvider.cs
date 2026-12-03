using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using KhaozEngine.Diagnostics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe class CppMetalProvider : IGpuBackendProvider, IGpuHeadlessDiagnosticProvider
{
    static readonly ILogger DeviceLog = Log.Get("MetalCandidateDevice");

    public bool IsSupported()
    {
        try
        {
            using var device = OpenHeadless(observe: false).Device;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public GpuProviderDevice CreateForWindow(in GpuWindowedDeviceRequest request)
        => throw new MetalBackendCreationUnsupportedException(MetalBackendCreationRefusal.CandidateHeadlessOnly,
            "The Metal candidate can create headless devices.") { Backend = GpuBackendKind.MetalNative, WindowKind = request.Window.Kind };

    public IGpuHeadlessDiagnosticSettings ResolveHeadlessSettings(GpuPipelineDiagnosticRequest request)
        => throw new MetalCandidateOperationUnsupportedException(
            MetalCandidateOperationRefusal.DiagnosticsNotImplemented, nameof(ResolveHeadlessSettings));

    public GpuProviderDevice CreateHeadless(IGpuHeadlessDiagnosticSettings settings)
    {
        if (settings is not MetalHeadlessDiagnosticSettings)
            throw new GpuBackendCreationArgumentException(GpuBackendCreationRefusal.ForeignDiagnosticSettings,
                "Settings are not owned by the Metal backend.", nameof(settings))
            {
                ActualType = settings?.GetType(),
                ExpectedBackend = GpuBackendKind.MetalNative,
            };
        throw new MetalCandidateOperationUnsupportedException(
            MetalCandidateOperationRefusal.DiagnosticsNotImplemented, nameof(CreateHeadless));
    }

    public GpuProviderDevice CreateHeadless() => OpenHeadless(observe: true);

    static GpuProviderDevice OpenHeadless(bool observe)
        => Open(MetalDeviceSelection.FromEnvironment(), MetalFramesInFlight.FromEnvironment(out _),
            observe && MetalDeviceObservation.IsActive);

    static GpuProviderDevice Open(MetalDeviceRequest selection, int framesInFlight, bool observe)
    {
        if (!OperatingSystem.IsMacOS()) throw MetalBackendProvider.PlatformRefusalForTests("headless");
        if (selection.Kind != MetalDeviceRequestKind.Default)
            throw new MetalBackendCreationUnsupportedException(MetalBackendCreationRefusal.CandidateDefaultAdapterOnly,
                "The Metal candidate selects the system default device.")
            {
                Backend = GpuBackendKind.MetalNative,
                AdapterSelection = selection.RawValue,
            };
        NativeGpuApi.Require();

        var request = new khaoz_gpu_device_diagnostic_desc
        {
            size = (uint)sizeof(khaoz_gpu_device_diagnostic_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            legacy = new khaoz_gpu_device_desc
            {
                size = (uint)sizeof(khaoz_gpu_device_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            },
            backend = (uint)khaoz_gpu_backend.KHAOZ_GPU_BACKEND_METAL,
            frames_in_flight = checked((uint)framesInFlight),
        };
        ulong handle = 0;
        khaoz_gpu_refusal refusal;
        int status = CppMetalIdentity.Open(in request, &handle, &refusal, observe, out var identity);
        if (status != 0) throw CreationRefusal(in refusal);

        try
        {
            var device = new CppMetalDevice(handle, observe);
            if (observe) MetalDeviceObservation.ReportCreated(device, identity, DeviceLog);
            return new(device, null, null);
        }
        catch
        {
            khaoz_gpu_device_destroy(handle, &refusal);
            throw;
        }
    }

    [SupportedOSPlatform("macos")]
    static Exception CreationRefusal(in khaoz_gpu_refusal refusal)
    {
        string message = NativeGpuApi.Message(nameof(CreateHeadless));
        return (khaoz_gpu_reason)refusal.reason switch
        {
            KHAOZ_GPU_REASON_BACKEND_UNAVAILABLE => new MetalBackendCreationUnsupportedException(
                MetalBackendCreationRefusal.CandidateUnavailable, message) { Backend = GpuBackendKind.MetalNative },
            KHAOZ_GPU_REASON_NO_DEVICES => new MetalBackendCreationStateException(
                MetalBackendCreationRefusal.EligibleDeviceMissing, message) { Detail = message },
            KHAOZ_GPU_REASON_DRIVER => new MetalBackendCreationStateException(
                MetalBackendCreationRefusal.CommandQueueUnavailable, message)
                {
                    DeviceName = MetalSupportProbe.ReadFacts().DeviceName,
                    Detail = Marshal.PtrToStringUTF8((nint)refusal.driver_call),
                },
            _ => new InvalidOperationException(message),
        };
    }
}
