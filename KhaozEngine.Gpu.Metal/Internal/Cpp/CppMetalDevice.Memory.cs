using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_memory_architecture;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal unsafe partial class CppMetalDevice : IGpuResourceMemoryDiagnostics
{
    public GpuResourceMemorySnapshot ReadMemorySnapshot()
    {
        lock (_lifetime)
        {
            ulong handle = HandleOrZero;
            if (handle == 0 || _loss.IsLost || ReadLoss()) return Report(default, MetalMemoryDiagnostics.InvalidNative(), true);
            var memory = new khaoz_gpu_device_memory
            {
                size = (uint)sizeof(khaoz_gpu_device_memory),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            };
            khaoz_gpu_refusal refusal;
            int status = khaoz_gpu_device_read_memory(handle, &memory, &refusal);
            // A window close that gave up leaves the device closing, and it refuses this read until a later close.
            if (status != (int)KHAOZ_OK && refusal.reason != (uint)KHAOZ_GPU_REASON_VALIDATION_REENTRY)
                return Report(default, MetalMemoryDiagnostics.InvalidNative(), true);
            Check(status, in refusal, nameof(ReadMemorySnapshot));
            bool? unified = memory.architecture == (uint)KHAOZ_GPU_MEMORY_UNKNOWN ? null
                : memory.architecture == (uint)KHAOZ_GPU_MEMORY_UNIFIED;
            return Report(new(memory.buffer_payload_bytes, memory.texture_payload_bytes, memory.staging_capacity_bytes,
                memory.peak_payload_bytes, memory.resource_count), MetalNativeMemoryQuery.Report(memory.committed_bytes, unified), false);
        }

        // The command buffers own the upload buffers, so no count here can say when one goes.
        static GpuResourceMemorySnapshot Report(MetalMemoryTotals totals, MetalNativeMemorySnapshot native, bool invalid)
            => MetalMemoryDiagnostics.Report(totals, native, invalid,
                "Metal live staging allocations and ring capacity, overlaps logical staging payload and ring windows, do not add to payload, excludes upload buffers that command buffers own",
                "Metal live owned buffers, textures and timestamp buffers, excludes upload buffers that command buffers own, borrowed drawables, views, shaders and opaque counter sample storage");
    }
}
