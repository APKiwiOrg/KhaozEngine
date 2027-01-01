using System;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>The corner rules of the C# mesher, which the native one is compared with.</summary>
internal static class TileGroundReferenceCorners
{
    /// <summary>The visible underlay that most of the four tiles around a corner share, a tie to the lower id.</summary>
    internal static ushort Material(TileWorldDocument doc, int worldX, int worldZ, int plane)
    {
        Span<ushort> ids = stackalloc ushort[4];
        Span<int> counts = stackalloc int[4];
        int distinct = 0;
        for (int dz = -1; dz <= 0; dz++)
            for (int dx = -1; dx <= 0; dx++)
            {
                ushort underlay = VisibleUnderlay(doc, worldX + dx, worldZ + dz, plane);
                if (underlay == 0) continue;
                int at = 0;
                while (at < distinct && ids[at] != underlay) at++;
                if (at == distinct)
                {
                    ids[distinct] = underlay;
                    counts[distinct] = 0;
                    distinct++;
                }
                counts[at]++;
            }

        ushort best = 0;
        int bestCount = 0;
        for (int i = 0; i < distinct; i++)
        {
            if (counts[i] < bestCount) continue;
            if (counts[i] == bestCount && ids[i] >= best) continue;
            best = ids[i];
            bestCount = counts[i];
        }
        return best;
    }

    /// <summary>The mean brightness of the tiles that <see cref="Material"/> counts, 1 without one.</summary>
    internal static float Jitter(TileWorldDocument doc, int worldX, int worldZ, int plane, float amplitude)
    {
        float sum = 0f;
        int count = 0;
        for (int dz = -1; dz <= 0; dz++)
            for (int dx = -1; dx <= 0; dx++)
            {
                int tx = worldX + dx;
                int tz = worldZ + dz;
                if (VisibleUnderlay(doc, tx, tz, plane) == 0) continue;
                sum += TileJitter(tx, tz, plane, amplitude);
                count++;
            }
        return count == 0 ? 1f : sum / count;
    }

    static float TileJitter(int worldX, int worldZ, int plane, float amplitude)
    {
        uint h;
        unchecked
        {
            h = (uint)worldX * 73856093u ^ (uint)worldZ * 19349663u ^ (uint)plane * 83492791u;
            h ^= h >> 13;
            h *= 0x5bd1e995u;
            h ^= h >> 15;
        }
        return 1f + amplitude * ((h & 0xFFFF) / 65535f * 2f - 1f);
    }

    static ushort VisibleUnderlay(TileWorldDocument doc, int x, int z, int plane)
    {
        ushort underlay = doc.GetUnderlay(x, z, plane);
        if (underlay == 0) return 0;
        bool drawnFullOverlay = (doc.GetSettings(x, z, plane) & TileSettings.NoDraw) == 0
            && (doc.GetSettings(x, z, plane) & TileSettings.FeatherOverlay) == 0
            && doc.GetOverlay(x, z, plane) != 0
            && doc.GetOverlayShape(x, z, plane) == TileOverlayShape.Full;
        return drawnFullOverlay ? (ushort)0 : underlay;
    }
}
