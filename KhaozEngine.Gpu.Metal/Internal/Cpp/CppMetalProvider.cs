using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_diagnostic_feature;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe class CppMetalProvider(bool observeIdentity = false)
    : IGpuBackendProvider, IGpuHeadlessDiagnosticProvider, IGpuWindowHostPreparation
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

    /// <summary>Opens a borrowed Cocoa NSWindow on AppKit main, where the caller also resizes and disposes the graphics context while keeping the window and content view alive through any close retry. On definitive close, the C++ Metal candidate keeps a borrowed layer installed and detaches a layer it created.</summary>
    public GpuProviderDevice CreateForWindow(in GpuWindowedDeviceRequest request)
        => CppMetalWindowedDevice.Open(CppMetalWindowedDevice.Prepare(new(request)), observeIdentity);

    GpuWindowHostRequest IGpuWindowHostPreparation.PrepareWindow(in GpuWindowHostRequest request)
        => CppMetalWindowedDevice.Prepare(in request);

    GpuProviderDevice IGpuWindowHostPreparation.CreateForPreparedWindow(in GpuWindowHostRequest request)
        => CppMetalWindowedDevice.Open(in request, observeIdentity);

    public IGpuHeadlessDiagnosticSettings ResolveHeadlessSettings(GpuPipelineDiagnosticRequest request)
        => MetalHeadlessDiagnosticSettings.Resolve(request, Environment.GetEnvironmentVariable, MetalValidationReader.Current());

    public GpuProviderDevice CreateHeadless(IGpuHeadlessDiagnosticSettings settings)
    {
        if (settings is not MetalHeadlessDiagnosticSettings frozen)
            throw new GpuBackendCreationArgumentException(GpuBackendCreationRefusal.ForeignDiagnosticSettings,
                "Settings are not owned by the Metal backend.", nameof(settings))
            {
                ActualType = settings?.GetType(),
                ExpectedBackend = GpuBackendKind.MetalNative,
            };
        return Open(frozen.Device, frozen.FramesInFlight, MetalDeviceObservation.IsActive, frozen);
    }

    public GpuProviderDevice CreateHeadless() => OpenHeadless(observe: true, captureIdentity: observeIdentity);

    static GpuProviderDevice OpenHeadless(bool observe, bool captureIdentity = false)
        => Open(MetalDeviceSelection.FromEnvironment(), MetalFramesInFlight.FromEnvironment(out _),
            observe && MetalDeviceObservation.IsActive, captureIdentity: captureIdentity);

    static GpuProviderDevice Open(MetalDeviceRequest selection, int framesInFlight, bool observe,
        MetalHeadlessDiagnosticSettings? frozen = null, bool captureIdentity = false)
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
            diagnostic_features = FrozenDiagnosticFeatures(frozen),
        };
        ulong handle = 0;
        khaoz_gpu_refusal refusal;
        int status = CppMetalIdentity.Open(in request, &handle, &refusal, observe || captureIdentity || frozen is not null,
            out var identity);
        if (status != 0) throw CreationRefusal(in refusal);

        try
        {
            var configuration = frozen?.EffectiveConfiguration(
                identity.RegistryId ?? throw new InvalidOperationException("The Metal provider did not report its registry ID."),
                identity.DeviceClass?.Contains("Debug", StringComparison.Ordinal) == true, stageCache: "device-memory");
            var device = new CppMetalDevice(handle, configuration) { ObservedIdentity = identity };
            if (observe) MetalDeviceObservation.ReportCreated(device, identity, DeviceLog);
            return new(device, null, null);
        }
        catch
        {
            khaoz_gpu_device_destroy(handle, &refusal);
            throw;
        }
    }

    static uint FrozenDiagnosticFeatures(MetalHeadlessDiagnosticSettings? settings)
    {
        if (settings is null) return 0;
        var features = KHAOZ_GPU_DIAGNOSTIC_METAL_EXPLICIT_SETTINGS;
        if (settings.Diagnostics.CompilerMetadata) features |= KHAOZ_GPU_DIAGNOSTIC_COMPILER_METADATA;
        if (settings.Diagnostics.RuntimeInvocations) features |= KHAOZ_GPU_DIAGNOSTIC_RUNTIME_INVOCATIONS;
        return (uint)features;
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
