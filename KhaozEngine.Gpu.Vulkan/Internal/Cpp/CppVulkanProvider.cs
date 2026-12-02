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
        if (request.CompilerMetadata || request.RuntimeInvocations)
            throw CppGpuCall.Unsupported("pipeline diagnostics");
        return VulkanHeadlessDiagnosticSettings.Resolve(request, Environment.GetEnvironmentVariable);
    }

    public GpuProviderDevice CreateHeadless(IGpuHeadlessDiagnosticSettings settings)
    {
        if (settings is not VulkanHeadlessDiagnosticSettings frozen)
            throw new GpuBackendCreationArgumentException(GpuBackendCreationRefusal.ForeignDiagnosticSettings,
                "Settings are not owned by this backend.", nameof(settings))
            {
                ActualType = settings?.GetType(),
                ExpectedBackend = GpuBackendKind.VulkanNative,
            };
        if (frozen.Diagnostics.CompilerMetadata || frozen.Diagnostics.RuntimeInvocations)
            throw CppGpuCall.Unsupported("pipeline diagnostics");
        return Open(frozen.Device, frozen.AdapterKey, frozen.Validation, frozen.FramesInFlight, HeadlessPurpose.Diagnostics);
    }

    public GpuProviderDevice CreateHeadless()
    {
        var mode = VulkanValidation.FromEnvironment(out string? unrecognized);
        if (unrecognized is not null) LogSink.Warn(VulkanValidation.UnrecognizedWarning(unrecognized));
        return Open(VulkanPhysicalDeviceSelection.FromEnvironment(), null, mode,
            VulkanFramesInFlight.FromEnvironment(out _), HeadlessPurpose.Selection);
    }

    static GpuProviderDevice Open(VulkanDeviceRequest request, string? adapterKey, VulkanValidationMode mode,
        int framesInFlight, HeadlessPurpose purpose)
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
            int status = KhaozNative.khaoz_gpu_device_create(&desc.legacy, &handle, &refusal);
            if (status != 0) RefuseCreation(status, in refusal, selection, selecting: purpose != HeadlessPurpose.Diagnostics);
            validation?.ThrowIfLatched(nameof(CreateHeadless));
            return new(new CppGpuDevice(handle, validation), new GpuThreadingCaps(true, false), null);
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
