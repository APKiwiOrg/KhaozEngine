using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPlantCellEdgeTraceTests
{
    private readonly record struct Ownership(int MinX, int MinZ, bool Reverse, float X, float Z, int Dx, int Dz, bool Hit);

    [Fact]
    public void ManagedOwnershipAtEdgesProjectsTheSamePoint()
    {
        Ownership[] examples =
        [
            new(16, 16, false, 19f, 17.5f, 0, 0, true), new(16, 16, false, 19f, 17.5f, -1, 0, false),
            new(16, 16, false, 19f, 19f, 0, 0, true), new(16, 16, false, 19f, 19f, 1, -1, false),
            new(-8, -8, false, -5f, -5f, 0, 0, true), new(-8, -8, false, -5f, -5f, -1, 1, false),
            new(16, 16, true, 19f, 19f, 0, -1, true), new(16, 16, true, 19f, 19f, 0, 0, true),
            new(16, 16, true, 19f, 19f, 0, 1, false), new(32000, -32000, false, 32003f, -31997f, 0, 0, true),
            new(32000, -32000, false, 32003f, -31997f, 0, -1, false), new(-2, 0, false, 0f, 1.5f, 1, 0, true),
            new(-2, 0, false, 0f, 1.5f, -1, 0, false),
        ];
        var rows = new List<string> { "row\thits\tsha256" };
        for (int index = 0; index < examples.Length; index++)
        {
            var e = examples[index];
            var scene = new Scene(e.MinX, e.MinZ, 8, e.Reverse, "flat");
            var warm = new MapFoliageEvaluationWork();
            using var watch = warm.ObserveForTests();
            var chunk = scene.Prepare(new(0, 0));
            Assert.Equal(MapFoliageStatus.Complete, chunk.Status);
            float insideZ = MathF.Floor(e.Z) + (e.Reverse ? -0.25f : 0.25f);
            var first = MapPlantGroundTraceTests.Sample(chunk, e.X + 0.25f, insideZ);
            Assert.Equal(MapFoliageStatus.Complete, first.Status);
            Assert.Equal(1, warm.CellChecks.GetValueOrDefault(MapFoliageCellCheck.Constant));
            float x = Step(e.X, e.Dx), z = Step(e.Z, e.Dz);
            var edge = MapPlantGroundTraceTests.Sample(chunk, x, z);
            Assert.Equal(e.Hit ? 1 : 0, warm.CellHits);
            using var cold = new MapFoliageEvaluationWork { EveryCellForTests = true }.ObserveForTests();
            var exact = scene.Prepare(new(0, 0));
            Assert.Equal(Bits(first), Bits(MapPlantGroundTraceTests.Sample(exact, e.X + 0.25f, insideZ)));
            Assert.Equal(Bits(edge), Bits(MapPlantGroundTraceTests.Sample(exact, x, z)));
            rows.Add(FormattableString.Invariant($"{index}\t{warm.CellHits}\t{Bits(first, edge)}"));
        }
        MapPlantGroundTraceTests.Fixture("plant-cell-ownership.tsv", rows);
    }

    [Fact]
    public void ManagedLineScenesAgreeWithExactSelectionAtAdjacentFloats()
    {
        var rows = new List<string> { "scene\thits\tsha256" };
        foreach (var (name, x, z, originX, originZ, size) in new (string, float, float, int, int, int)[]
        {
            ("chunk-border", 8f, 8f, 0, 0, 16), ("negative-coordinates", -1f, -1f, -8, -8, 16),
            ("room-wall-line", 2.5f, 3f, 0, 0, 8), ("portal-line", 3.5f, 3f, 0, 0, 8),
            ("opening-and-link", 3f, 5f, 0, 0, 8), ("seam-line", 2f, 4f, 0, 0, 8),
            ("far-from-origin", 32000.5f, -31999.5f, 32000, -32000, 8),
            ("tiny-coordinates", 0f, 1f, -8, 0, 16),
        })
        {
            var scene = new Scene(originX, originZ, size, false, name);
            var cached = new Dictionary<MapFoliageChunkKey, MapPreparedFoliageSupport>();
            var cold = new Dictionary<MapFoliageChunkKey, MapPreparedFoliageSupport>();
            var outputs = new List<MapFoliageSurfacePoint>();
            var work = new MapFoliageEvaluationWork();
            var exactWork = new MapFoliageEvaluationWork { EveryCellForTests = true };
            using var observe = work.ObserveForTests();
            foreach (float px in Adjacent(x))
            foreach (float pz in Adjacent(z))
            {
                var key = scene.Chunk(px, pz);
                if (!cached.TryGetValue(key, out var support))
                {
                    cached.Add(key, support = scene.Prepare(key));
                    Assert.Equal(MapFoliageStatus.Complete, support.Status);
                }
                var first = MapPlantGroundTraceTests.Sample(support, px, pz);
                var second = MapPlantGroundTraceTests.Sample(support, px, pz);
                using var exact = exactWork.ObserveForTests();
                if (!cold.TryGetValue(key, out var baseline))
                {
                    cold.Add(key, baseline = scene.Prepare(key));
                    Assert.Equal(MapFoliageStatus.Complete, baseline.Status);
                }
                var expected = MapPlantGroundTraceTests.Sample(baseline, px, pz);
                Assert.Equal(Bits(expected), Bits(first));
                Assert.Equal(Bits(expected), Bits(second));
                outputs.Add(first);
            }
            Assert.True(exactWork.Selections > 0);
            Assert.Equal(name == "chunk-border", work.CellHits > 0);
            if (name != "chunk-border") Assert.Equal(2 * exactWork.Selections, work.Selections);
            rows.Add(FormattableString.Invariant($"{name}\t{work.CellHits}\t{Bits(outputs.ToArray())}"));
        }
        MapPlantGroundTraceTests.Fixture("plant-cell-lines.tsv", rows);
    }

    private static string Bits(params MapFoliageSurfacePoint[] points)
    {
        var words = new MapGroundWords();
        foreach (var point in points) MapPlantGroundTraceTests.Write(words, point);
        return words.Digest();
    }

    private static float Step(float value, int direction) => direction == 0 ? value : value == 0f
        ? MathF.ScaleB(direction, -61) : direction < 0 ? MathF.BitDecrement(value) : MathF.BitIncrement(value);

    private static float[] Adjacent(float value) => value == 0f
        ? [-MathF.ScaleB(1, -70), 0f, MathF.ScaleB(1, -70)]
        : [MathF.BitDecrement(value), value, MathF.BitIncrement(value)];

    private sealed class Scene
    {
        private const string Floor = "yard";
        private readonly MapScopedSurfaces _view;
        private readonly MapFoliageLayer _layer;

        internal Scene(int minX, int minZ, int size, bool reverse, string name)
        {
            var frame = new MapLatticeFrame(name is "negative-coordinates" or "far-from-origin" ? new(1, 2) : new(1, 1),
                new(1, 100), reverse ? MapRowDirection.NegativeZ : MapRowDirection.PositiveZ, MapHeightDatum.WorldY0);
            int scale = frame.CellUnitMetres.Denominator;
            int firstX = minX * scale, endX = (minX + size) * scale;
            int firstZ = (reverse ? -minZ - size : minZ) * scale, endZ = firstZ + size * scale;
            var set = new MapSurfaceSet();
            set.Refs.Add(new(Floor, frame, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, ""));
            for (long sz = MapPatchKey.ForCell(Floor, firstX, firstZ).SlotZ; sz <= MapPatchKey.ForCell(Floor, firstX, endZ - 1).SlotZ; sz++)
            for (long sx = MapPatchKey.ForCell(Floor, firstX, firstZ).SlotX; sx <= MapPatchKey.ForCell(Floor, endX - 1, firstZ).SlotX; sx++)
            {
                int px = checked((int)sx * 64), pz = checked((int)sz * 64);
                int x = Math.Max(firstX, px), z = Math.Max(firstZ, pz);
                int width = Math.Min(endX, px + 64) - x, depth = Math.Min(endZ, pz + 64) - z;
                var key = new MapPatchKey(Floor, sx, sz);
                var density = new ulong[(width * depth + 63) / 64];
                for (int i = 0; i < width * depth; i++) density[i / 64] |= 1UL << (i % 64);
                bool opening = name == "opening-and-link" && key == new MapPatchKey(Floor, 0, 0);
                if (opening)
                {
                    int hole = (5 - z) * width + 3 - x;
                    density[hole / 64] &= ~(1UL << (hole % 64));
                }
                var heights = Enumerable.Range(0, (width + 1) * (depth + 1))
                    .Select(i => name == "tiny-coordinates" ? 100 + x + i % (width + 1) : 100).ToArray();
                var patch = new MapSurfacePatch
                {
                    Key = key, CellMinX = x - px, CellMinZ = z - pz, Width = width, Depth = depth,
                    Heights = heights, Presence = density,
                    Cells = Enumerable.Repeat(new MapSurfaceCell(1, 0, default, 0, default, MapCellTopology.Auto),
                        width * depth).ToArray(),
                };
                set.Patches.Add(key, patch);
            }
            Decorate(set, name, frame);
            var source = new MapSpacePatchStateSource(MapScopedSurfaces.CompleteView(set), MapPatchStatus.Present);
            var scope = new MapSurfaceScope(KhaozEngine.Primitives.WorldFrame.Origin,
                new(minX - 4, minZ - 4), new(minX + size + 4, minZ + size + 4), null, null, [MapSurfaceRole.SupportFloor], null, new());
            _view = MapScopedSurfaces.Acquire(source, scope, []);
            var raster = Enumerable.Repeat((byte)255, MapFoliageChunk.ByteLength).ToArray();
            var chunks = Enumerable.Range(0, size / 8).SelectMany(z =>
                Enumerable.Range(0, size / 8).Select(x => new MapFoliageChunk(new(x, z), raster))).ToArray();
            var binding = name == "seam-line" ? new MapSupportBinding(MapSupportBindingKind.Space, null, "outside", 1f, 2f, 2f)
                : new MapSupportBinding(MapSupportBindingKind.Surface, Floor, null, null, null, null);
            _layer = new(1, "cover", binding, minX, minZ, 0.25f, size * 4, size * 4, MapRowDirection.PositiveZ,
                1, 0.5f, 1f, 1f, 0f, [new("tuft", 1f)], [], [new(1, "ground", MapFoliageMaterialKind.Ordinary)],
                new("legacy-tile", 1, 0f), false, false, 0f, 0f, [], [], [], [], chunks);
        }

        internal MapFoliageChunkKey Chunk(float x, float z) =>
            new(MapFoliageDistribution.ChunkIndex(_layer, x, true), MapFoliageDistribution.ChunkIndex(_layer, z, false));

        internal MapPreparedFoliageSupport Prepare(MapFoliageChunkKey key) => MapFoliageSupport.Prepare(_view,
            new Dictionary<string, MapPaintRegionSet>(), _view.Surfaces, _layer, key, new());

        private static void Decorate(MapSurfaceSet set, string name, MapLatticeFrame frame)
        {
            if (name is not ("room-wall-line" or "portal-line" or "opening-and-link" or "seam-line")) return;
            var key = new MapPatchKey(Floor, 0, 0);
            var patch = set.Patches[key];
            MapLatticeVertex At(int x, int z) => new(Floor, MapLatticeAddress.Corner(x, z));
            MapRecordRef Ref(string id) => new(id, key);
            var outer = Ref("outside");
            var inner = Ref("inside");
            var portal = Ref("portal");
            const int hole = 5 * 64 + 3;
            var opening = Ref("opening");
            bool hasPortal = name == "portal-line";
            bool hasLink = name == "opening-and-link";
            var link = Ref("link");
            patch.Records.Add(new MapSpaceDoc(outer.Id, MapSpaceKind.Exterior, null, null, [], [],
                hasPortal ? [new(portal, MapSide.Front)] : [], hasLink ? [link] : []));
            patch.Records.Add(new MapSpaceDoc(inner.Id, name == "room-wall-line" ? MapSpaceKind.Room : MapSpaceKind.Exterior,
                name == "room-wall-line" ? outer : null, null, [], [], hasPortal ? [new(portal, MapSide.Back)] : [],
                hasLink ? [link] : []));
            var slots = Enumerable.Range(0, 8).SelectMany(z => Enumerable.Range(0, 8).Select(x => z * 64 + x));
            if (hasPortal) slots = slots.Where(slot => slot / 64 < 3);
            patch.Records.Add(new MapSpaceFootprint("ground", outer, key, slots.ToArray(),
                new(MapBoundKind.SupportFloor, Floor, null), new(MapBoundKind.OpenTop, null, null)));
            if (hasPortal)
            {
                var far = Enumerable.Range(3, 5).SelectMany(z => Enumerable.Range(0, 8).Select(x => z * 64 + x));
                patch.Records.Add(new MapSpaceFootprint("far", inner, key, far.ToArray(),
                    new(MapBoundKind.SupportFloor, Floor, null), new(MapBoundKind.OpenTop, null, null)));
                var ends = new[] { At(3, 3), At(4, 3) };
                patch.Records.Add(new MapBoundaryChain("band", MapChainKind.SurfaceEdge, key, ends.Select(v => new MapChainVertex(v, null)).ToArray()));
                patch.Records.Add(new MapCavePortal(portal.Id, outer, inner, ends, Ref("band"), null));
            }
            if (hasLink)
            {
                patch.Records.Add(new MapHorizontalOpening(opening.Id, key, [hole]));
                patch.Records.Add(new MapVerticalLink(link.Id, inner, outer, [opening], [], []));
            }
            if (name == "room-wall-line")
                patch.Records.Add(new MapPrismDomain("prism", 1, inner, outer, "instance", "storey",
                    new(frame, [new(1, 1, 5, 3)], []), 0f, 2f));
            if (name == "seam-line")
            {
                var edge = new MapSurfaceEdgeRef(key, At(1, 4), At(3, 4));
                patch.Records.Add(new MapSurfaceSeam("seam", edge, edge, []));
            }
        }
    }
}
