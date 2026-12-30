using System;

namespace KhaozEngine.TileWorld;

/// <summary>One ground build's own share of the published world and the material ids it can ask for.</summary>
internal sealed class TileGroundCapture : IDisposable
{
    readonly ushort[] _materials;

    TileGroundCapture(TileRendererLease? lease, ushort[] materials)
    {
        Lease = lease;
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

    /// <summary>The share this capture reads, or null for a region that is not there.</summary>
    internal TileRendererLease? Lease { get; }

    internal TileGroundNativeMesh Mesh(RegionCoord region, int plane, TileGroundLod lod,
        TileGroundMesherOptions options)
    {
        if (Lease is null) return TileGroundNativeMesh.Nothing(lod);
        return TileGroundNative.Build(Lease, region, plane, lod, options,
            TileGroundSlotTable.Map(_materials, options.Slots));
    }

    public void Dispose() => Lease?.Dispose();
}
