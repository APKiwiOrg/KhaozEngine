using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc;
using KhaozEngine.Tests.MapDoc.Scene;
using KhaozEngine.Tests.Render3D;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class NativeMapTerrainWindowTraceTests
{
    const string Fixture = "terrain-window.tsv";

    [Fact]
    public void WindowPartsAndPaletteBoundary()
    {
        var lines = new List<string>();
        for (int kind = 0; kind < 8; kind++)
        foreach (bool tiled in new[] { false, true })
        {
            var (closure, ids) = NativeRenderAssetFixtures.TexturelessMaterials(3);
            using var fixture = NativeSceneFixtures.Create(kind < 6 ? "terrain-feather" : "terrain-zero") with { Assets = closure };
            fixture.Document.NativeAssets = closure.Roots.ToList();
            var surfaces = fixture.Document.Surfaces;
            var left = surfaces.Patches[new("ground", 0, 0)];
            if (kind >= 6)
            {
                for (int slot = 1; slot < 32; slot++)
                {
                    var copy = left.Clone();
                    copy.Key = new("ground", slot, 0);
                    if (kind == 7 && slot == 31) copy.Cells[0] = copy.Cells[0] with { Underlay = 10 };
                    surfaces.Patches.Add(copy.Key, copy);
                }
            }
            else
            {
                left.CellMinX = 63;
                var right = left.Clone();
                right.Key = new("ground", 1, 0);
                right.CellMinX = 0;
                surfaces.Patches.Add(right.Key, right);
                var far = right.Clone();
                far.Key = new("ground", 3, 0);
                far.Cells[0] = far.Cells[0] with { Overlay = 0, Flags = MapCellFlags.None };
                surfaces.Patches.Add(far.Key, far);
                if (kind == 2)
                    right.Cells[0] = right.Cells[0] with { Overlay = 0, Underlay = 12, Flags = MapCellFlags.None };
                if (kind == 3)
                    left.Heights = [150, 125, 150, 125];
            }
            var surface = surfaces.Refs[0];
            surfaces.Refs[0] = surface with
            {
                SemanticSha256 = MapSurfaceSemantics.SurfaceDigest(surface, surfaces.Patches.Values.Select(
                    p => KeyValuePair.Create(p.Key, MapSurfaceSemantics.PatchDigest(p)))),
            };

            if (kind == 5)
                foreach (var (id, priority, material) in new[] { ("paint-z", 2, 11), ("paint-low", 0, 10), ("paint-a", 2, 12) })
                {
                    var paint = left.Clone();
                    paint.Key = new(id, 0, 0);
                    paint.Cells[0] = paint.Cells[0] with { Underlay = (ushort)material, Overlay = 0, Flags = MapCellFlags.None };
                    var source = surface with { Id = id, Role = MapSurfaceRole.PaintOverride, PaintTargetSurfaceId = "ground",
                        PaintPriority = priority };
                    surfaces.Patches.Add(paint.Key, paint);
                    surfaces.Refs.Add(source with { SemanticSha256 = MapSurfaceSemantics.SurfaceDigest(source,
                        new[] { KeyValuePair.Create(paint.Key, MapSurfaceSemantics.PatchDigest(paint)) }) });
                }

            float east = kind >= 6 ? 2000 : kind == 1 ? 194 : 66;
            float west = kind >= 6 ? -1 : 62;
            var scope = new MapSceneScope(
                new(WorldFrame.Origin, new(west, -2), new(east, 1), null, null, Enum.GetValues<MapSurfaceRole>(), null, new()),
                new(west, -2, -2, east, 5, 1), MapSceneChannels.Terrain);
            var acquired = NativeSceneFixtures.Open(fixture, tiled).Acquire(scope);
            Assert.True(acquired.Witness.CompleteForScope);
            var scene = Assert.IsType<MapScopedScene>(acquired.Scene);
            var proofs = MapRenderExtentValidator.Validate(closure, [], new(new())).Proofs!;
            var selected = MapPreparedInputLease.LoadSelected(closure, [], ids, proofs, new(new()));
            Assert.Equal(MapRenderAssetStatus.Complete, selected.Status);
            using var input = selected.Input!;
            var materials = ids.Select((id, index) => (id, number: (ushort)(10 + index)))
                .ToDictionary(entry => entry.number, entry => entry.id);
            var admission = new MapSceneAdmission(new());
            using var admitted = admission.Enter();
            string prefix = FormattableString.Invariant($"{kind}\t{(tiled ? "tiled" : "whole")}");
            if (kind == 4)
            {
                var failure = Assert.Throws<MapRenderAssetRefusal>(() => NativeMapTerrain.Prepare(scene, input, materials, 1));
                lines.Add(prefix + FormattableString.Invariant($"\t{failure.Status}\t-\t-\t-\t-\t-\t-\t-"));
                continue;
            }

            using var batch = NativeMapTerrain.Prepare(scene, input, materials);
            var recorder = new MapDrawRecorder();
            batch.Register(new("closure", "source", "scope", "policy", 7), recorder);
            var registered = recorder.Snapshot();
            var meshes = registered.Resources.Select(part =>
            {
                var mesh = Assert.IsType<MapTerrainResource>(part.Payload);
                return part.Reference.Key.PartId + ":" + mesh.FaceKeys.Count.ToString(CultureInfo.InvariantCulture) +
                    ":" + MeshHash(mesh) + ":" + Bounds(part.Bounds);
            });
            lines.Add(prefix + FormattableString.Invariant(
                $"\tOK\t{batch.CanonicalFaces.Count}\t{batch.Partitions.Count}\t{admission.PreparedFaces}\t{admission.PeakBytes}\t{string.Join(';', meshes)}\t{input.ClosureHash}\t{(!registered.Resources.Any() ? "-" : string.Join(';', registered.Resources.Select(part => part.PayloadDigest)))}"));
        }

        TraceOptional(lines, 22897);
        TraceOptional(lines, 22898);
        string? renew = Environment.GetEnvironmentVariable("KE_MAP_TERRAIN_UPDATE");
        if (renew is not null)
            File.WriteAllText(Path.Combine(renew, Fixture), string.Join('\n', lines) + "\n");
        else
            Assert.Equal(File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", Fixture)), lines);
    }

    static void TraceOptional(List<string> lines, long limit)
    {
        static MapExactPoint At(long x, long z, long d = 1) => new(new(x, d), new(0, 1), new(z, d));
        MapExactPoint[][] polygons = [
            [At(0, 0), At(1, 0, 25), At(0, 1, 25)],
            [At(50000000, 50000000, 5000000003), At(250000000, 50000000, 5000000007), At(50000000, 250000000, 5000000011)],
            [At(1, 0, 25), At(0, 0), At(1, -1), At(150, -1)],
        ];
        var canonical = new Dictionary<MapFaceKey, MapTerrainCanonicalFace>();
        var partitions = new List<MapTerrainPartition>();
        for (int slot = 0; slot < polygons.Length; slot++)
        {
            var key = new MapFaceKey("a", new("a", slot, 0), 0, 0, 0, MapSide.Front);
            var paint = new MapPaintCoverage(key, 10, 11, true, slot != 2);
            var polygon = polygons[slot];
            canonical.Add(key, new(new(key, MapFaceRole.SupportFloor, 0, 1, 2, System.Numerics.Vector3.UnitY),
                new(polygon[0], polygon[1], polygon[2]), paint, default));
            partitions.Add(new(key, null, paint, polygon));
        }
        var layers = new MapTerrainMaterialSet(new ushort[] { 10, 11 }.Select(id =>
            new MapTerrainLayer(id, new(id.ToString(CultureInfo.InvariantCulture), System.Numerics.Vector4.One, 1, 0, 0, default))));
        var admission = new MapSceneAdmission(new(MaxPreparedBytes: limit));
        using var entered = admission.Enter();
        using var preparation = admission.BeginPreparation();
        MapTerrainMesh.Admit(partitions, canonical, admission);
        var outlines = MapTerrainPaint.Boundaries(partitions, MapScopedSurfaces.CompleteView(new()), admission);
        using var cache = new MapTerrainFeatherIndex.Cache(admission, outlines);
        var digests = new List<string>();
        foreach (var part in partitions)
        {
            using var group = admission.BeginPreparation();
            admission.ReserveBytes(MapTerrainMesh.WorkspaceBytes([part], canonical));
            var mesh = MapTerrainMesh.Build([part], canonical, default, layers, outlines, cache);
            digests.Add(MeshHash(mesh));
            group.Complete(checked(512L + 284L * mesh.FaceKeys.Count));
        }
        lines.Add(FormattableString.Invariant($"optional\t{limit}\tOK\t-\t-\t{admission.PreparedFaces}\t{admission.PeakBytes}\t{string.Join(';', digests)}\t-\t-"));
    }

    static string Bounds(MapBox3 bounds) => string.Concat(new[] { bounds.MinX, bounds.MinY, bounds.MinZ,
        bounds.MaxX, bounds.MaxY, bounds.MaxZ }.Select(value =>
            BitConverter.DoubleToUInt64Bits(value).ToString("x16", CultureInfo.InvariantCulture)));

    static string MeshHash(MapTerrainResource resource)
    {
        var mesh = resource.BorrowMesh;
        var rows = new StringBuilder();
        foreach (var vertex in mesh.Vertices)
        {
            foreach (float value in new[] { vertex.Position.X, vertex.Position.Y, vertex.Position.Z,
                vertex.Normal.X, vertex.Normal.Y, vertex.Normal.Z, vertex.Color.X })
                rows.Append(BitConverter.SingleToUInt32Bits(value).ToString("x8", CultureInfo.InvariantCulture));
            ushort underlay = resource.Materials.Layers[(int)vertex.Uv.X].MaterialId;
            ushort overlay = vertex.Tangent.W == 0 ? (ushort)0 : resource.Materials.Layers[(int)vertex.Tangent.W - 1].MaterialId;
            rows.Append(FormattableString.Invariant($"|{underlay}|{overlay}\n"));
        }
        foreach (uint index in mesh.Indices32)
            rows.Append(FormattableString.Invariant($"{index},"));
        foreach (var key in resource.FaceKeys)
            rows.Append(FormattableString.Invariant($"|{key.OwnerId},{key.Patch?.SurfaceId ?? "-"},{key.Patch?.SlotX},{key.Patch?.SlotZ},{key.Primitive},{key.ParentTriangle},{key.Child},{(byte)key.Side}"));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(rows.ToString())));
    }
}
