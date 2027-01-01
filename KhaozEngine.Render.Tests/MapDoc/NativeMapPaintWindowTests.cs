using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed class NativeMapPaintWindowTests
{
    [Theory]
    [InlineData(1.15, true)]
    [InlineData(1.5, false)]
    public void PaintBesideFineGround_UsesTheWholeMapFeatherInsideTheWindow(double startX, bool feathers)
    {
        var document = MapDocumentFile.Load(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", "fine-paint-fade.json"));
        document.NativeResourceTransforms = [document.NativeResourceTransforms!.Single() with
        {
            Transform = document.NativeResourceTransforms!.Single().Transform with { X = startX },
        }];
        var (assets, ids) = NativeRenderAssetFixtures.TexturelessMaterials(3);
        document.NativeAssets = assets.Roots.ToList();
        using var stored = MapDocumentSource.FromDocument(document);
        var capture = MapSceneSource.Capture(stored, assets);
        Assert.True(capture.Source is not null, string.Join('\n', capture.Findings));
        var proofs = MapRenderExtentValidator.Validate(assets, [], new(new())).Proofs!;
        using var input = MapPreparedInputLease.LoadSelected(assets, [], ids, proofs, new(new())).Input!;

        ModelVertex[] narrow = Mesh(.75f, -.75f, 1, -.25f);
        ModelVertex[] whole = Mesh(-2, -3, 18, 2);
        Assert.NotEmpty(narrow);
        Assert.Equal(feathers, whole.Any(vertex => vertex.Color.X is > 0 and < 1));
        Assert.True(MemoryMarshal.AsBytes(whole.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(narrow.AsSpan())));

        ModelVertex[] Mesh(float minX, float minZ, float maxX, float maxZ)
        {
            var scope = new MapSceneScope(new(WorldFrame.Origin, new(minX, minZ), new(maxX, maxZ), null, null,
                Enum.GetValues<MapSurfaceRole>(), null, new()), new(minX, -10, minZ, maxX, 10, maxZ), MapSceneChannels.Terrain);
            var acquired = capture.Source.Acquire(scope);
            Assert.True(acquired.Witness.CompleteForScope, string.Join('\n', acquired.Findings));
            using var batch = NativeMapTerrain.Prepare(acquired.Scene!, input, new Dictionary<ushort, string> { [2] = ids[0], [3] = ids[1], [7] = ids[2] });
            var recorder = new MapDrawRecorder();
            batch.Register(new(assets.Hash, acquired.Witness.SourceGeneration, scope.Digest, "paint-window", 1), recorder);
            var focus = new MapFramePoint(WorldFrame.Origin, new(1, 2, -.5f));
            batch.Record(new(focus.Frame, focus, MapRoofMode.Auto, 2, 17, focus), recorder);
            var drawn = recorder.Snapshot();
            var mesh = new List<ModelVertex>();
            foreach (var draw in drawn.Draws)
            {
                var terrain = (MapTerrainResource)drawn.Resources.Single(row => row.Reference == draw.Resource).Payload;
                var part = terrain.BorrowMesh;
                for (int i = 0; i < part.Indices32.Length; i += 3)
                {
                    var a = WorldVertex(i);
                    var b = WorldVertex(i + 1);
                    var c = WorldVertex(i + 2);
                    if (Inside(a.Position) && Inside(b.Position) && Inside(c.Position)) mesh.AddRange([a, b, c]);
                }
                ModelVertex WorldVertex(int index)
                {
                    var v = part.Vertices[part.Indices32[index]];
                    v.Position += new Vector3(draw.Anchor.X, draw.Anchor.Y, draw.Anchor.Z);
                    v.Uv = new(Material(v.Uv.X), Material(v.Uv.Y));
                    v.Tangent = new(Material(v.Tangent.X), Material(v.Tangent.Y), v.Tangent.Z,
                        v.Tangent.W == 0 ? 0 : Material(v.Tangent.W - 1) + 1);
                    return v;
                }
                ushort Material(float slot) => terrain.Materials.Layers[(int)slot].MaterialId;
            }
            return mesh.ToArray();
        }
    }

    [Fact]
    public void PaintWithoutAPose_StaysWithItsMovedFloorInTheFinishedMesh()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");
        var document = MapDocumentFile.Load(Path.Combine(root, "paint-on-moved-floor.json"));
        var (assets, ids) = NativeRenderAssetFixtures.TexturelessMaterials(2);
        document.NativeAssets = assets.Roots.ToList();
        using var stored = MapDocumentSource.FromDocument(document);
        var captured = MapSceneSource.Capture(stored, assets);
        Assert.True(captured.Source is not null, string.Join('\n', captured.Findings));
        var proofs = MapRenderExtentValidator.Validate(assets, [], new(new())).Proofs!;
        using var input = MapPreparedInputLease.LoadSelected(assets, [], ids, proofs, new(new())).Input!;
        var materials = new Dictionary<ushort, string> { [1] = ids[0], [3] = ids[1] };
        using var whole = Draw(-32, -32, 768, 64);
        foreach (string line in File.ReadLines(Path.Combine(root, "moved-paint-windows.tsv")))
        {
            string[] fields = line.Split('\t');
            float x = float.Parse(fields[1], CultureInfo.InvariantCulture), z = float.Parse(fields[2], CultureInfo.InvariantCulture);
            using var narrow = Draw(x - .125f, z - .125f, x + .125f, z + .125f);
            string[] label = fields[0].Split('-');
            if (label[1] == "old")
            {
                Assert.Empty(Parts(narrow));
                continue;
            }
            string floor = label[0] + "-floor";
            var part = Assert.Single(Parts(narrow));
            Assert.All(part.FaceKeys, face => Assert.Equal(floor, face.OwnerId));
            Assert.Contains(part.Materials.Layers, layer => layer.MaterialId == 3);
            var expected = Assert.Single(Parts(whole), mesh => mesh.FaceKeys[0].OwnerId == floor);
            NativeMapTerrainFeatherIndexTests.AssertMeshBits(expected, part);
        }

        MapTerrainRenderBatch Draw(float minX, float minZ, float maxX, float maxZ)
        {
            var scope = new MapSceneScope(new(WorldFrame.Origin, new(minX, minZ), new(maxX, maxZ), null, null,
                Enum.GetValues<MapSurfaceRole>(), null, new(MaxPageReads: 128)),
                new(minX, -10, minZ, maxX, 10, maxZ), MapSceneChannels.Terrain);
            var acquired = captured.Source.Acquire(scope);
            Assert.True(acquired.Witness.CompleteForScope, string.Join('\n', acquired.Findings));
            return NativeMapTerrain.Prepare(acquired.Scene!, input, materials);
        }
    }

    static IEnumerable<MapTerrainResource> Parts(MapTerrainRenderBatch batch)
    {
        var recorder = new MapDrawRecorder();
        batch.Register(new("fixture", "source", "scope", "paint-window", 1), recorder);
        return recorder.Snapshot().Resources.Select(resource => (MapTerrainResource)resource.Payload);
    }

    static bool Inside(Vector3 point) => point.X is >= .75f and <= 1 && point.Z is >= -.75f and <= -.25f;
}
