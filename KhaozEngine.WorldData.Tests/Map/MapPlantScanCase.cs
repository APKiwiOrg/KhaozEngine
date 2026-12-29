using System;
using System.Collections.Generic;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Terrain;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal enum MapPlantScanTheme { Plain, Area, Far, Refusals }

/// <summary>One chunk with its raster, as the native driver makes it from the same seed.</summary>
internal sealed record MapPlantScanCase(MapFoliageLayer Layer, MapFoliageChunkKey Chunk, int MaxCandidates, RectArea? Area)
{
    private static readonly float[] CellSizes = [0.25f, 0.5f, 1f, 1.5f, 0.3f, 0.1f];
    private static readonly float[] FarOrigins = [1048576f, 16777216f, 134217728f, 1073741824f];

    internal static MapPlantScanCase Make(MapPlantScanTheme theme, int index)
    {
        var dice = new MapGroundRandom(0x706c616e74UL + (ulong)theme * 0x100000001b3UL, index);
        float cell = CellSizes[dice.Below(6)];
        float originX = (dice.Below(513) - 256) * 0.25f;
        float originZ = (dice.Below(513) - 256) * 0.25f;
        if (theme == MapPlantScanTheme.Far)
        {
            float far = FarOrigins[dice.Below(4)];
            originX += dice.Chance(2) ? far : -far;
            originZ += dice.Chance(2) ? far : 0f;
        }
        int width = 1 + dice.Below(96);
        int depth = 1 + dice.Below(96);
        if (!dice.Chance(4))
        {
            width += 32;
            depth += 32;
        }
        int chunkX = dice.Chance(10) ? -1 : dice.Below(2);
        int chunkZ = dice.Chance(10) ? -1 : dice.Below(2);
        int seed = unchecked((int)(uint)dice.Next());
        int across = 3 + dice.Below(15);
        float side = 32f * cell;
        float spacing = side / across;
        int maxCandidates = 4_000_000;
        if (theme == MapPlantScanTheme.Refusals)
        {
            switch (dice.Below(9))
            {
                case 0: chunkX = dice.Chance(2) ? int.MaxValue : int.MinValue; break;
                case 1: cell = MathF.ScaleB(1f, 126); break;
                case 2: spacing = MathF.ScaleB(1f, -100); break;
            }
            int edgeCount = across + 2 + dice.Below(2);
            maxCandidates = edgeCount * edgeCount + dice.Below(3) - 1;
        }

        var resident = new List<MapFoliageChunk>();
        var unavailable = new List<MapFoliageChunkDigest>();
        var density = new byte[MapFoliageChunk.ByteLength];
        for (int z = 0; z < 3; z++)
            for (int x = 0; x < 3; x++)
            {
                int state = dice.Below(12);
                if (state < 2) continue;
                if (state == 2)
                {
                    unavailable.Add(new(new(x, z), new string('0', 64)));
                    continue;
                }
                for (int i = 0; i < density.Length; i++)
                {
                    int kind = dice.Below(4);
                    density[i] = (byte)(kind == 0 ? 0 : kind == 1 ? 255 : dice.Below(256));
                }
                resident.Add(new(new(x, z), density));
            }
        var authored = new MapFoliageLayer(1, "grass", new(MapSupportBindingKind.Surface, "floor", null, null, null, null),
            originX, originZ, cell, width, depth, MapRowDirection.PositiveZ, seed, spacing, 1f, 1f, 0f, [new("tuft", 1f)],
            [], [], new("legacy-tile", 1, 0f), false, false, 0f, 0f, [], [], [], [], resident);
        MapFoliageLayer layer = MapFoliageLayer.FromStorage(authored, unavailable, resident);

        RectArea? area = null;
        if (theme == MapPlantScanTheme.Area)
        {
            var evaluator = Evaluator(layer);
            float minX = MapFoliageRasterReads.Edge(layer, chunkX, true);
            float minZ = MapFoliageRasterReads.Edge(layer, chunkZ, false);
            var at = new GroundCoverCandidate[2];
            for (int i = 0; i < at.Length; i++)
            {
                int x = (int)(minX / spacing) + dice.Below(across + 2);
                int z = (int)(minZ / spacing) + dice.Below(across + 2);
                at[i] = evaluator.Candidate(x, z);
            }
            float left = Math.Min(at[0].WorldX, at[1].WorldX), right = Math.Max(at[0].WorldX, at[1].WorldX);
            float top = Math.Min(at[0].WorldZ, at[1].WorldZ), bottom = Math.Max(at[0].WorldZ, at[1].WorldZ);
            if (dice.Chance(6))
            {
                left += 3f * side;
                right += 3f * side;
            }
            area = new(left, top, right, bottom);
        }
        return new(layer, new(chunkX, chunkZ), maxCandidates, area);
    }

    internal static GroundCoverCandidateEvaluator Evaluator(MapFoliageLayer layer) => GroundCoverDistribution.Prepare(new()
    {
        Seed = layer.Seed,
        Spacing = layer.Spacing,
        Models = [new("tuft", 1f)],
    });
}
