using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc.Scene;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class NativeMapTerrainCanonicalTraceTests
{
    const string Fixture = "terrain-canonical.tsv";

    [Fact]
    public void AcquiredFacesAndFirstRefusals()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");
        var lines = new List<string>();
        foreach (string map in new[] { "cave", "river", "rooms", "shore", "stacked" })
        {
            string folder = Path.Combine(root, "maps", map);
            var document = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
            var assets = MapAssetClosure.Load(document.NativeAssets, new MapDirectoryAssetSource(folder));
            using var whole = MapDocumentSource.FromDocument(document);
            using var tiled = MapDocumentSource.OpenTiled(Path.Combine(folder, "tiled"));
            foreach (var (form, source) in new[] { ("whole", whole), ("tiled", tiled) })
            foreach (var (window, scope) in new[] { ("full", MapScenesWindow.Full), ("border", MapScenesWindow.Border(map)) })
            {
                var scene = MapScenesWindow.Require(map, MapScenesWindow.Open(source, assets).Acquire(scope));
                long peak = Measure(lines, map, form, window, scene, 64 * 1024 * 1024, 262144);
                Measure(lines, map, form, window, scene, peak - 1, 262144);
                Measure(lines, map, form, window, scene, 64 * 1024 * 1024, 0);
            }
        }

        string? renew = Environment.GetEnvironmentVariable("KE_MAP_TERRAIN_UPDATE");
        if (renew is not null)
            File.WriteAllText(Path.Combine(renew, Fixture), string.Join('\n', lines) + "\n");
        else
            Assert.Equal(File.ReadLines(Path.Combine(root, Fixture)), lines);
    }

    [Fact]
    public void SparseWallsAndCompetingBudgets()
    {
        const string fixtureName = "terrain-canonical-directed.tsv";
        var lines = new List<string>();
        foreach (string kind in new[] { "sparse", "shallow", "two-strips", "four-strips", "unused", "one-strip", "competing",
            "disabled", "missing", "bad", "empty-wall-2", "empty-wall-64", "empty-wall-1024", "empty-flat-1024", "fractional-flat-1024" })
        {
            using var fixture = NativeSceneFixtures.Create("terrain-zero");
            var surfaces = fixture.Document.Surfaces;
            var patch = surfaces.Patches[new("ground", 0, 0)];
            bool empty = kind.StartsWith("empty-", StringComparison.Ordinal);
            bool fractional = kind == "fractional-flat-1024";
            int width = empty || fractional || kind is "sparse" or "shallow" ? 64 : 1;
            int depth = empty || kind == "sparse" ? 64 : 1;
            patch.Width = width;
            patch.Depth = depth;
            patch.Heights = new int[(width + 1) * (depth + 1)];
            patch.Cells = Enumerable.Repeat(patch.Cells[0] with { Underlay = 1 }, width * depth).ToArray();
            patch.Presence = new ulong[(width * depth + 63) / 64];
            if (!empty) patch.Presence[0] = 1;
            if (fractional)
                for (int x = 0; x < 34; x++)
                {
                    patch.SetPresent(x, 0, true);
                    patch.EdgeSubdivisions.Add(new(x, 0, MapCellEdge.North, 64));
                }
            if (empty || fractional)
                AddPatchWalls(patch, int.Parse(kind.AsSpan(kind.LastIndexOf('-') + 1), CultureInfo.InvariantCulture),
                    collapsed: fractional || kind == "empty-flat-1024", fractional);
            MapChainVertex At(int x, int? height) => new(new("ground", MapLatticeAddress.Corner(x, 0)), height);
            var low = new MapBoundaryChain("low", MapChainKind.SurfaceEdge, patch.Key, [At(0, null), At(width, null)]);
            var upper = new MapBoundaryChain("upper", MapChainKind.Authored, null, [At(0, 100), At(width, 100)]);
            var strip = new MapWallStrip("wall", new("low", patch.Key), new("upper", patch.Key), MapStripFacing.Front, 1);
            if (kind is "unused" or "one-strip")
                for (int i = 0; i < 256; i++) patch.Records.Add(upper with { Id = "unused-" + i });
            if (kind is "sparse" or "shallow" or "one-strip" or "missing" or "bad")
                patch.Records.AddRange([low, upper, strip]);
            if (kind is "two-strips" or "four-strips")
            {
                patch.Records.AddRange([low, upper]);
                int count = kind == "two-strips" ? 2 : 4;
                for (int slot = 0; slot < count; slot++)
                {
                    string chainId = "low-" + slot;
                    patch.Records.Add(low with { Id = chainId });
                    patch.Records.Add(strip with { Id = "wall-" + slot, LowerChain = new(chainId, patch.Key) });
                }
            }
            var surface = surfaces.Refs[0];
            surfaces.Refs[0] = surface with { SemanticSha256 = MapSurfaceSemantics.SurfaceDigest(surface,
                new[] { KeyValuePair.Create(patch.Key, MapSurfaceSemantics.PatchDigest(patch)) }) };
            var scope = new MapSceneScope(
                new(WorldFrame.Origin, new(-1, -65), new(65, 1), null, null, Enum.GetValues<MapSurfaceRole>(), null, new()),
                new(-1, -2, -65, 65, 5, 1), kind == "disabled" ? 0 : MapSceneChannels.Terrain);
            var scene = Assert.IsType<MapScopedScene>(NativeSceneFixtures.Open(fixture, false).Acquire(scope).Scene);
            if (kind is "missing" or "bad")
            {
                var records = scene.SurfacesForTests.Patches[patch.Key].Records;
                records.RemoveAll(record => record.Id == "low");
                if (kind == "bad") records.Add(low with { Vertices = [At(0, null), At(2, null)] });
            }

            long bytes = kind == "competing" ? 2000 : kind == "disabled" ? 512 : 64 * 1024 * 1024;
            int faces = kind == "competing" ? 0 : 262144;
            try { Measure(lines, kind, "-", "-", scene, bytes, faces); }
            catch (MapRenderAssetRefusal failure)
            {
                lines.Add(FormattableString.Invariant($"{kind}\t-\t-\t{bytes}\t{faces}\t{failure.Status}\t-\t-\t-\t-\t-"));
            }
            if (fractional) Assert.Equal("OK", lines[^1].Split('\t')[5]);
        }
        string? renew = Environment.GetEnvironmentVariable("KE_MAP_TERRAIN_UPDATE");
        if (renew is not null)
            File.WriteAllText(Path.Combine(renew, fixtureName), string.Join('\n', lines) + "\n");
        else
            Assert.Equal(File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", fixtureName)), lines);
    }

    static void AddPatchWalls(MapSurfacePatch patch, int strips, bool collapsed, bool fractional)
    {
        for (int i = 0; i < strips; i++)
        {
            string id = FormattableString.Invariant($"empty-{i}");
            var points = new[] { Vertex(2 * i), Vertex(2 * i + 1) };
            patch.Records.Add(new MapBoundaryChain(id + "-low", MapChainKind.SurfaceEdge, patch.Key, points));
            patch.Records.Add(new MapBoundaryChain(id + "-up", collapsed ? MapChainKind.SurfaceEdge : MapChainKind.Authored,
                collapsed ? patch.Key : null, collapsed ? points : points.Select(p => p with { HeightUnits = 100 }).ToArray()));
            patch.Records.Add(new MapWallStrip(id, new(id + "-low", patch.Key), new(id + "-up", patch.Key), MapStripFacing.Front, 1));
        }

        MapChainVertex Vertex(int i) => new(new(patch.Key.SurfaceId, fractional
            ? MapLatticeAddress.Create(64 * (i / 62) + i % 62 + 1, 64, 64)
            : MapLatticeAddress.Corner(i % (patch.Width + 1), i / (patch.Width + 1))), null);
    }

    static long Measure(List<string> lines, string map, string form, string window, MapScopedScene scene, long bytes, int faces)
    {
        var admission = new MapSceneAdmission(new(MaxPreparedBytes: bytes, MaxPreparedFaces: faces));
        using var admitted = admission.Enter();
        using var preparation = admission.BeginPreparation();
        string prefix = FormattableString.Invariant($"{map}\t{form}\t{window}\t{bytes}\t{faces}");
        try
        {
            admission.ReserveBytes(512);
            var canonical = NativeMapTerrain.Capture(scene, admission);
            string encoded = string.Concat(canonical.Select(face => Encode(face) + "\n"));
            string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(encoded)));
            lines.Add(prefix + FormattableString.Invariant($"\tOK\t{canonical.Count}\t{admission.PreparedFaces}\t{admission.RetainedBytes}\t{admission.PeakBytes}\t{hash}"));
        }
        catch (MapSceneCapacityException failure)
        {
            var capacity = failure.Capacity;
            lines.Add(prefix + FormattableString.Invariant($"\tLimit\t{capacity.LimitName}\t{capacity.Requested}\t{capacity.Allowance}\t{admission.PreparedFaces}\t-"));
        }
        catch (MapDocumentException failure)
        {
            lines.Add(prefix + FormattableString.Invariant($"\tInvalid\t{(int?)failure.Reason}\t{failure.RecordId ?? "-"}\t{failure.SurfaceId ?? "-"}\t{failure.Index?.ToString(CultureInfo.InvariantCulture) ?? "-"}\t{failure.FieldPath ?? "-"}"));
        }
        return admission.PeakBytes;
    }

    static string Encode(MapTerrainCanonicalFace row)
    {
        var (face, triangle, paint, anchor) = row;
        var key = face.Key;
        string patch = key.Patch is { } p ? FormattableString.Invariant($"{p.SurfaceId},{p.SlotX},{p.SlotZ}") : "-";
        return FormattableString.Invariant(
            $"{key.OwnerId}|{patch}|{key.Primitive},{key.ParentTriangle},{key.Child},{(byte)key.Side},{(byte)face.Role}|{face.A},{face.B},{face.C}|{Bits(face.Normal.X)},{Bits(face.Normal.Y)},{Bits(face.Normal.Z)}|{anchor.X},{anchor.Y},{anchor.Z}|{Point(triangle.A)};{Point(triangle.B)};{Point(triangle.C)}|{paint.Underlay},{paint.Overlay},{(paint.OverlayCovers ? 1 : 0)},{(paint.Feather ? 1 : 0)}");
    }

    static string Bits(float value) => BitConverter.SingleToUInt32Bits(value).ToString("x8", CultureInfo.InvariantCulture);

    static string Point(MapExactPoint point) => $"{Number(point.X)},{Number(point.Y)},{Number(point.Z)}";

    static string Number(MapExactValue value) => FormattableString.Invariant($"{value.Numerator}/{value.Denominator}");
}
