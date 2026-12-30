using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Render3D;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld;

internal static partial class TileGroundReference
{
    static void AddCutTile(
        MeshAccumulator mesh,
        in TileMeshContext c,
        int lx,
        int lz,
        TileOverlayShape shape,
        int? overlaySlot,
        float featherWidth,
        ReadOnlySpan<TileLatticeTriangle> triangles)
    {
        bool feather = overlaySlot.HasValue
            && (c.Doc.GetSettings(c.OriginX + lx, c.OriginZ + lz, c.Plane) & TileSettings.FeatherOverlay) != 0;
        TileGroundReferenceBoundary? boundary = feather
            ? new TileGroundReferenceBoundary(c.Doc, c.OriginX + lx, c.OriginZ + lz, c.Plane) : null;

        // A full overlay paints every triangle, so the tile's own corner materials are never read there and the
        // four walks that find them are skipped. A cut tile always needs them, because it always keeps some
        // ground.
        TileCornerSlots slots = shape == TileOverlayShape.Full && overlaySlot.HasValue && !feather
            ? TileCornerSlots.Uniform(overlaySlot.Value)
            : TileSlots(c, lx, lz);

        LatticePoint sw = Corner(c, lx, lz, 0, 0, slots);
        LatticePoint se = Corner(c, lx, lz, 1, 0, slots);
        LatticePoint nw = Corner(c, lx, lz, 0, 1, slots);
        LatticePoint ne = Corner(c, lx, lz, 1, 1, slots);

        for (int i = 0; i < triangles.Length; i++)
        {
            TileLatticeTriangle t = triangles[i];
            int? paint = t.Overlay ? overlaySlot : null;
            if (paint.HasValue && boundary is not null)
            {
                TileGroundReferenceFeather.Add(mesh, c, boundary, paint.Value, featherWidth,
                    At(t.A, sw, se, nw, ne), At(t.B, sw, se, nw, ne), At(t.C, sw, se, nw, ne));
                continue;
            }
            AddTriangle(
                mesh,
                c,
                At(t.A, sw, se, nw, ne).ToVertex(paint),
                At(t.B, sw, se, nw, ne).ToVertex(paint),
                At(t.C, sw, se, nw, ne).ToVertex(paint));
        }
    }
    static LatticePoint At(TileLatticePoint point, in LatticePoint sw, in LatticePoint se, in LatticePoint nw, in LatticePoint ne)
    {
        TileTriangulation.Ends(point, out TileLatticePoint first, out TileLatticePoint second);
        LatticePoint a = Pick(first, sw, se, nw, ne);
        // A corner is its own pair, and taking it as it stands rather than averaging it with itself keeps every
        // copy of that corner bit-identical across the tiles and regions that share it.
        return first == second ? a : Midpoint(a, Pick(second, sw, se, nw, ne));
    }

    static LatticePoint Pick(TileLatticePoint corner, in LatticePoint sw, in LatticePoint se, in LatticePoint nw, in LatticePoint ne) =>
        corner switch
        {
            TileLatticePoint.Se => se,
            TileLatticePoint.Nw => nw,
            TileLatticePoint.Ne => ne,
            _ => sw,
        };
    static LatticePoint Corner(in TileMeshContext c, int lx, int lz, int dx, int dz, in TileCornerSlots slots)
        => CellCorner(c, lx, lz, dx, dz, dx, dz, slots);

    static void AddCoarseCell(
        MeshAccumulator mesh, in TileMeshContext c, int lx, int lz, int size, Coarse4Transition transitions)
    {
        if (transitions != Coarse4Transition.None)
        {
            AddCoarseTransitionCell(mesh, c, lx, lz, size, transitions);
            return;
        }

        TileCornerSlots slots = CoarseCellSlots(c, lx, lz, size);
        LatticePoint sw = CellCorner(c, lx, lz, 0, 0, 0, 0, slots);
        LatticePoint se = CellCorner(c, lx, lz, size, 0, 1, 0, slots);
        LatticePoint nw = CellCorner(c, lx, lz, 0, size, 0, 1, slots);
        LatticePoint ne = CellCorner(c, lx, lz, size, size, 1, 1, slots);
        short h00 = c.Corners.HeightCm(c.OriginX + lx, c.OriginZ + lz);
        short h10 = c.Corners.HeightCm(c.OriginX + lx + size, c.OriginZ + lz);
        short h01 = c.Corners.HeightCm(c.OriginX + lx, c.OriginZ + lz + size);
        short h11 = c.Corners.HeightCm(c.OriginX + lx + size, c.OriginZ + lz + size);
        if (TileTriangulation.SplitSwNe(h00, h10, h01, h11, TileOverlayShape.Full, 0))
        {
            AddTriangle(mesh, c, sw.ToVertex(null), se.ToVertex(null), ne.ToVertex(null));
            AddTriangle(mesh, c, sw.ToVertex(null), ne.ToVertex(null), nw.ToVertex(null));
        }
        else
        {
            AddTriangle(mesh, c, sw.ToVertex(null), se.ToVertex(null), nw.ToVertex(null));
            AddTriangle(mesh, c, se.ToVertex(null), ne.ToVertex(null), nw.ToVertex(null));
        }
    }

