using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe partial class CppGpuDevice
{
    public GpuDeviceCounters Counters
    {
        get
        {
            var snapshot = new khaoz_gpu_device_counters
            {
                size = (uint)sizeof(khaoz_gpu_device_counters),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            };
            khaoz_gpu_refusal refusal;
            Check(khaoz_gpu_device_read_counters(Handle, &snapshot, &refusal), in refusal, nameof(Counters));
            const double nanosecondsPerMillisecond = 1_000_000d;
            return new GpuDeviceCounters(
                framesBegun: (long)snapshot.frames_begun,
                drainCount: (long)snapshot.drain_count,
                drainMs: snapshot.drain_ns / nanosecondsPerMillisecond,
                backpressureStallCount: (long)snapshot.backpressure_stall_count,
                backpressureStallMs: snapshot.backpressure_stall_ns / nanosecondsPerMillisecond,
                offTimelineDeferred: (long)snapshot.off_timeline_deferred,
                offTimelineOutstanding: (long)snapshot.off_timeline_outstanding,
                acquireWaitCount: (long)snapshot.acquire_wait_count,
                acquireWaitMs: snapshot.acquire_wait_ns / nanosecondsPerMillisecond);
        }
    }
}
