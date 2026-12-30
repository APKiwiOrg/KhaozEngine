using System;
using System.Collections.Generic;
using KhaozEngine.Terrain;

namespace KhaozEngine.TileWorld;

/// <summary>One background cover build of a region.</summary>
internal abstract record TileCoverJob : TileProfileBuildInput
{
    /// <summary>What the scene thread captured so that the build can also finish the cover's draw batch.</summary>
    internal GroundCoverFoliageCapture? Foliage { get; init; }

    /// <summary>The cover the region shows while this build runs.</summary>
    internal IReadOnlyList<GroundCoverInstance>? Held { get; init; }

    internal abstract IReadOnlyList<GroundCoverInstance> Build();

    /// <summary>Gives back what the job holds, whether it ran or not.</summary>
    internal virtual void Release() { }

    /// <summary>A layer edit or a loading neighbour asks for every region again, and most come out as they were.
    /// Those keep their batch, so nothing is uploaded for them.</summary>
    internal TileCoverBuildOutput Run()
    {
        IReadOnlyList<GroundCoverInstance> cover = Build();
        if (Held is { } held && SameRows(held, cover)) return new TileCoverBuildOutput(held, null) { Kept = true };
        // An empty batch draws nothing, and nothing would release a batch kept for it.
        GroundCoverFoliage? foliage = cover is GroundCoverBatch { Count: > 0 } batch ? Foliage?.Build(batch) : null;
        return new TileCoverBuildOutput(cover, foliage);
    }

    static bool SameRows(IReadOnlyList<GroundCoverInstance> held, IReadOnlyList<GroundCoverInstance> built)
    {
        if (held.Count != built.Count) return false;
        for (int i = 0; i < built.Count; i++)
            if (held[i] != built[i]) return false;
        return true;
    }
}

/// <summary>Cover read from the published world. The job holds the lease until the queue releases it.</summary>
internal sealed record TileCoverRowsInput : TileCoverJob
{
    readonly TileRendererLease _lease;
    readonly RegionCoord _region;
    readonly bool _smoothNormals;

    TileCoverRowsInput(TileRendererLease lease, RegionCoord region, bool smoothNormals)
    {
        _lease = lease;
        _region = region;
        _smoothNormals = smoothNormals;
    }

    /// <summary>Takes the region's lease on the scene thread. Null where only the managed build serves the region,
    /// which then builds from a capture as before.</summary>
    internal static TileCoverRowsInput? Take(TileWorldDocument document, TileWorldCatalogs catalogs,
        RegionCoord region, bool smoothNormals)
    {
        TileRendererLease lease = TileGroundLease.Take(document, catalogs);
        bool served = false;
        try
        {
            served = TileCoverNative.Serves(lease, region, smoothNormals);
            return served ? new TileCoverRowsInput(lease, region, smoothNormals) : null;
        }
        finally
        {
            if (!served) lease.Dispose();
        }
    }

    internal TileRendererLease Lease => _lease;

    internal override IReadOnlyList<GroundCoverInstance> Build() =>
        TileCoverNative.Build(_lease, _region, _smoothNormals);

    internal override void Release() => _lease.Dispose();
}
