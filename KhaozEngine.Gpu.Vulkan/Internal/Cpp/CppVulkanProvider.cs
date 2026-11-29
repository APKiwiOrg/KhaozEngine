using System;
using System.Text;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe class CppVulkanProvider : IGpuBackendProvider
{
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

    public GpuProviderDevice CreateHeadless()
    {
        try
        {
            nint library = NativeLibraryGate.Require();
            if (!NativeLibrary.TryGetExport(library, nameof(KhaozNative.khaoz_gpu_device_create), out _))
                throw new NativeLibraryUnavailableException(NativeLibraryGate.Probe() with { Status = NativeProbeStatus.MissingExport });
        }
        catch (NativeLibraryUnavailableException ex)
        {
            throw new VulkanBackendCreationUnsupportedException(VulkanBackendCreationRefusal.NativeLibraryUnavailable,
                "The native Vulkan candidate cannot load the shared native runtime.", ex)
            {
                RuntimeIdentifier = ex.RuntimeIdentifier,
                ExpectedAbi = ex.ExpectedAbi,
                ActualAbi = ex.ActualAbi,
            };
        }

        string? name = Environment.GetEnvironmentVariable(VulkanPhysicalDeviceSelection.EnvVarName)?.Trim();
        byte[]? bytes = string.IsNullOrEmpty(name) ? null : Encoding.UTF8.GetBytes(name + "\0");
        uint validation = VulkanValidation.FromEnvironment(out _) == VulkanValidationMode.Off ? 0u : 1u;
        ulong handle;
        khaoz_gpu_refusal refusal;
        fixed (byte* adapter = bytes)
        {
            var desc = new khaoz_gpu_device_desc
            {
                size = (uint)sizeof(khaoz_gpu_device_desc),
                version = KhaozNative.KHAOZ_GPU_DESCRIPTOR_VERSION,
                validation = validation,
                adapter_name = (sbyte*)adapter,
            };
            int status = KhaozNative.khaoz_gpu_device_create(&desc, &handle, &refusal);
            if (status != 0) RefuseCreation(status, in refusal, name);
        }

        try
        {
            return new(new CppGpuDevice(handle), new GpuThreadingCaps(true, false), null);
        }
        catch
        {
            KhaozNative.khaoz_gpu_device_destroy(handle, &refusal);
            throw;
        }
    }

    static void RefuseCreation(int status, in khaoz_gpu_refusal refusal, string? pinned)
    {
        var reason = (khaoz_gpu_reason)refusal.reason switch
        {
            KHAOZ_GPU_REASON_LOADER => VulkanBackendCreationRefusal.LoaderUnavailable,
            KHAOZ_GPU_REASON_NO_DRIVER => VulkanBackendCreationRefusal.PhysicalDevicesMissing,
            KHAOZ_GPU_REASON_ADAPTER when !string.IsNullOrEmpty(pinned) => VulkanBackendCreationRefusal.PinnedAdapterUnavailable,
            KHAOZ_GPU_REASON_ADAPTER => VulkanBackendCreationRefusal.EligibleDeviceMissing,
            _ => (VulkanBackendCreationRefusal?)null,
        };
        if (reason is { } creationReason)
            throw new VulkanBackendCreationUnsupportedException(creationReason, CppGpuCall.Message(nameof(CreateHeadless)))
            { MissingRequirement = pinned };
        CppGpuCall.Check(status, in refusal, nameof(CreateHeadless));
    }
}
