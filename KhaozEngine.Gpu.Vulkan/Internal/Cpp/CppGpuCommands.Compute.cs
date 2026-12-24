using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_kind;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe partial class CppGpuCommands
{
    public void SetComputePipeline(IGpuComputePipeline p)
    {
        ulong commands = Handle;
        ulong owner = Owner.Handle;
        const string context = "Binding a compute pipeline";
        ulong handle = (p as CppGpuComputePipeline)?.HandleOrNone ?? 0;
        if (handle == 0)
        {
            RequireRecording(owner, commands, nameof(SetComputePipeline), context);
            ArgumentNullException.ThrowIfNull(p);
            handle = Require<CppGpuComputePipeline>(p, "pipeline", "a native Vulkan compute pipeline bind", "compute pipeline").BindingHandle;
        }
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_set_compute_pipeline(owner, commands, handle, &refusal);
        if (refusal.reason == (uint)KHAOZ_GPU_REASON_STALE &&
            refusal.expected_kind == (uint)KHAOZ_GPU_KIND_COMPUTE_PIPELINE)
            throw CppGpuComputePipeline.ReleasedBinding();
        CheckRendering(status, in refusal, nameof(SetComputePipeline), context, "pipeline");
    }

    public void SetComputeResourceSet(uint slot, IGpuResourceSet set) => SetComputeResourceSet(slot, set, 0);

    public void SetComputeResourceSet(uint slot, IGpuResourceSet set, uint dynamicOffset)
    {
        ulong commands = Handle;
        ulong resource = set is null ? 0 : Require<CppGpuResourceSet>(set, nameof(set), "a native Vulkan bind", "resource set").Handle;
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_set_compute_resource_set(Owner.Handle, commands, resource, slot, dynamicOffset, &refusal);
        Check(status, in refusal, nameof(SetComputeResourceSet), nameof(set));
    }

    public void Dispatch(uint groupCountX, uint groupCountY, uint groupCountZ)
    {
        var (status, refusal) = NativeGpuCompute.Dispatch(Owner.Handle, Handle, (groupCountX, groupCountY, groupCountZ));
        CheckRendering(status, in refusal, nameof(Dispatch), "Dispatching compute");
    }
}
