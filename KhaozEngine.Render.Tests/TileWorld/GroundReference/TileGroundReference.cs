using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Render3D;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>The C# calculation that the native ground mesher has to match bit for bit.</summary>
internal static partial class TileGroundReference
{
    const int Coarse4CellSize = 4;

    // Coarse4 is the coarsest supported ground grid, including its transition fans. Water bounds use this
    // maximum regardless of the resident LOD, so a detail promotion cannot change a water volume's floor.
    internal const int CoarsestCellSize = Coarse4CellSize;

    [Flags]
    enum Coarse4Transition
    {
        None = 0,
        South = 1,
        East = 2,
        North = 4,
        West = 8,
    }

    readonly record struct Coarse4CellInfo(bool Compatible, ushort Surface);
    // memoiseCorners false is the direct path, every corner answer recomputed by each tile that reads it, which
    // is what the per-build corner memo is proved bit for bit against.
    internal static GltfMesh? Build(
        TileWorldDocument doc,
        TileWorldCatalogs catalogs,
        RegionCoord region,
        int plane,
        TileGroundLod lod = TileGroundLod.Full,
        TileGroundMesherOptions? options = null,
        bool memoiseCorners = true,
        TileGroundSurfaceAudit.Builder? audit = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(catalogs);
        if (lod is not TileGroundLod.Full and not TileGroundLod.Coarse4)
            throw new ArgumentOutOfRangeException(nameof(lod));

        var context = new TileMeshContext(doc, catalogs, options ?? new TileGroundMesherOptions(), region, plane,
                                          memoiseCorners, audit);
        var mesh = new MeshAccumulator();
        if (lod == TileGroundLod.Coarse4)
        {
            AddCoarse4(mesh, context);
            return mesh.ToMesh();
        }
        for (int lz = 0; lz < TileRegion.Size; lz++)
            for (int lx = 0; lx < TileRegion.Size; lx++)
            {
                int x = context.OriginX + lx, z = context.OriginZ + lz;
                if (audit is not null)
                {
                    // Feather boundary probes can inspect two neighbouring tile rings.
                    int margin = (doc.GetSettings(x, z, plane) & TileSettings.FeatherOverlay) != 0 ? 2 : 0;
                    audit.Begin(new TileRect(x, z, 1, 1), mesh.IndexCount, margin);
                }
                if (TileGroundTriangles.IsDrawable(doc, x, z, plane)) AddTile(mesh, context, lx, lz);
                audit?.End(mesh.IndexCount);
            }
        return mesh.ToMesh();
    }

    static void AddCoarse4(MeshAccumulator mesh, in TileMeshContext context)
    {
        const int cellSize = Coarse4CellSize;
        for (int lz = 0; lz < TileRegion.Size; lz += cellSize)
            for (int lx = 0; lx < TileRegion.Size; lx += cellSize)
            {
                context.Audit?.Begin(new TileRect(context.OriginX + lx, context.OriginZ + lz, cellSize, cellSize),
                    mesh.IndexCount, cellSize);
                Coarse4CellInfo cell = ClassifyCoarse4Cell(
                    context, context.OriginX + lx, context.OriginZ + lz);
                if (cell.Compatible)
                {
                    AddCoarseCell(mesh, context, lx, lz, cellSize, Transitions(context, lx, lz, cell.Surface));
                    context.Audit?.End(mesh.IndexCount);
                    continue;
                }

                for (int dz = 0; dz < cellSize; dz++)
                    for (int dx = 0; dx < cellSize; dx++)
                    {
                        if (!TileGroundTriangles.IsDrawable(context.Doc, context.OriginX + lx + dx,
                                                            context.OriginZ + lz + dz, context.Plane))
                            continue;
                        AddTile(mesh, context, lx + dx, lz + dz);
                    }
                context.Audit?.End(mesh.IndexCount);
            }
    }

    static Coarse4Transition Transitions(in TileMeshContext c, int lx, int lz, ushort surface)
    {
        const int cellSize = Coarse4CellSize;
        int x = c.OriginX + lx;
        int z = c.OriginZ + lz;
        Coarse4Transition result = Coarse4Transition.None;
        if (lz == 0 || NeedsTransition(c, x, z - cellSize, surface)) result |= Coarse4Transition.South;
        if (lx + cellSize == TileRegion.Size || NeedsTransition(c, x + cellSize, z, surface))
            result |= Coarse4Transition.East;
        if (lz + cellSize == TileRegion.Size || NeedsTransition(c, x, z + cellSize, surface))
            result |= Coarse4Transition.North;
        if (lx == 0 || NeedsTransition(c, x - cellSize, z, surface)) result |= Coarse4Transition.West;
        return result;
    }

