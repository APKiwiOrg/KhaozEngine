using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe partial class CppMetalCommands
{
    internal const string ComputeSetRecordingOperation = "Binding a compute resource set";
    internal const string DispatchRecordingOperation = "Dispatching compute work";

    public void SetComputePipeline(IGpuComputePipeline p)
    {
        const string command = nameof(SetComputePipeline);
        ulong device = Owner.RequireHandle();
        ulong list = RequireHandle(command);
        var typed = Require<CppMetalComputePipeline>(p, nameof(p), "compute pipeline", command);
        ulong pipeline = typed.RequireOwner(Owner, command, nameof(p));
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_commands_set_compute_pipeline(device, list, pipeline, &refusal),
            in refusal, command, nameof(p), "compute pipeline");
    }

    public void SetComputeResourceSet(uint slot, IGpuResourceSet set) => SetComputeResourceSet(slot, set, 0);

    public void SetComputeResourceSet(uint slot, IGpuResourceSet set, uint dynamicOffset)
    {
        const string command = nameof(SetComputeResourceSet);
        ulong device = Owner.RequireHandle();
        const string recording = ComputeSetRecordingOperation;
        ulong list = RequireHandle(recording);
        ulong resource = set is null ? 0 : BoundResource<CppMetalSet>(set, nameof(set), "resource set", command, recording);
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_set_compute_resource_set(device, list, resource, slot, dynamicOffset, &refusal);
        string operation = (khaoz_gpu_reason)refusal.reason == KHAOZ_GPU_REASON_NOT_RECORDING ? recording : command;
        Check(status, in refusal, operation, nameof(set), "resource set");
    }

    public void Dispatch(uint groupCountX, uint groupCountY, uint groupCountZ)
    {
        const string command = nameof(Dispatch);
        ulong device = Owner.RequireHandle();
        ulong list = RequireHandle(command);
        var (status, refusal) = NativeGpuCompute.Dispatch(device, list, (groupCountX, groupCountY, groupCountZ));
        if ((khaoz_gpu_reason)refusal.reason == KHAOZ_GPU_REASON_METAL_BINDING_NAMESPACE)
        {
            var expected = new MetalIndexTableEntry(MetalIndexSpaces.For((GpuResourceKind)refusal.actual_kind),
                (int)refusal.invalid_value);
            throw MetalBindingPolicy.IndexSpaceMismatch((uint)refusal.expected_owner, (int)refusal.binding,
                (GpuShaderStages)refusal.shader_stage, expected, (MetalIndexSpace)refusal.expected_kind);
        }

        string operation = (khaoz_gpu_reason)refusal.reason == KHAOZ_GPU_REASON_NOT_RECORDING
            ? DispatchRecordingOperation
            : command;
        Check(status, in refusal, operation, kind: "command list");
    }
}
