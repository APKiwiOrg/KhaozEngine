using System;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_diagnostic_feature;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe class CppMetalProvider(bool observeIdentity = false)
    : IGpuBackendProvider, IGpuHeadlessDiagnosticProvider, IGpuWindowHostPreparation
{
    internal static readonly ILogger DeviceLog = Log.For<CppMetalDevice>();

    public bool IsSupported()
    {
        try
        {
            using var device = OpenHeadless(probing: true).Device;
            return true;
        }
        catch (Exception error)
        {
            DeviceLog.Info(UnavailableDescription((error.InnerException ?? error).Message));
            return false;
        }
    }

    /// <summary>Opens a borrowed Cocoa NSWindow on AppKit main, where the caller also resizes and disposes the graphics context while keeping the window and content view alive through any close retry. On definitive close, the native Metal backend keeps a borrowed layer installed and detaches a layer it created.</summary>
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
        return Open(MetalDeviceObservation.IsActive, frozen);
    }

    public GpuProviderDevice CreateHeadless() => OpenHeadless(probing: false, captureIdentity: observeIdentity);

    static GpuProviderDevice OpenHeadless(bool probing, bool captureIdentity = false)
        => Open(!probing && MetalDeviceObservation.IsActive, captureIdentity: captureIdentity, probing: probing);

    static GpuProviderDevice Open(bool observe, MetalHeadlessDiagnosticSettings? frozen = null,
        bool captureIdentity = false, bool probing = false)
    {
        if (!OperatingSystem.IsMacOS()) throw PlatformRefusalForTests("headless");
        CppMetalCreationRefusal.RequireNativeLibrary(nameof(CreateHeadless));
        int framesInFlight = MetalFramesInFlight.Default;
        if (frozen is not null)
        {
            CppMetalDeviceRequest.WarnIfSet(frozen.Device, DeviceLog);
            framesInFlight = frozen.FramesInFlight;
        }
        else if (!probing)
        {
            framesInFlight = CppMetalStartup.ReportRequest(DeviceLog, presenting: false);
            captureIdentity |= CppMetalStartup.ReadsDeviceClass;
        }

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
        if (status != 0)
            throw CppMetalCreationRefusal.Project(status, in refusal, NativeGpuApi.Message(nameof(CreateHeadless)), nameof(CreateHeadless));

        try
        {
            var configuration = frozen?.EffectiveConfiguration(
                identity.RegistryId ?? throw new InvalidOperationException("The Metal provider did not report its registry ID."),
                identity.DeviceClass?.Contains("Debug", StringComparison.Ordinal) == true, stageCache: "device-memory");
            var device = new CppMetalDevice(handle, configuration) { ObservedIdentity = identity };
            if (!probing) CppMetalStartup.ReportOpened(DeviceLog, framesInFlight, frozen is null ? identity.DeviceClass : null);
            if (observe) MetalDeviceObservation.ReportCreated(device, identity, DeviceLog);
            return new(device, null, null);
        }
        catch
        {
            khaoz_gpu_device_destroy(handle, &refusal);
            throw;
        }
    }

    internal static string UnavailableDescription(string missing)
        => $"The native Metal backend is not available on this machine: {missing.TrimEnd('.')}.";

    internal static MetalBackendCreationPlatformException PlatformRefusalForTests(string path)
        => new(MetalBackendCreationRefusal.OperatingSystemUnsupported, $"The native Metal backend cannot create a {path} device on this operating system, which has "
            + "no Metal. Registration is safe everywhere and reports the backend as unsupported off macOS, "
            + "so read GpuBackendSelector.IsBackendSupported (or KhaozEngineMetal.IsPlatformSupported) "
            + "before naming this backend.")
        {
            CreationPath = path,
            RequiredOperatingSystem = "macOS",
        };

    static uint FrozenDiagnosticFeatures(MetalHeadlessDiagnosticSettings? settings)
    {
        if (settings is null) return 0;
        var features = KHAOZ_GPU_DIAGNOSTIC_METAL_EXPLICIT_SETTINGS;
        if (settings.Diagnostics.CompilerMetadata) features |= KHAOZ_GPU_DIAGNOSTIC_COMPILER_METADATA;
        if (settings.Diagnostics.RuntimeInvocations) features |= KHAOZ_GPU_DIAGNOSTIC_RUNTIME_INVOCATIONS;
        return (uint)features;
    }
}
