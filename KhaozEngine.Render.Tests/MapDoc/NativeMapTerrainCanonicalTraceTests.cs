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
            lines.Add(prefix + FormattableString.Invariant($"\tInvalid\t{(int?)failure.Reason}\t{failure.RecordId}\t{failure.SurfaceId}\t{failure.Index}\t{failure.FieldPath}"));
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
