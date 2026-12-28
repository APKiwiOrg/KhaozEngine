using System.Collections.Generic;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal readonly record struct VulkanMemoryPayload(ulong BufferBytes = 0, ulong TextureBytes = 0,
    ulong StagingCapacityBytes = 0);

/// <summary>Separate resource-payload and native-allocation domains, under the allocator's lock.</summary>
internal sealed partial class VulkanMemoryDiagnostics
{
    readonly Dictionary<(VulkanMemoryChunk? Chunk, ulong Offset), VulkanMemoryPayload?> _payloads = new();
    ulong _buffers, _textures, _staging, _peak, _committed, _allocations;
    int _unknown;
    bool _unknownPeak;

    internal void Allocate(in VulkanMemoryAllocation allocation, VulkanMemoryPayload? payload)
    {
        _payloads.Add((allocation.Chunk, allocation.Offset), payload);
        if (payload is { } known)
        {
            checked
            {
                _buffers += known.BufferBytes;
                _textures += known.TextureBytes;
                _staging += known.StagingCapacityBytes;
                _peak = System.Math.Max(_peak, _buffers + _textures);
            }
        }
        else { _unknown++; _unknownPeak = true; }
    }

    internal void Free(in VulkanMemoryAllocation allocation)
    {
        if (!_payloads.Remove((allocation.Chunk, allocation.Offset), out VulkanMemoryPayload? payload)) return;
        if (payload is { } known)
        {
            _buffers -= known.BufferBytes;
            _textures -= known.TextureBytes;
            _staging -= known.StagingCapacityBytes;
        }
        else _unknown--;
    }

    internal void Commit(ulong bytes)
    {
        _committed = checked(_committed + bytes);
        _allocations++;
    }

    internal void ReleaseChunk(ulong bytes)
    {
        _committed -= bytes;
        _allocations--;
    }

    internal void ClearPayload()
    {
        _payloads.Clear();
        _buffers = _textures = _staging = 0;
        _unknown = 0;
    }

    internal GpuResourceMemorySnapshot Snapshot(bool invalid = false)
        => Report(new(_buffers, _textures, _staging, _peak, _committed, _allocations, (ulong)_payloads.Count), invalid,
            _unknown != 0, _unknownPeak);
}

internal sealed partial class VulkanMemoryAllocator : IGpuResourceMemoryDiagnostics
{
    readonly VulkanMemoryDiagnostics _memoryDiagnostics = new();

    public GpuResourceMemorySnapshot ReadMemorySnapshot()
    {
        lock (_gate) return _memoryDiagnostics.Snapshot();
    }

    internal GpuResourceMemorySnapshot ReadMemorySnapshot(bool invalid)
    {
        lock (_gate) return _memoryDiagnostics.Snapshot(invalid);
    }
}

internal sealed unsafe partial class VulkanGpuDevice : IGpuResourceMemoryDiagnostics
{
    public GpuResourceMemorySnapshot ReadMemorySnapshot()
        => _memory.ReadMemorySnapshot(_disposed || _liveness.IsDead);
}
