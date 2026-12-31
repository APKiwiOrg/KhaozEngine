using System;
using System.Numerics;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld;

internal static partial class TileGroundReference
{
    // What every vertex of an overlay-painted triangle carries: all of its weight on slot 0, which the painted
    // triangle fills with the overlay's own material.
    static readonly Vector4 OverlayWeights = new(1f, 0f, 0f, 0f);
    static TileCornerSlots TileSlots(in TileMeshContext c, int lx, int lz)
    {
        int x = c.OriginX + lx;
        int z = c.OriginZ + lz;
        return new TileCornerSlots(
            SlotAt(c, x, z),
            SlotAt(c, x + 1, z),
            SlotAt(c, x, z + 1),
            SlotAt(c, x + 1, z + 1));
    }
    static int SlotAt(in TileMeshContext c, int cornerX, int cornerZ) => c.Corners.Slot(cornerX, cornerZ);

    // One four by four cell's compatibility and surface material. Kept pure so classification never changes
    // document state, including when the caller asks about a cell across a region boundary.
    static Coarse4CellInfo ClassifyCoarse4Cell(in TileMeshContext c, int worldX, int worldZ)
    {
        ushort firstSurface = 0;
        GroundMaterialKind? firstKind = null;
        for (int dz = 0; dz < Coarse4CellSize; dz++)
            for (int dx = 0; dx < Coarse4CellSize; dx++)
            {
                int x = worldX + dx;
                int z = worldZ + dz;
                if (!TileGroundTriangles.IsDrawable(c.Doc, x, z, c.Plane)) return default;
                if ((c.Doc.GetSettings(x, z, c.Plane) & TileSettings.Bridge) != 0) return default;

                ushort underlay = c.Doc.GetUnderlay(x, z, c.Plane);
                GroundMaterialKind kind = c.Catalogs.Material(underlay)?.Kind ?? GroundMaterialKind.Ground;
                ushort overlay = c.Doc.GetOverlay(x, z, c.Plane);
                if (overlay != 0) return default;
                TileOverlayShape shape = c.Doc.GetOverlayShape(x, z, c.Plane);
                if (shape != TileOverlayShape.Full) return default;
                ushort surface = underlay;

                if (firstSurface == 0)
                {
                    firstSurface = surface;
                    firstKind = kind;
                }
                else if (surface != firstSurface || kind != firstKind)
                {
                    return default;
                }
            }
        return new Coarse4CellInfo(true, firstSurface);
    }
    static Vector4 CornerWeights(int corner) => corner switch
    {
        1 => new Vector4(0f, 1f, 0f, 0f),
        2 => new Vector4(0f, 0f, 1f, 0f),
        3 => new Vector4(0f, 0f, 0f, 1f),
        _ => new Vector4(1f, 0f, 0f, 0f),
    };
    internal readonly struct TileCornerSlots
    {
        internal TileCornerSlots(int sw, int se, int nw, int ne)
        {
            Sw = sw;
            Se = se;
            Nw = nw;
            Ne = ne;
        }
        public int Sw { get; }
        public int Se { get; }
        public int Nw { get; }
        public int Ne { get; }
        public static TileCornerSlots Uniform(int slot) => new(slot, slot, slot, slot);
    }
}
