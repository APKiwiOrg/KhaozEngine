using System;
using System.IO;
using System.Runtime.InteropServices;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_gpu_loader_entry_point;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe class CppVulkanProvider(Func<GpuWindowHandle, nint>? resolveWin32Module = null,
    CppVulkanWindowedDevice.NativeCreate? createWindow = null, bool qualifyWindows = false)
    : IGpuBackendProvider, IGpuHeadlessDiagnosticProvider, IGpuWindowHostPreparation
{
    enum CreationPurpose { Selection, Diagnostics, SupportProbe, WindowFixture }

    static readonly ILogger LogSink = Log.For<CppVulkanProvider>();

    public bool IsSupported()
    {
        try
        {
            using var audit = VulkanTestAudit.Enter(VulkanTestPurpose.SupportProbe);
            using var device = Open(VulkanPhysicalDeviceSelection.FromEnvironment(), null,
                VulkanValidationMode.Off, VulkanFramesInFlight.Default, CreationPurpose.SupportProbe, "off").Device;
            return true;
        }
        catch (Exception error)
        {
            LogSink.Info(VulkanBackendProvider.UnavailableDescription(CppVulkanStartup.UnsupportedReason(error)));
            return false;
        }
    }

    public GpuProviderDevice CreateForWindow(in GpuWindowedDeviceRequest request)
        => OpenPreparedWindow(PrepareWindow(new GpuWindowHostRequest(request)));

    GpuWindowHostRequest IGpuWindowHostPreparation.PrepareWindow(in GpuWindowHostRequest request)
        => PrepareWindow(in request);

    GpuProviderDevice IGpuWindowHostPreparation.CreateForPreparedWindow(in GpuWindowHostRequest request)
        => OpenPreparedWindow(request);

    GpuProviderDevice OpenPreparedWindow(in GpuWindowHostRequest request)
        => OpenFromEnvironment(request, qualifyWindows ? CreationPurpose.WindowFixture : CreationPurpose.Selection);

    GpuWindowHostRequest PrepareWindow(in GpuWindowHostRequest request)
    {
        var window = request.Device.Window;
        if (window.Kind != GpuWindowKind.Win32 || request.PlatformWindow != 0) return request;
        nint module = (resolveWin32Module ?? CppVulkanWindowedDevice.ResolveWin32Module)(window);
        var prepared = request.Device with { Window = new(window.Kind, window.Handle, module) };
        return request with { Device = prepared };
    }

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
        return CppVulkanStartup.Open(frozen.Startup.Validation, frozen.Startup.FramesInFlight, LogSink, validate =>
            Open(frozen.Startup.Device, frozen.Startup.AdapterKey, frozen.Startup.Validation,
                frozen.Startup.FramesInFlight, CreationPurpose.Diagnostics, frozen.Startup.PipelineCache,
                frozen.Diagnostics, validate: validate));
    }

    public GpuProviderDevice CreateHeadless() => OpenFromEnvironment(null);

    internal GpuProviderDevice OpenWindowFixture(in GpuWindowHostRequest window)
        => OpenFromEnvironment(PrepareWindow(in window), CreationPurpose.WindowFixture);

    GpuProviderDevice OpenFromEnvironment(GpuWindowHostRequest? window, CreationPurpose purpose = CreationPurpose.Selection)
    {
        var (mode, framesInFlight, diagnostics) = CppVulkanStartup.ReadEnvironment(window is not null, LogSink);
        return CppVulkanStartup.Open(mode, framesInFlight, LogSink, validate =>
            Open(VulkanPhysicalDeviceSelection.FromEnvironment(), null, mode, framesInFlight, purpose,
                Environment.GetEnvironmentVariable(VulkanPipelineCacheFile.EnvVarName), diagnostics, window, createWindow,
                validate));
    }

    static GpuProviderDevice Open(VulkanDeviceRequest request, string? adapterKey, VulkanValidationMode mode,
        int framesInFlight, CreationPurpose purpose, string? pipelineCache, GpuPipelineDiagnosticRequest? diagnostics = null,
        GpuWindowHostRequest? window = null, CppVulkanWindowedDevice.NativeCreate? createWindow = null, bool validate = true)
    {
        CppNativeExports.Require();
        var selection = new CppAdapterSelection(request, adapterKey, windowed: window is not null,
            quiet: purpose == CreationPurpose.SupportProbe);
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
                    validation = purpose == CreationPurpose.SupportProbe
                        ? (uint)khaoz_gpu_validation_mode.KHAOZ_GPU_VALIDATION_PROBE
                        : (uint)(validate ? mode : VulkanValidationMode.Off),
                },
                frames_in_flight = checked((uint)framesInFlight),
            };
            if (validate && VulkanValidation.WantsMessenger(mode))
            {
                validation = new CppValidationDelivery(mode);
                validation.Attach(ref desc.legacy);
            }
            selection.Attach(ref desc.legacy, context);
            using var audit = validation?.AuditScope() ?? VulkanTestAudit.WithPump(null);
            khaoz_gpu_refusal refusal;
            int status;
            bool frameFixture = purpose == CreationPurpose.WindowFixture;
            if (window is { } windowed)
                status = CppVulkanWindowedDevice.Open(windowed, DiagnosticRequest(in desc, diagnostics), !frameFixture,
                    &handle, &refusal, createWindow);
            else if (diagnostics is null)
                status = KhaozNative.khaoz_gpu_device_create(&desc.legacy, &handle, &refusal);
            else
            {
                var frozen = DiagnosticRequest(in desc, diagnostics);
                status = KhaozNative.khaoz_gpu_device_create_v2(&frozen, &handle, &refusal);
            }
            if (status != 0 && refusal.reason == (uint)KHAOZ_GPU_REASON_DIAGNOSTICS_UNAVAILABLE && diagnostics is not null)
                throw CppGpuDiagnosticRefusal.CaptureUnavailable(diagnostics, (GpuDiagnosticAvailabilityReason)refusal.binding);
            string operation = window is null ? nameof(CreateHeadless) : nameof(CreateForWindow);
            if (status != 0)
            {
                if (window is { } refused)
                    CppVulkanWindowedDevice.RefuseAdmission(refused.Device.Window.Kind, in refusal, selection,
                        CppGpuCall.Message(operation));
                RefuseCreation(status, in refusal, selection, operation, selecting: purpose != CreationPurpose.Diagnostics);
            }
            validation?.ThrowIfLatched(operation);
            if (window is { } admitted && !frameFixture)
                throw CppVulkanWindowedDevice.PresentationUnavailable(admitted.Device.Window.Kind);
            var diagnosticRequest = diagnostics ?? new(false, false);
            var device = frameFixture
                ? new CppGpuWindowDevice(handle, validation, diagnosticRequest, mode, pipelineCache)
                : new CppGpuDevice(handle, validation, diagnosticRequest, mode, pipelineCache);
            return new(device, new GpuThreadingCaps(true, false), null);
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

    static khaoz_gpu_device_diagnostic_desc DiagnosticRequest(in khaoz_gpu_device_desc_v2 desc,
        GpuPipelineDiagnosticRequest? diagnostics)
    {
        uint features = diagnostics?.CompilerMetadata == true ? (uint)khaoz_gpu_diagnostic_feature.KHAOZ_GPU_DIAGNOSTIC_COMPILER_METADATA : 0;
        if (diagnostics?.RuntimeInvocations == true)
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
        return request;
    }

    static void RefuseCreation(int status, in khaoz_gpu_refusal refusal, CppAdapterSelection selection,
        string operation, bool selecting)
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
                    throw VulkanBackendProvider.ThisMachineCannot(
                        new(VulkanBackendCreationRefusal.DriverMissing, VulkanSupportProbe.NoLoaderResolved));
                throw new VulkanBackendCreationUnsupportedException(VulkanBackendCreationRefusal.LoaderUnavailable,
                    CppGpuCall.Message(operation))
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
                throw new VulkanBackendCreationUnsupportedException(VulkanBackendCreationRefusal.DriverMissing,
                    CppGpuCall.Message(operation))
                {
                    MissingRequirement = CppVulkanStartup.MissingDriver,
                    Probe = "GpuBackendSelector.IsBackendSupported",
                };
            case KHAOZ_GPU_REASON_NO_DEVICES:
                VulkanBackendCreationChecks.RequirePhysicalDevicesForTests(0, selecting
                    ? VulkanBackendCreationRefusal.DriverMissing : VulkanBackendCreationRefusal.PhysicalDevicesMissing);
                break;
            case KHAOZ_GPU_REASON_ADAPTER:
                selection.RequireEligible();
                break;
        }
        CppGpuCall.Check(status, in refusal, operation);
    }
}
