using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using KhaozEngine.Diagnostics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe class CppAdapterSelection(VulkanDeviceRequest request, string? adapterKey, bool windowed = false,
    bool quiet = false)
{
    internal static readonly ILogger LogSink = Log.For<CppAdapterSelection>();
    VulkanPhysicalDeviceInfo[] _candidates = [];
    VulkanBackendCreationRefusal?[] _candidateWindowRefusals = [];
    Exception? _error;

    internal void Attach(ref khaoz_gpu_device_desc description, GCHandle context)
    {
        description.select_adapter = &Select;
        description.selection_context = (void*)GCHandle.ToIntPtr(context);
    }

    internal void RequireEligible()
    {
        if (_error is not null) ExceptionDispatchInfo.Throw(_error);
        if (adapterKey is not null) VulkanBackendCreationChecks.RequirePinnedAdapterForTests(-1, adapterKey);
        VulkanBackendCreationChecks.RequireEligibleDeviceForTests(false, _candidates);
    }

    internal void RefuseWindowAdapter(VulkanBackendCreationRefusal reason, GpuWindowKind kind, string message)
    {
        if (_error is not null) ExceptionDispatchInfo.Throw(_error);
        if (reason == VulkanBackendCreationRefusal.WindowAdapterSelectionDeclined && adapterKey is not null)
            VulkanBackendCreationChecks.RequirePinnedAdapterForTests(-1, adapterKey);
        throw new VulkanBackendCreationStateException(VulkanBackendCreationChecks.AdapterRule(_candidates, reason),
            VulkanDriverRemedy.Append(message))
        {
            WindowKind = kind,
            AdapterKey = adapterKey,
            RequiredExtension = reason == VulkanBackendCreationRefusal.WindowSwapchainExtensionMissing
                ? "VK_KHR_swapchain" : null,
            CandidateCount = _candidates.Length,
            CandidateWindowRefusals = _candidateWindowRefusals,
            CandidateNames = _candidates.Select(candidate => candidate.Name).ToArray(),
            CandidateRejections = _candidates.Select(candidate => candidate.RejectionReason).ToArray(),
        };
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static int Select(khaoz_gpu_adapter* devices, uint count, void* context)
    {
        CppAdapterSelection? selection = null;
        try
        {
            selection = (CppAdapterSelection)GCHandle.FromIntPtr((nint)context).Target!;
            return selection.Choose(new ReadOnlySpan<khaoz_gpu_adapter>(devices, checked((int)count)));
        }
        catch (Exception error)
        {
            if (selection is not null) selection._error = error;
            return -1;
        }
    }

    int Choose(ReadOnlySpan<khaoz_gpu_adapter> devices)
    {
        _candidates = new VulkanPhysicalDeviceInfo[devices.Length];
        if (windowed) _candidateWindowRefusals = new VulkanBackendCreationRefusal?[devices.Length];
        for (int i = 0; i < devices.Length; i++)
        {
            ref readonly var device = ref devices[i];
            if (windowed)
                _candidateWindowRefusals[i] = CppVulkanWindowedDevice.WindowAdapterReason((khaoz_gpu_reason)device.window_reason);
            string? rejection = Marshal.PtrToStringUTF8((nint)device.rejection);
            // The callback software flag identifies llvmpipe. The adapter_class field identifies CPU devices.
            _candidates[i] = new(Marshal.PtrToStringUTF8((nint)device.name) ?? string.Empty,
                (VulkanPhysicalDeviceClass)device.adapter_class, device.software_adapter != 0,
                rejection is null, rejection, device.api_version);
        }

        if (adapterKey is not null)
        {
            for (int i = 0; i < devices.Length; i++)
            {
                ReadOnlySpan<byte> uuid = devices[i].persistent_id;
                if (_candidates[i].MeetsRequirements && uuid.ContainsAnyExcept((byte)0)
                    && adapterKey == "uuid:" + Convert.ToHexStringLower(uuid))
                    return i;
            }
            return -1;
        }

        int chosen = VulkanPhysicalDeviceSelection.Choose(request, _candidates, OperatingSystem.IsWindows(), out string? warning);
        if (quiet) return chosen;
        if (warning != null) LogSink.Warn(warning);
        if (chosen >= 0) LogSink.Info(VulkanPhysicalDeviceSelection.Describe(chosen, request, _candidates));
        return chosen;
    }
}
