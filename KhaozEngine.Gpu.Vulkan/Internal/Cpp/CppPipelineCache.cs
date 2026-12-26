using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

/// <summary>Seeds a native device's pipeline cache from its file and writes the cache back before the device closes.</summary>
internal sealed unsafe class CppPipelineCache
{
    readonly VulkanPipelineCacheFile _file;
    readonly VulkanPipelineCacheSave _save;

    CppPipelineCache(ulong device, VulkanPipelineCacheFile file)
    {
        _file = file;
        _save = new(file);
        if (file.TryRead() is not { } seed) return;
        khaoz_gpu_refusal refusal;
        int status;
        fixed (byte* bytes = seed)
            status = khaoz_gpu_device_seed_pipeline_cache(device, bytes, (ulong)seed.Length, &refusal);
        if (status != 0 && refusal.reason == (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_PIPELINE_CACHE_SEED)
        {
            file.TryDiscard();
            return;
        }
        Check(status, in refusal, nameof(IGpuBackendProvider.CreateHeadless));
        SeedBytes = seed.Length;
    }

    internal string Path => _file.Path;

    /// <summary>The bytes the driver took from the file, or zero for a cold start.</summary>
    internal int SeedBytes { get; }

    /// <summary>Opens the cache a <see cref="VulkanPipelineCacheFile.EnvVarName"/> value names, or null when it turns the cache off.</summary>
    internal static CppPipelineCache? Open(ulong device, string? setting)
    {
        var info = Read(device, []);
        ReadOnlySpan<byte> uuid = info.cache_uuid;
        var identity = new VulkanPipelineCacheIdentity(info.vendor_id, info.device_id, info.driver_version, uuid);
        return VulkanPipelineCacheFile.Open(setting, identity) is { } file ? new(device, file) : null;
    }

    /// <summary>Writes the cache of a device whose submitted work finished. A lost device never writes.</summary>
    internal void Persist(ulong device, bool windowed)
        => _save.Save(target => ReadUnlessLost(device, target), () => FinishWork(device, windowed));

    static VulkanPipelineCacheRead? ReadUnlessLost(ulong device, Span<byte> target)
    {
        try
        {
            var info = Read(device, target);
            return new(info.required_bytes, info.written_bytes);
        }
        catch (VulkanResultException refusal) when (refusal.Reason == VulkanResultRefusal.CandidateDeviceLost)
        {
            return null;
        }
    }

    static bool FinishWork(ulong device, bool windowed)
    {
        uint completed;
        khaoz_gpu_refusal refusal;
        int status = windowed ? khaoz_gpu_device_drain_for_close(device, ulong.MaxValue, &refusal)
            : khaoz_gpu_device_wait(device, ulong.MaxValue, &completed, &refusal);
        // A wait that a loss turned into nothing succeeds and still names the loss.
        if (refusal.reason == (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_DEVICE_LOST) return false;
        Check(status, in refusal, nameof(IGpuDevice.Dispose));
        return true;
    }

    static khaoz_gpu_pipeline_cache_info Read(ulong device, Span<byte> target)
    {
        var info = new khaoz_gpu_pipeline_cache_info
        {
            size = (uint)sizeof(khaoz_gpu_pipeline_cache_info),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
        };
        khaoz_gpu_refusal refusal;
        fixed (byte* bytes = target)
            Check(khaoz_gpu_device_read_pipeline_cache(device, bytes, (ulong)target.Length, &info, &refusal), in refusal,
                nameof(IGpuDevice.Dispose));
        return info;
    }
}