    static bool NeedsTransition(in TileMeshContext c, int neighbourX, int neighbourZ, ushort surface)
    {
        if (c.Doc.GetRegion(RegionCoord.Of(neighbourX, neighbourZ)) is null) return false;
        Coarse4CellInfo neighbour = ClassifyCoarse4Cell(c, neighbourX, neighbourZ);
        return !neighbour.Compatible || neighbour.Surface != surface;
    }
    static void AddTile(MeshAccumulator mesh, in TileMeshContext c, int lx, int lz)
    {
        int x = c.OriginX + lx;
        int z = c.OriginZ + lz;
        // The cut, the split and the triangles are the shared ground rule's, fed the heights this build's corner
        // memo already holds, so a headless reader of TileGroundTriangles sees exactly the triangles drawn here.
        Span<TileLatticeTriangle> triangles = stackalloc TileLatticeTriangle[TileTriangulation.MaxTriangles];
        TileGroundCell cell = TileGroundTriangles.Describe(
            c.Doc, x, z, c.Plane,
            c.Corners.HeightCm(x, z),
            c.Corners.HeightCm(x + 1, z),
            c.Corners.HeightCm(x, z + 1),
            c.Corners.HeightCm(x + 1, z + 1),
            out ushort overlay,
            triangles);

        // The overlay is a slot rather than a colour, so an id the catalogs no longer define lands on the slot
        // map's reserved slot and paints from there, the same way a dangling underlay does.
        int? overlaySlot = overlay == 0 ? null : c.Options.Slots.SlotOf(overlay);
        // The overlay material's own feather width, else the option. A width the catalog rules refuse (a catalog
        // edited in memory after its load) takes the option rather than a zero or NaN width the ramp divides by.
        float? authored = c.Catalogs.Material(overlay)?.Feather?.WidthMetres;
        float featherWidth = MathF.Min(authored is { } a && float.IsFinite(a) && a > 0f
            ? a : c.Options.OverlayFeatherWidthMetres, c.TileSize * 0.5f);
        AddCutTile(mesh, c, lx, lz, cell.Cut, overlaySlot, featherWidth, triangles[..cell.TriangleCount]);
    }
    internal static void AddTriangle(MeshAccumulator mesh, in TileMeshContext c, ModelVertex a, ModelVertex b, ModelVertex d)
    {
        if (!c.Options.SmoothNormals)
        {
            Vector3 face = FaceNormal(a.Position, b.Position, d.Position);
            a.Normal = face;
            b.Normal = face;
            d.Normal = face;
        }
        mesh.AddTriangle(a, b, d);
    }

    // The renderer culls nothing, so a face normal is flipped up rather than the winding being reversed: only the
    // explicit normal decides how the triangle lights.
    static Vector3 FaceNormal(Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 cross = Vector3.Cross(b - a, c - a);
        if (cross.LengthSquared() <= 0f) return Vector3.UnitY;
        Vector3 normal = Vector3.Normalize(cross);
        // Unreachable for well-formed ground since world z became minus tile z: TileTriangulation hands back a
        // uniform tile-space winding, negating z flips it, and the sign of Y here depends only on that winding
        // projected onto xz, never on the corner heights. Kept as the guard it is, because it is the one thing
        // standing between a future lattice or triangulation change and a region of ground lit from underneath.
        return normal.Y < 0f ? -normal : normal;
    }
    internal readonly struct TileMeshContext
    {
        internal TileMeshContext(
            TileWorldDocument doc,
            TileWorldCatalogs catalogs,
            TileGroundMesherOptions options,
            RegionCoord region,
            int plane,
            bool memoiseCorners, TileGroundSurfaceAudit.Builder? audit = null)
        {
            Doc = doc;
            Catalogs = catalogs;
            Options = options;
            OriginX = region.OriginX;
            OriginZ = region.OriginZ;
            Plane = plane;
            TileSize = doc.TileSize;
            Audit = audit;
            Corners = new TileGroundReferenceCornerCache(doc, options, region.OriginX, region.OriginZ, plane, memoiseCorners, audit);
        }

        internal TileGroundSurfaceAudit.Builder? Audit { get; }
        public TileGroundReferenceCornerCache Corners { get; }
        public TileWorldDocument Doc { get; }
        public TileWorldCatalogs Catalogs { get; }
        public TileGroundMesherOptions Options { get; }
        public int OriginX { get; }
        public int OriginZ { get; }
        public int Plane { get; }
        public float TileSize { get; }
    }
    internal sealed class MeshAccumulator
    {
        readonly List<ModelVertex> _vertices = new();
        readonly List<uint> _indices = new();

        internal int IndexCount => _indices.Count;
        public void AddTriangle(ModelVertex a, ModelVertex b, ModelVertex c)
        {
            uint first = (uint)_vertices.Count;
            _vertices.Add(a);
            _vertices.Add(b);
            _vertices.Add(c);
            _indices.Add(first);
            _indices.Add(first + 1);
            _indices.Add(first + 2);
        }
        public GltfMesh? ToMesh() =>
            _indices.Count == 0 ? null : new GltfMesh(_vertices.ToArray(), _indices.ToArray());
    }
}
