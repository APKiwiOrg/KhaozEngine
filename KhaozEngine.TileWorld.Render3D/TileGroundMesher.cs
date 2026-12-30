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
public static partial class TileGroundMesher
{
    // Coarse4 is the coarsest supported ground grid, including its transition fans. Water bounds use this
    // maximum regardless of the resident LOD, so a detail promotion cannot change a water volume's floor.
    internal const int CoarsestCellSize = 4;

    /// <summary>What a material id missing from the catalogs reads as, so a dangling id is visible rather than
    /// invisible: the colour the headless readers paint it, and the colour a material set fills its reserved
    /// <see cref="ITileGroundSlotMap.MissingSlot"/> layer with.</summary>
    public static readonly Vector4 MissingMaterialColor = new(1f, 0f, 1f, 1f);

    /// <summary>The ground mesh of one region-plane in region-local coordinates (draw it with
    /// <see cref="WorldMatrix"/>), or null when the region-plane has no drawable tile.</summary>
    public static GltfMesh? Build(
        TileWorldDocument doc,
        TileWorldCatalogs catalogs,
        RegionCoord region,
        int plane,
        TileGroundMesherOptions? options = null)
        => Build(doc, catalogs, region, plane, TileGroundLod.Full, options);

    /// <summary>The ground mesh of one region-plane at the requested detail, in region-local coordinates, or
    /// null when the region-plane has no drawable tile.</summary>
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
        float hx = doc.CornerHeight(worldX + 1, worldZ, plane) - doc.CornerHeight(worldX - 1, worldZ, plane);
        float hz = doc.CornerHeight(worldX, worldZ + 1, plane) - doc.CornerHeight(worldX, worldZ - 1, plane);
        float span = 2f * doc.TileSize;
        // The normal is WORLD space, and hz is a difference in TILE z, which runs opposite to world z. So the
        // world-z gradient of the surface is -hz/span, and negating that for the normal leaves +hz/span: ground
        // rising toward north (-world z) tilts its normal toward +world z, which is south.
        return Vector3.Normalize(new Vector3(-hx / span, 1f, hz / span));
    }

    /// <summary>The blended underlay colour at a lattice corner: the average of the jittered material colours of
    /// the up-to-four visible underlays that share it. Void tiles and underlays hidden by full overlays are
    /// excluded. All void blends to <see cref="TileColors.Void"/>.
    /// A <see cref="TileSettings.NoDraw"/> tile draws no ground of its own but DOES contribute its underlay here,
    /// so the ground colour stays continuous across a hole punched for an object floor.</summary>
    public static Vector4 CornerColor(
        TileWorldDocument doc,
        TileWorldCatalogs catalogs,
        int worldX,
        int worldZ,
        int plane,
        TileGroundMesherOptions options)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(catalogs);
        ArgumentNullException.ThrowIfNull(options);

        // A NoDraw tile is deliberately still counted, because its neighbours' ground would otherwise step to a
        // hard edge at the hole rather than blending across it. A drawn full overlay hides its underlay entirely,
        // so that hidden material must not tint a neighbouring exposed surface.
        Span<Vector4> sharing = stackalloc Vector4[4];
        int count = 0;
        for (int dz = -1; dz <= 0; dz++)
            for (int dx = -1; dx <= 0; dx++)
            {
                int tx = worldX + dx;
                int tz = worldZ + dz;
                ushort underlay = VisibleUnderlay(doc, tx, tz, plane);
                if (underlay == 0) continue;
                sharing[count++] = MaterialColor(catalogs, underlay) * TileColors.Jitter(tx, tz, plane, options.JitterAmplitude);
            }
        return TileColors.Blend(sharing[..count]);
    }

    /// <summary>The material's colour, or <see cref="MissingMaterialColor"/> when the catalogs do not define it.</summary>
    internal static Vector4 MaterialColor(TileWorldCatalogs catalogs, ushort id)
    {
        GroundMaterial? material = catalogs.Material(id);
        return material is null ? MissingMaterialColor : TileColors.Parse(material);
    }
}
