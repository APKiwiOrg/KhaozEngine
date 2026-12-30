using KhaozEngine.Render3D;

namespace KhaozEngine.TileWorld;

/// <summary>One completed CPU build. The mesh here is the very instance submitted for upload.
/// Surface is absent when optical capture was not requested. An opted-in null mesh has a known-empty
/// surface. Retaining Surface never retains the much larger mutable render mesh.</summary>
internal sealed record TileGroundCpuBuild(PreparedTileGround? Prepared, TileGroundSurfaceSnapshot? Surface,
    int AuditReadCount = 0)
{
    internal GltfMesh? Mesh => Prepared?.Mesh;

    /// <summary>Builds on the thread that owns <paramref name="document"/>.</summary>
    internal static TileGroundCpuBuild Build(TileWorldDocument document, TileWorldCatalogs catalogs,
        RegionCoord region, int plane, TileGroundLod lod, TileGroundMesherOptions options, bool captureOpticalSurface)
        => Finish(TileGroundNative.BuildHere(document, catalogs, region, plane, lod, options),
            captureOpticalSurface ? document : null, catalogs, region, plane, lod, options);

    /// <summary>Builds from a capture, on any thread. <paramref name="witness"/> and <paramref name="catalogs"/> are
    /// the detached copies taken with it, and a null witness leaves the optical surface out.</summary>
    internal static TileGroundCpuBuild Build(TileGroundCapture capture, TileWorldDocument? witness,
        TileWorldCatalogs catalogs, RegionCoord region, int plane, TileGroundLod lod, TileGroundMesherOptions options)
        => Finish(capture.Mesh(region, plane, lod, options), witness, catalogs, region, plane, lod, options);

    static TileGroundCpuBuild Finish(in TileGroundNativeMesh built, TileWorldDocument? witness,
        TileWorldCatalogs catalogs, RegionCoord region, int plane, TileGroundLod lod, TileGroundMesherOptions options)
    {
        if (witness is null) return new TileGroundCpuBuild(built.Ground, Surface: null);
        var audit = new TileGroundSurfaceAudit.Builder(witness, catalogs, plane, options);
        TileGroundAuditReplay.Record(audit, witness, region, plane, lod, built.Ranges);
        var surface = new TileGroundSurfaceSnapshot(witness, region, plane, lod, built.Ground?.Mesh, audit.Complete());
        return new TileGroundCpuBuild(built.Ground, surface, audit.ReadCount);
    }
}
