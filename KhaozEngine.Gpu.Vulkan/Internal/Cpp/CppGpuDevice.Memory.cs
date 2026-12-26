using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal unsafe partial class CppGpuDevice : IGpuResourceMemoryDiagnostics
{
    public GpuResourceMemorySnapshot ReadMemorySnapshot()
    {
        lock (Lifetime)
        {
            if (IsDisposed || IsDisposing || ReadLossReason() is not null)
                return VulkanMemoryDiagnostics.Report(default, invalid: true);
            var memory = new khaoz_gpu_device_memory
            {
                size = (uint)sizeof(khaoz_gpu_device_memory),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            };
            khaoz_gpu_refusal refusal;
            int status = khaoz_gpu_device_read_memory(Handle, &memory, &refusal);
            if (status != (int)KHAOZ_OK && refusal.reason != (uint)KHAOZ_GPU_REASON_VALIDATION_REENTRY)
                return VulkanMemoryDiagnostics.Report(default, invalid: true);
            Check(status, in refusal, nameof(ReadMemorySnapshot));
            return VulkanMemoryDiagnostics.Report(new(memory.buffer_payload_bytes, memory.texture_payload_bytes,
                memory.staging_capacity_bytes, memory.peak_payload_bytes, memory.committed_bytes, memory.live_allocation_count,
                memory.resource_count), invalid: false);
        }
    }
}