    static void AddCoarseTransitionCell(
        MeshAccumulator mesh, in TileMeshContext c, int lx, int lz, int size, Coarse4Transition transitions)
    {
        var perimeter = new List<LatticePoint>(16)
        {
            CanonicalPoint(c, lx, lz, 0, 0),
        };
        AddEdgePoints(perimeter, c, lx, lz, size, transitions, Coarse4Transition.South);
        perimeter.Add(CanonicalPoint(c, lx, lz, size, 0));
        AddEdgePoints(perimeter, c, lx, lz, size, transitions, Coarse4Transition.East);
        perimeter.Add(CanonicalPoint(c, lx, lz, size, size));
        AddEdgePoints(perimeter, c, lx, lz, size, transitions, Coarse4Transition.North);
        perimeter.Add(CanonicalPoint(c, lx, lz, 0, size));
        AddEdgePoints(perimeter, c, lx, lz, size, transitions, Coarse4Transition.West);

        LatticePoint centre = CanonicalPoint(c, lx, lz, size / 2, size / 2);
        for (int i = 0; i < perimeter.Count; i++)
            AddTriangle(mesh, c, centre.ToVertex(null), perimeter[i].ToVertex(null),
                perimeter[(i + 1) % perimeter.Count].ToVertex(null));
    }

    static void AddEdgePoints(
        List<LatticePoint> points, in TileMeshContext c, int lx, int lz, int size,
        Coarse4Transition transitions, Coarse4Transition edge)
    {
        if ((transitions & edge) == 0) return;
        for (int step = 1; step < size; step++)
        {
            (int dx, int dz) = edge switch
            {
                Coarse4Transition.South => (step, 0),
                Coarse4Transition.East => (size, step),
                Coarse4Transition.North => (size - step, size),
                _ => (0, size - step),
            };
            points.Add(CanonicalPoint(c, lx, lz, dx, dz));
        }
    }

    static TileCornerSlots CoarseCellSlots(in TileMeshContext c, int lx, int lz, int size) =>
        new(
            SlotAt(c, c.OriginX + lx, c.OriginZ + lz),
            SlotAt(c, c.OriginX + lx + size, c.OriginZ + lz),
            SlotAt(c, c.OriginX + lx, c.OriginZ + lz + size),
            SlotAt(c, c.OriginX + lx + size, c.OriginZ + lz + size));

    static LatticePoint CanonicalPoint(in TileMeshContext c, int lx, int lz, int dx, int dz)
    {
        int cx = c.OriginX + lx + dx;
        int cz = c.OriginZ + lz + dz;
        TileCornerSlots slots = TileCornerSlots.Uniform(SlotAt(c, cx, cz));
        c.Corners.Point(cx, cz, out Vector3 position, out Vector3 normal, out float jitter);
        return new LatticePoint(position, normal, slots, OverlayWeights, jitter);
    }

    static LatticePoint CellCorner(
        in TileMeshContext c, int lx, int lz, int dx, int dz, int weightX, int weightZ,
        in TileCornerSlots slots)
    {
        c.Corners.Point(c.OriginX + lx + dx, c.OriginZ + lz + dz, out Vector3 position, out Vector3 normal,
                        out float jitter);
        return new LatticePoint(position, normal, slots, CornerWeights(weightZ * 2 + weightX), jitter);
    }
    static LatticePoint Midpoint(in LatticePoint a, in LatticePoint b)
    {
        Vector3 normal = (a.Normal + b.Normal) * 0.5f;
        return new LatticePoint(
            TileGroundTriangles.MidEdgePosition(a.Position, b.Position),
            normal.LengthSquared() > 0f ? Vector3.Normalize(normal) : Vector3.UnitY,
            a.Slots,
            (a.Weights + b.Weights) * 0.5f,
            (a.Jitter + b.Jitter) * 0.5f);
    }
    internal readonly struct LatticePoint
    {
        internal LatticePoint(Vector3 position, Vector3 normal, TileCornerSlots slots, Vector4 weights, float jitter)
        {
            Position = position;
            Normal = normal;
            Slots = slots;
            Weights = weights;
            Jitter = jitter;
        }
        public Vector3 Position { get; }
        public Vector3 Normal { get; }
        public TileCornerSlots Slots { get; }
        public Vector4 Weights { get; }
        public float Jitter { get; }
        public ModelVertex ToVertex(int? overlaySlot)
        {
            TileCornerSlots slots = overlaySlot is int slot ? TileCornerSlots.Uniform(slot) : Slots;
            return new ModelVertex(
                Position,
                Normal,
                overlaySlot.HasValue ? OverlayWeights : Weights,
                new Vector2(slots.Sw, slots.Se),
                new Vector4(slots.Nw, slots.Ne, Jitter, 0f));
        }
    }
}
