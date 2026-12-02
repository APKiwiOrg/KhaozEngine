using System;
using System.Collections.Generic;

namespace KhaozEngine.Gpu.Metal.Internal;

internal sealed partial class MetalCpuReadProtection
{
    readonly record struct MapLease(MetalCpuRead Range, GpuMapMode Mode)
    {
        internal bool Writable => Mode != GpuMapMode.Read;
    }

    readonly object _mapGate = new();
    readonly Dictionary<object, List<MapLease>> _mappings = new(ReferenceEqualityComparer.Instance);
    readonly Stack<List<MapLease>> _freeMappings = new();
    readonly HashSet<object> _readbacks = new(ReferenceEqualityComparer.Instance);

    void CheckMappedWrites(MetalRecordedReads reads, ulong frameId)
    {
        lock (_mapGate)
            foreach (var maps in _mappings.Values)
                foreach (var map in maps)
                    if (map.Writable && reads.Overlaps(map.Range))
                        throw Refusal(MetalFrameAccessFailure.MappedPrefix, map.Range, frameId);
    }

    internal void MapWritable(object owner, MetalCpuResource resource, ulong offset, ulong length)
        => Map(owner, resource, offset, length, GpuMapMode.Write);

    internal void Map(object owner, MetalCpuResource resource, ulong offset, ulong length, bool writable)
        => Map(owner, resource, offset, length, writable ? GpuMapMode.Write : GpuMapMode.Read);

    internal void Map(object owner, MetalCpuResource resource, ulong offset, ulong length, GpuMapMode mode,
        bool exclusive = false)
    {
        lock (Gate)
        {
            var lease = new MapLease(new(resource, offset, length), mode);
            if (lease.Writable)
            {
                if (exclusive)
                    lock (_mapGate) CheckUnmapped(owner, mode);
                RequireWritable(resource, offset, length, MetalFrameAccessFailure.WritableMapping);
            }
            lock (_mapGate)
            {
                if (exclusive) CheckUnmapped(owner, mode);
                if (lease.Writable && _readbacks.Contains(owner)) throw AlreadyMapped(GpuMapMode.Read, mode);
                AddMapping(owner, lease);
            }
        }
    }

    internal void RequireUnmappedForRead(object owner)
    {
        lock (_mapGate) CheckUnmapped(owner, GpuMapMode.Read);
    }

    internal bool TryBeginReadback(object owner)
    {
        lock (_mapGate)
        {
            CheckUnmapped(owner, GpuMapMode.Read);
            return _readbacks.Add(owner);
        }
    }

    internal void EndReadback(object owner)
    {
        lock (_mapGate) _readbacks.Remove(owner);
    }

    internal void OpenFencedMap(object owner, MetalCpuResource resource, ulong offset, ulong length)
    {
        lock (_mapGate)
        {
            CheckUnmapped(owner, GpuMapMode.Read);
            AddMapping(owner, new(new(resource, offset, length), GpuMapMode.Read));
        }
    }

    void CheckUnmapped(object owner, GpuMapMode mode)
    {
        if (_mappings.TryGetValue(owner, out var maps)) throw AlreadyMapped(maps[^1].Mode, mode);
    }

    void AddMapping(object owner, MapLease lease)
    {
        if (!_mappings.TryGetValue(owner, out var maps))
        {
            maps = _freeMappings.Count == 0 ? [] : _freeMappings.Pop();
            _mappings.Add(owner, maps);
        }
        maps.Add(lease);
    }

    internal void Unmap(object owner)
    {
        lock (_mapGate)
        {
            if (!_mappings.TryGetValue(owner, out var maps)) return;
            maps.RemoveAt(maps.Count - 1);
            if (maps.Count == 0)
            {
                _mappings.Remove(owner);
                _freeMappings.Push(maps);
            }
        }
    }

    static GpuStagingMapStateException AlreadyMapped(GpuMapMode existing, GpuMapMode requested)
        => new(GpuStagingMapRefusal.AlreadyMapped, $"The Metal staging resource is already mapped for {existing}.")
        {
            Backend = GpuBackendKind.MetalNative,
            ExistingMode = existing,
            RequestedMode = requested,
        };
}
