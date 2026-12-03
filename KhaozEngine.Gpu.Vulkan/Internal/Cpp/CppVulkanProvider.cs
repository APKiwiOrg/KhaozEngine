using System;
using System.IO;
using System.Runtime.InteropServices;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_gpu_loader_entry_point;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe class CppVulkanProvider : IGpuBackendProvider, IGpuHeadlessDiagnosticProvider
{
    enum HeadlessPurpose { Selection, Diagnostics, SupportProbe }

    static readonly ILogger LogSink = Log.For<CppVulkanProvider>();

    public bool IsSupported()
    {
        try
        {
            using var audit = VulkanTestAudit.Enter(VulkanTestPurpose.SupportProbe);
            using var device = Open(VulkanPhysicalDeviceSelection.FromEnvironment(), null,
                VulkanValidationMode.Off, VulkanFramesInFlight.Default, HeadlessPurpose.SupportProbe).Device;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public GpuProviderDevice CreateForWindow(in GpuWindowedDeviceRequest request)
        => throw new VulkanBackendCreationUnsupportedException(VulkanBackendCreationRefusal.CandidateHeadlessOnly,
            "The native Vulkan candidate supports headless creation.") { WindowKind = request.Window.Kind };

    public IGpuHeadlessDiagnosticSettings ResolveHeadlessSettings(GpuPipelineDiagnosticRequest request)
    {
        if (request.RuntimeInvocations)
            throw CppGpuDiagnosticRefusal.CaptureUnavailable(request, GpuDiagnosticAvailabilityReason.BackendUnavailable);
        return new CppVulkanDiagnosticSettings(
            VulkanHeadlessDiagnosticSettings.Resolve(request, Environment.GetEnvironmentVariable), request);
    }

    public GpuProviderDevice CreateHeadless(IGpuHeadlessDiagnosticSettings settings)
    {
        var frozen = settings switch
        {
            CppVulkanDiagnosticSettings candidate => candidate,
            VulkanHeadlessDiagnosticSettings shared => new CppVulkanDiagnosticSettings(shared, shared.Diagnostics),
            _ => throw new GpuBackendCreationArgumentException(GpuBackendCreationRefusal.ForeignDiagnosticSettings,
                "Settings are not owned by this backend.", nameof(settings))
            {
                ActualType = settings?.GetType(),
                ExpectedBackend = GpuBackendKind.VulkanNative,
            },
        };
        return Open(frozen.Startup.Device, frozen.Startup.AdapterKey, frozen.Startup.Validation,
            frozen.Startup.FramesInFlight, HeadlessPurpose.Diagnostics, frozen.Diagnostics);
    }

    public GpuProviderDevice CreateHeadless()
    {
        var mode = VulkanValidation.FromEnvironment(out string? unrecognized);
        if (unrecognized is not null) LogSink.Warn(VulkanValidation.UnrecognizedWarning(unrecognized));
        return Open(VulkanPhysicalDeviceSelection.FromEnvironment(), null, mode,
            VulkanFramesInFlight.FromEnvironment(out _), HeadlessPurpose.Selection);
    }

    static GpuProviderDevice Open(VulkanDeviceRequest request, string? adapterKey, VulkanValidationMode mode,
        int framesInFlight, HeadlessPurpose purpose, GpuPipelineDiagnosticRequest? diagnostics = null)
    {
        CppNativeExports.Require();
        var selection = new CppAdapterSelection(request, adapterKey);
        GCHandle context = GCHandle.Alloc(selection);
        ulong handle = 0;
        CppValidationDelivery? validation = null;
        try
        {
            var desc = new khaoz_gpu_device_desc_v2
            {
                legacy = new khaoz_gpu_device_desc
                {
                    size = (uint)sizeof(khaoz_gpu_device_desc_v2),
                    version = KhaozNative.KHAOZ_GPU_DESCRIPTOR_VERSION,
                    validation = purpose == HeadlessPurpose.SupportProbe
                        ? (uint)khaoz_gpu_validation_mode.KHAOZ_GPU_VALIDATION_PROBE : (uint)mode,
                },
                frames_in_flight = checked((uint)framesInFlight),
            };
            if (VulkanValidation.WantsMessenger(mode))
            {
                validation = new CppValidationDelivery(mode);
                validation.Attach(ref desc.legacy);
            }
            selection.Attach(ref desc.legacy, context);
            using var audit = validation?.AuditScope() ?? VulkanTestAudit.WithPump(null);
            khaoz_gpu_refusal refusal;
            int status = diagnostics is null
                ? KhaozNative.khaoz_gpu_device_create(&desc.legacy, &handle, &refusal)
                : OpenFrozen(in desc, diagnostics, &handle, &refusal);
            if (status != 0 && refusal.reason == (uint)KHAOZ_GPU_REASON_DIAGNOSTICS_UNAVAILABLE && diagnostics is not null)
                throw CppGpuDiagnosticRefusal.CaptureUnavailable(diagnostics, (GpuDiagnosticAvailabilityReason)refusal.binding);
            if (status != 0) RefuseCreation(status, in refusal, selection, selecting: purpose != HeadlessPurpose.Diagnostics);
            validation?.ThrowIfLatched(nameof(CreateHeadless));
            return new(new CppGpuDevice(handle, validation, diagnostics ?? new(false, false), mode),
                new GpuThreadingCaps(true, false), null);
        }
        catch
        {
            khaoz_gpu_refusal refusal;
            if (handle == 0 || KhaozNative.khaoz_gpu_device_destroy(handle, &refusal) == 0)
                validation?.Dispose();
            throw;
        }
        finally
        {
            context.Free();
        }
    }

    static int OpenFrozen(in khaoz_gpu_device_desc_v2 desc, GpuPipelineDiagnosticRequest diagnostics,
        ulong* device, khaoz_gpu_refusal* refusal)
    {
        uint features = diagnostics.CompilerMetadata ? (uint)khaoz_gpu_diagnostic_feature.KHAOZ_GPU_DIAGNOSTIC_COMPILER_METADATA : 0;
        if (diagnostics.RuntimeInvocations)
            features |= (uint)khaoz_gpu_diagnostic_feature.KHAOZ_GPU_DIAGNOSTIC_RUNTIME_INVOCATIONS;
        var request = new khaoz_gpu_device_diagnostic_desc
        {
            size = (uint)sizeof(khaoz_gpu_device_diagnostic_desc),
            version = KhaozNative.KHAOZ_GPU_DESCRIPTOR_VERSION,
            legacy = desc.legacy,
            backend = (uint)khaoz_gpu_backend.KHAOZ_GPU_BACKEND_VULKAN,
            diagnostic_features = features,
            frames_in_flight = desc.frames_in_flight,
        };
        request.legacy.size = (uint)sizeof(khaoz_gpu_device_desc);
        return KhaozNative.khaoz_gpu_device_create_v2(&request, device, refusal);
    }

    static void RefuseCreation(int status, in khaoz_gpu_refusal refusal, CppAdapterSelection selection, bool selecting)
    {
        switch ((khaoz_gpu_reason)refusal.reason)
        {
            case KHAOZ_GPU_REASON_LOADER_ENTRY_POINT:
                string command = (khaoz_gpu_loader_entry_point)refusal.invalid_value switch
                {
                    KHAOZ_GPU_LOADER_ENTRY_POINT_GET_INSTANCE_PROC_ADDR => VulkanGlobalEntryPoints.BootstrapName,
                    KHAOZ_GPU_LOADER_ENTRY_POINT_CREATE_INSTANCE => VulkanGlobalEntryPoints.CreateInstanceName,
                    KHAOZ_GPU_LOADER_ENTRY_POINT_ENUMERATE_INSTANCE_EXTENSIONS => VulkanGlobalEntryPoints.EnumerateExtensionsName,
                    KHAOZ_GPU_LOADER_ENTRY_POINT_ENUMERATE_INSTANCE_LAYERS => VulkanGlobalEntryPoints.EnumerateLayersName,
                    _ => "a required Vulkan command",
                };
                throw VulkanBackendProvider.ThisMachineCannot(VulkanGlobalEntryPoints.MissingEntryPoint(command));
            case KHAOZ_GPU_REASON_LOADER:
                if (selecting)
                    throw VulkanBackendProvider.ThisMachineCannot(VulkanSupportProbe.NoLoaderResolved);
                throw new VulkanBackendCreationUnsupportedException(VulkanBackendCreationRefusal.LoaderUnavailable,
                    CppGpuCall.Message(nameof(CreateHeadless)))
                {
                    Probe = "GpuBackendSelector.IsBackendSupported",
                    LoaderExceptionType = typeof(FileNotFoundException),
                };
            case KHAOZ_GPU_REASON_DRIVER when selecting
                && Marshal.PtrToStringUTF8((nint)refusal.driver_call) == VulkanInstanceVersion.EntryPoint:
                throw VulkanBackendProvider.ThisMachineCannot(VulkanInstanceVersion.QueryFailed(refusal.driver_result));
            case KHAOZ_GPU_REASON_LOADER_VERSION_EXPORT:
                throw VulkanBackendProvider.ThisMachineCannot(VulkanInstanceVersion.MissingExport());
            case KHAOZ_GPU_REASON_LOADER_VERSION:
                throw VulkanBackendProvider.ThisMachineCannot(VulkanInstanceVersion.BelowFloor(refusal.invalid_value));
            case KHAOZ_GPU_REASON_NO_DRIVER:
                throw new VulkanBackendCreationUnsupportedException(VulkanBackendCreationRefusal.MachineUnsupported,
                    CppGpuCall.Message(nameof(CreateHeadless)))
                {
                    MissingRequirement = "A compatible Vulkan driver",
                    Probe = "GpuBackendSelector.IsBackendSupported",
                };
            case KHAOZ_GPU_REASON_NO_DEVICES:
                VulkanBackendCreationChecks.RequirePhysicalDevicesForTests(0);
                break;
            case KHAOZ_GPU_REASON_ADAPTER:
                selection.RequireEligible();
                break;
        }
        CppGpuCall.Check(status, in refusal, nameof(CreateHeadless));
    }
}
