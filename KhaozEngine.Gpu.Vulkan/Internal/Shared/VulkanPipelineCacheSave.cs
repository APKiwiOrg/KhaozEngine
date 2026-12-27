using System;
using KhaozEngine.Diagnostics;

namespace KhaozEngine.Gpu.Vulkan.Internal;

/// <summary>The size a driver named for its pipeline cache and the bytes it wrote into the target.</summary>
internal readonly record struct VulkanPipelineCacheRead(ulong Named, ulong Written);

/// <summary>Reads a device's pipeline cache into the target, or answers null for a lost device.</summary>
internal delegate VulkanPipelineCacheRead? VulkanPipelineCacheReader(Span<byte> target);

/// <summary>Writes a device's pipeline cache to its file, and warns once when it cannot be saved.</summary>
internal sealed class VulkanPipelineCacheSave(VulkanPipelineCacheFile file)
{
    static readonly ILogger log = Log.For<VulkanPipelineCacheSave>();

    bool _warned;

    /// <summary>Saves what the driver writes after <paramref name="finishWork"/> and returns the saved byte count.</summary>
    internal int Save(VulkanPipelineCacheReader read, Func<bool>? finishWork = null)
    {
        string step = "asking the driver for its size";
        try
        {
            if (read([]) is not { Named: > 0 }) return 0;

            step = "waiting for the submitted work";
            if (finishWork is not null && !finishWork()) return 0;

            step = "reading it from the driver";
            // A pipeline that another thread finished during the wait made the cache larger.
            if (read([]) is not { } settled) return 0;
            var blob = new byte[checked((int)settled.Named)];
            if (read(blob) is not { } filled) return 0;

            // Vulkan lets a driver write fewer bytes than the size it named, and only those are the cache.
            var data = blob.AsSpan(0, checked((int)filled.Written));
            if (file.TryWrite(data, out Exception? failure)) return data.Length;

            if (failure is null)
                Warn("checking its header", $"the driver wrote {data.Length} of the {blob.Length} bytes it named, "
                    + "and they do not start with a header of this device");
            else
                Warn("writing its file", $"{failure.GetType().Name}: {failure.Message}");
        }
        catch (Exception failure)
        {
            Warn(step, $"{failure.GetType().Name}: {failure.Message}");
        }
        return 0;
    }

    void Warn(string step, string reason)
    {
        if (_warned) return;
        _warned = true;
        log.Warn($"The Vulkan pipeline cache was not saved while {step}: {reason}. The next start on this device "
            + $"compiles its pipelines again. The file is {file.Path}.");
    }
}
