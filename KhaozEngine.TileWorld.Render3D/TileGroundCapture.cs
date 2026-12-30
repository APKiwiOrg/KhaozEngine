using System;

namespace KhaozEngine.TileWorld;

/// <summary>What one ground build of a worker takes from the scene thread: its own share of the published world and
/// the material ids the build can ask for. Dispose ends the share, on any thread, and a second one does nothing.
/// </summary>
internal sealed class TileGroundCapture : IDisposable
{
    readonly TileRendererLease? _lease;
    readonly ushort[] _materials;

    TileGroundCapture(TileRendererLease? lease, ushort[] materials)
    {
        _lease = lease;
        _materials = materials;
    }

    /// <summary>Takes the share of <paramref name="live"/>, published unless an edit step runs. A region that is not
    /// there needs none.</summary>
    internal static TileGroundCapture Take(TileWorldDocument live, TileWorldCatalogs catalogs, RegionCoord region,
        int plane)
    {
        live.RequirePlane(plane);
        if (live.GetRegion(region) is null) return new TileGroundCapture(null, []);
        ushort[] materials = TileGroundSlotTable.MaterialsOf(live, region, plane);
        return new TileGroundCapture(TileGroundLease.Take(live, catalogs), materials);
    }

    internal bool IsReleased { get; private set; }

    /// <summary>The version this capture reads, or 0 for a region that is not there.</summary>
    internal ulong Generation => _lease?.Generation ?? 0;

    internal TileGroundNativeMesh Mesh(RegionCoord region, int plane, TileGroundLod lod,
        TileGroundMesherOptions options)
    {
        if (_lease is null) return TileGroundNativeMesh.Nothing(lod);
        return TileGroundNative.Build(_lease, region, plane, lod, options,
            TileGroundSlotTable.Map(_materials, options.Slots));
    }

    public void Dispose()
    {
        _lease?.Dispose();
        IsReleased = true;
    }
}
