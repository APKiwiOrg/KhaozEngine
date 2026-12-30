using System;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.TileWorld;

/// <summary>Records the audit of a native ground mesh from its ranges: one per tile or coarse cell, with the height
/// reads the mesh of that range rests on, in the order the mesher defines them. The document is the one the mesh was
/// built from, unchanged.</summary>
internal static class TileGroundAuditReplay
{
    // The range flags of khaoz_producers.h.
    const uint Drawn = 1, South = 1, East = 2, North = 4, West = 8, Compatible = 16;
    const int TileShift = 16;
    const int Coarse = TileGroundMesher.CoarsestCellSize;

    internal static void Record(TileGroundSurfaceAudit.Builder audit, TileWorldDocument doc, RegionCoord region,
        int plane, TileGroundLod lod, ReadOnlySpan<khaoz_producers_ground_range> ranges)
    {
        int size = lod == TileGroundLod.Full ? 1 : Coarse;
        int perSide = TileRegion.Size / size;
        for (int i = 0; i < ranges.Length; i++)
        {
            khaoz_producers_ground_range range = ranges[i];
            int x = region.OriginX + i % perSide * size, z = region.OriginZ + i / perSide * size;
            int margin = size;
            if (lod == TileGroundLod.Full)
                // Feather boundary probes can inspect two neighbouring tile rings.
                margin = (doc.GetSettings(x, z, plane) & TileSettings.FeatherOverlay) != 0 ? 2 : 0;
            audit.Begin(new TileRect(x, z, size, size), checked((int)range.first), margin);
            var read = new Reader(audit, doc, plane);
            if (lod == TileGroundLod.Full)
            {
                if ((range.flags & Drawn) != 0) read.Tile(x, z, 1);
            }
            else if ((range.flags & Compatible) == 0)
                read.SplitCell(x, z, range.flags >> TileShift);
            else if ((range.flags & (South | East | North | West)) == 0)
                read.Tile(x, z, Coarse);
            else
                read.TransitionCell(x, z, range.flags);
            audit.End(checked((int)(range.first + range.count)));
        }
    }

    readonly struct Reader(TileGroundSurfaceAudit.Builder audit, TileWorldDocument doc, int plane)
    {
        void Corner(int x, int z) => audit.ReadHeight(x, z, doc.CornerHeightCm(x, z, plane));

        internal void Tile(int x, int z, int size)
        {
            Corner(x, z);
            Corner(x + size, z);
            Corner(x, z + size);
            Corner(x + size, z + size);
        }

        internal void SplitCell(int x, int z, uint drawn)
        {
            for (int i = 0; i < Coarse * Coarse; i++)
                if ((drawn & (1u << i)) != 0)
                    Tile(x + i % Coarse, z + i / Coarse, 1);
        }

        // Around the perimeter from the southwest, with every tile edge point of a marked side, then the centre.
        internal void TransitionCell(int x, int z, uint sides)
        {
            Corner(x, z);
            if ((sides & South) != 0)
                for (int step = 1; step < Coarse; step++) Corner(x + step, z);
            Corner(x + Coarse, z);
            if ((sides & East) != 0)
                for (int step = 1; step < Coarse; step++) Corner(x + Coarse, z + step);
            Corner(x + Coarse, z + Coarse);
            if ((sides & North) != 0)
                for (int step = 1; step < Coarse; step++) Corner(x + Coarse - step, z + Coarse);
            Corner(x, z + Coarse);
            if ((sides & West) != 0)
                for (int step = 1; step < Coarse; step++) Corner(x, z + Coarse - step);
            Corner(x + Coarse / 2, z + Coarse / 2);
        }
    }
}
