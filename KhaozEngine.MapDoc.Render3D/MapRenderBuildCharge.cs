using System;
using System.Threading;
using KhaozEngine.MapDoc.Scene;

namespace KhaozEngine.MapDoc.Render3D;

/// <summary>Funds preparation before allocation and transfers retained bytes without charging them twice.</summary>
internal sealed class MapRenderBuildCharge(MapRenderAdmission.CpuLease lease, MapRenderAssetCache assets, CancellationToken cancellation)
{
    const long GrowthStep = 4096;
    long _held;

    internal bool Fund(long bytes, long ceiling, bool required)
    {
        cancellation.ThrowIfCancellationRequested();
        if (bytes <= _held) return true;
        long padding = (GrowthStep - bytes % GrowthStep) % GrowthStep;
        long preferred = bytes + Math.Clamp(ceiling - bytes, 0, padding);
        if (lease.TryGrow(bytes, preferred, false, out _)) { _held = lease.Bytes; return true; }
        if (!required) return false;
        assets.TryTrim();
        cancellation.ThrowIfCancellationRequested();
        if (lease.TryGrow(bytes, preferred, true, out var capacity)) { _held = lease.Bytes; return true; }
        throw new MapSceneCapacityException(capacity!);
    }

    internal MapRenderAdmission.CpuLease Split(long bytes)
    {
        var retained = lease.Split(bytes);
        _held -= bytes;
        return retained;
    }
    internal void Settle(long bytes)
    {
        if (bytes > _held)
            throw new InvalidOperationException("Retained map preparation exceeded its resident charge.");
        lease.ReduceTo(bytes);
        _held = bytes;
    }
}
