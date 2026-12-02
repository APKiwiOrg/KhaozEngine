using System;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Native.Interop;

internal static unsafe class NativeGpuCompute
{
    internal static (int Status, ulong Pipeline, khaoz_gpu_refusal Refusal) CreatePipeline(ulong device, ulong program,
        ReadOnlySpan<ulong> layouts)
    {
        khaoz_gpu_refusal refusal;
        ulong pipeline = 0;
        fixed (ulong* layoutList = layouts)
        {
            var description = new khaoz_gpu_compute_pipeline_desc
            {
                size = (uint)sizeof(khaoz_gpu_compute_pipeline_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                program = program,
                layouts = layoutList,
                layout_count = (uint)layouts.Length,
            };
            int status = khaoz_gpu_compute_pipeline_create(device, &description, &pipeline, &refusal);
            return (status, pipeline, refusal);
        }
    }

    internal static (int Status, khaoz_gpu_refusal Refusal) Dispatch(ulong device, ulong commands, (uint X, uint Y, uint Z) groups)
    {
        var description = new khaoz_gpu_dispatch_desc
        {
            size = (uint)sizeof(khaoz_gpu_dispatch_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            group_count_x = groups.X,
            group_count_y = groups.Y,
            group_count_z = groups.Z,
        };
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_dispatch(device, commands, &description, &refusal);
        return (status, refusal);
    }
}
