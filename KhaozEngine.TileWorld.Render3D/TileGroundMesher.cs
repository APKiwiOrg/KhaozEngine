using System;
using System.Numerics;
using KhaozEngine.Render3D;

namespace KhaozEngine.TileWorld;

/// <summary>Knobs for <see cref="TileGroundMesher"/>.</summary>
public sealed class TileGroundMesherOptions
{
    ITileGroundSlotMap _slots = IdentitySlotMap.Instance;
    float _jitterAmplitude = TileColors.DefaultJitterAmplitude;
    float _overlayFeatherWidthMetres = 0.2f;

    /// <summary>Inward fade width for tiles marked <see cref="TileSettings.FeatherOverlay"/>. Positive finite
    /// metres, capped to half the document's tile size. The default for materials that declare no feather width.
    /// Unmarked overlays retain hard edges.</summary>
    public float OverlayFeatherWidthMetres
    {
        get => _overlayFeatherWidthMetres;
        set => _overlayFeatherWidthMetres = float.IsFinite(value) && value > 0f
            ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>Per-tile brightness jitter, plus or minus this fraction of the material colour, from 0 (which
    /// disables it) up to but not including 1. The ceiling is load-bearing: the vertex carries the jitter as a
    /// MULTIPLIER, so an amplitude of 1 or more could hand it the 0 that renders a vertex black.</summary>
    public float JitterAmplitude
    {
        get => _jitterAmplitude;
        set => _jitterAmplitude = TileGroundMesher.CheckedAmplitude(value, nameof(value));
    }

    /// <summary>True to take every corner normal from the global height lattice, false for one flat normal per
    /// triangle.</summary>
    public bool SmoothNormals { get; set; } = true;

    /// <summary>Where the material ids in the vertices come from: the slot each one occupies in the material set
    /// the mesh will be drawn with. Defaults to <see cref="IdentitySlotMap.Instance"/>, which is the stand-in for
    /// a caller that has not built a set yet.</summary>
    public ITileGroundSlotMap Slots
    {
        get => _slots;
        set => _slots = value ?? throw new ArgumentNullException(nameof(value));
    }

    // A detached copy, which is what a view builds every mesh from. A setting added above is added here too, beside
    // it, so the copy cannot silently drop it.
    internal TileGroundMesherOptions Copy() => new()
    {
        JitterAmplitude = JitterAmplitude,
        SmoothNormals = SmoothNormals,
        Slots = Slots,
        OverlayFeatherWidthMetres = OverlayFeatherWidthMetres,
    };
}

/// <summary>Builds the ground mesh of one region-plane for the tile-ground pipeline: each drawable tile cut into
/// triangles by the shared <see cref="TileTriangulation"/> (two for a plain tile or a diagonal half, four for a
/// corner cut), each tile carrying the four material slots of its corners with per-vertex weights over them, a
/// per-vertex brightness jitter, and normals read from the global lattice so neighbouring regions agree exactly
/// at their shared border. The material ids and the jitter are read from the GLOBAL tile grid, so a corner is
/// the same material at the same weight from every tile and every region that touches it.</summary>
public static class TileGroundMesher
{
    // Coarse4 is the coarsest supported ground grid, including its transition fans. Water bounds use this
    // maximum regardless of the resident LOD, so a detail promotion cannot change a water volume's floor.
    internal const int CoarsestCellSize = 4;

    /// <summary>The colour of the reserved <see cref="ITileGroundSlotMap.MissingSlot"/> layer, for a material id that no catalog defines.</summary>
    public static readonly Vector4 MissingMaterialColor = new(1f, 0f, 1f, 1f);

    /// <summary>The region-local ground mesh of one region-plane or null without a drawable tile, built on the document's thread.</summary>
    public static GltfMesh? Build(
        TileWorldDocument doc,
        TileWorldCatalogs catalogs,
        RegionCoord region,
        int plane,
        TileGroundMesherOptions? options = null)
        => Build(doc, catalogs, region, plane, TileGroundLod.Full, options);

    /// <summary>The same mesh at the requested detail.</summary>
    public static GltfMesh? Build(
        TileWorldDocument doc,
        TileWorldCatalogs catalogs,
        RegionCoord region,
        int plane,
        TileGroundLod lod,
        TileGroundMesherOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(catalogs);
        return TileGroundNative.BuildHere(doc, catalogs, region, plane, lod, options ?? new TileGroundMesherOptions())
            .Ground?.Mesh;
    }

    /// <summary>Where a region's mesh sits in the world: the corner of its lowest tile coordinates, with Y left
    /// at 0 because the mesh already carries absolute corner heights. The mesh itself is region-LOCAL and runs
    /// from 0 to +64 tiles on x but from 0 to MINUS 64 tiles on z, because world z is minus tile z
    /// (<see cref="TileWorldSpace"/>).</summary>
    public static Matrix4x4 WorldMatrix(TileWorldDocument doc, RegionCoord region)
    {
        ArgumentNullException.ThrowIfNull(doc);
        return Matrix4x4.CreateTranslation(
            TileWorldSpace.WorldX(region.OriginX, doc.TileSize),
            0f,
            TileWorldSpace.WorldZ(region.OriginZ, doc.TileSize));
    }

    /// <summary>The smooth normal at a lattice corner, from central differences over the global height lattice.
    /// Reads across region borders, so two regions meeting at this corner compute the identical normal.</summary>
    public static Vector3 CornerNormal(TileWorldDocument doc, int worldX, int worldZ, int plane)
    {
        ArgumentNullException.ThrowIfNull(doc);
        Span<short> heights = stackalloc short[9];
        TileWorldRowReader.ReadCorners(doc, new TileRect(worldX - 1, worldZ - 1, 3, 3), plane, heights);
        float hx = heights[5] * 0.01f - heights[3] * 0.01f;
        float hz = heights[7] * 0.01f - heights[1] * 0.01f;
        float span = 2f * doc.TileSize;
        // The normal is WORLD space, and hz is a difference in TILE z, which runs opposite to world z. So the
        // world-z gradient of the surface is -hz/span, and negating that for the normal leaves +hz/span: ground
        // rising toward north (-world z) tilts its normal toward +world z, which is south.
        return Vector3.Normalize(new Vector3(-hx / span, 1f, hz / span));
    }

    /// <summary>The amplitude back, or a throw outside 0 up to but not including 1, so no vertex carries the 0 that renders black.</summary>
    internal static float CheckedAmplitude(float amplitude, string parameterName) =>
        amplitude >= 0f && amplitude < 1f
            ? amplitude
            : throw new ArgumentOutOfRangeException(
                parameterName, amplitude, "the jitter amplitude runs from 0 up to but not including 1.");
}
