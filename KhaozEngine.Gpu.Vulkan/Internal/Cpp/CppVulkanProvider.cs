using System;
using System.Runtime.InteropServices;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe class CppVulkanProvider : IGpuBackendProvider, IGpuHeadlessDiagnosticProvider
{
    static readonly ILogger LogSink = Log.For<CppVulkanProvider>();

    public bool IsSupported()
    {
        try
        {
            using var device = CreateHeadless().Device;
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
        return Open(frozen.Device, frozen.AdapterKey, frozen.Validation);
    }

    public GpuProviderDevice CreateHeadless()
    {
        var mode = VulkanValidation.FromEnvironment(out string? unrecognized);
        if (unrecognized is not null) LogSink.Warn(VulkanValidation.UnrecognizedWarning(unrecognized));
        return Open(VulkanPhysicalDeviceSelection.FromEnvironment(), null, mode);
    }

    static GpuProviderDevice Open(VulkanDeviceRequest request, string? adapterKey, VulkanValidationMode mode)
    {
        CppNativeExports.Require();
        var selection = new CppAdapterSelection(request, adapterKey);
        GCHandle context = GCHandle.Alloc(selection);
        ulong handle = 0;
        CppValidationDelivery? validation = null;
        try
        {
            var desc = new khaoz_gpu_device_desc
            {
                size = (uint)sizeof(khaoz_gpu_device_desc),
                version = KhaozNative.KHAOZ_GPU_DESCRIPTOR_VERSION,
                validation = (uint)mode,
            };
            if (VulkanValidation.WantsMessenger(mode))
            {
                validation = new CppValidationDelivery(mode);
                validation.Attach(ref desc);
            }
            selection.Attach(ref desc, context);
            khaoz_gpu_refusal refusal;
            int status = KhaozNative.khaoz_gpu_device_create(&desc, &handle, &refusal);
            if (status != 0) RefuseCreation(status, in refusal, selection);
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

    static void RefuseCreation(int status, in khaoz_gpu_refusal refusal, CppAdapterSelection selection)
    {
        switch ((khaoz_gpu_reason)refusal.reason)
        {
            case KHAOZ_GPU_REASON_LOADER:
            case KHAOZ_GPU_REASON_LOADER_ENTRY_POINT:
                throw new VulkanBackendCreationUnsupportedException(VulkanBackendCreationRefusal.LoaderUnavailable,
                    CppGpuCall.Message(nameof(CreateHeadless)))
                {
                    Probe = "GpuBackendSelector.IsBackendSupported",
                    LoaderExceptionType = refusal.reason == (uint)KHAOZ_GPU_REASON_LOADER
                        ? typeof(DllNotFoundException) : typeof(EntryPointNotFoundException),
                };
            case KHAOZ_GPU_REASON_LOADER_VERSION:
            case KHAOZ_GPU_REASON_NO_DRIVER:
                throw new VulkanBackendCreationUnsupportedException(VulkanBackendCreationRefusal.MachineUnsupported,
                    CppGpuCall.Message(nameof(CreateHeadless)))
                {
                    MissingRequirement = refusal.reason == (uint)KHAOZ_GPU_REASON_LOADER_VERSION
                        ? "A Vulkan 1.3 loader" : "A compatible Vulkan driver",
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
