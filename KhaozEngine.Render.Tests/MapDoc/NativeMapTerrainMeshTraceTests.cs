using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class NativeMapTerrainMeshTraceTests
{
    const string Fixture = "terrain-mesh-rows.tsv";

    [Fact]
    public void MeshBitsWindingAndAdmission()
    {
        var lines = new List<string>();
        for (int size = 0; size < 3; size++)
        for (int shape = 0; shape < 8; shape++)
        {
            Run(lines, size, shape, 67108864, 262144);
            if (shape is 0 or 1 or 2)
            {
                Run(lines, size, shape, 67108864, 0);
                Run(lines, size, shape, 1279, 0);
            }
        }
        string? renew = Environment.GetEnvironmentVariable("KE_MAP_TERRAIN_UPDATE");
        if (renew is not null)
            File.WriteAllText(Path.Combine(renew, Fixture), string.Join('\n', lines) + "\n");
        else
            Assert.Equal(File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", Fixture)), lines);
    }

    static void Run(List<string> lines, int size, int shape, long bytes, int faces)
    {
        var (canonical, partition) = Case(size, shape);
        var byKey = new Dictionary<MapFaceKey, MapTerrainCanonicalFace> { [canonical.Face.Key] = canonical };
        var view = MapScopedSurfaces.CompleteView(new());
        var admission = new MapSceneAdmission(new(MaxPreparedBytes: bytes, MaxPreparedFaces: faces));
        var layers = new MapTerrainMaterialSet(new ushort[] { 10, 11, 12 }.Select(id =>
            new MapTerrainLayer(id, new(id.ToString(CultureInfo.InvariantCulture), Vector4.One, 1, 0, 0, default))));
        using var entered = admission.Enter();
        using var preparation = admission.BeginPreparation();
        string prefix = FormattableString.Invariant($"{size}\t{shape}\t{bytes}\t{faces}");
        try
        {
            MapTerrainMesh.Admit([partition], byKey, admission);
            var boundaries = MapTerrainPaint.Boundaries([partition], view, admission);
            using var cache = new MapTerrainFeatherIndex.Cache(admission, boundaries);
            var work = new MapTerrainFeatherIndex.Work { FullOutlineForTests = true };
            using var fullOutline = work.ObserveForTests();
            long workspace = MapTerrainMesh.WorkspaceBytes([partition], byKey);
            admission.ReserveBytes(workspace);
            var result = MapTerrainMesh.Build([partition], byKey, canonical.Anchor, layers, boundaries, cache);
            var mesh = result.BorrowMesh;
            var rows = new StringBuilder();
            foreach (var point in mesh.Vertices)
            {
                uint[] components = [Bits(point.Position.X), Bits(point.Position.Y), Bits(point.Position.Z), Bits(point.Normal.X),
                    Bits(point.Normal.Y), Bits(point.Normal.Z), Bits(point.Color.X)];
                foreach (uint component in components) rows.Append(component.ToString("x8", CultureInfo.InvariantCulture));
                ushort under = layers.Layers[(int)point.Uv.X].MaterialId;
                ushort overlay = point.Tangent.W == 0 ? (ushort)0 : layers.Layers[(int)point.Tangent.W - 1].MaterialId;
                rows.Append(FormattableString.Invariant($"|{under}|{overlay}\n"));
            }
            foreach (uint index in mesh.Indices32) rows.Append(FormattableString.Invariant($"{index},"));
            foreach (var key in result.FaceKeys)
                rows.Append(FormattableString.Invariant($"|{key.OwnerId},{key.Patch?.SurfaceId ?? "-"},{key.Patch?.SlotX},{key.Patch?.SlotZ},{key.Primitive},{key.ParentTriangle},{key.Child},{(byte)key.Side}"));
            string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(rows.ToString())));
            lines.Add(prefix + FormattableString.Invariant($"\tOK\t{mesh.TriangleCount}\t{admission.PreparedFaces}\t{workspace}\t{admission.PeakBytes}\t{digest}\t{work.Distances}"));
        }
        catch (MapSceneCapacityException failure)
        {
            lines.Add(prefix + FormattableString.Invariant($"\tLimit\t{failure.LimitName}\t{failure.Requested}\t{failure.Allowance}\t-\t-\t-"));
        }
        catch (MapExactOverflowException)
        {
            lines.Add(prefix + "\tArithmetic\t-\t-\t-\t-\t-\t-");
        }
        catch (MapDocumentException failure)
        {
            ulong? bits = failure.ActualNumber is { } value ? BitConverter.DoubleToUInt64Bits(value) : null;
            lines.Add(prefix + FormattableString.Invariant($"\tInvalid\t{(int?)failure.Reason}\t{failure.Operation}\t{failure.FieldPath}\t{bits?.ToString(CultureInfo.InvariantCulture) ?? "-"}\t-\t-"));
        }
    }

    static (MapTerrainCanonicalFace Canonical, MapTerrainPartition Partition) Case(int size, int shape)
    {
        bool wall = shape == 2;
        var key = new MapFaceKey("mesh", wall ? null : new("mesh", -1, 2), -3 + size, 1, 2, MapSide.Front);
        var anchor = new MapSubmissionAnchor(size == 2 ? 1L << 41 : 0, 1, 0);
        int extent = 2 + size;
        MapExactPoint At(int x, int z) => new(new(anchor.X * 4 + x, 4), new(4 + x + z, 4), new(z, 4));
        var a = At(0, 0);
        var b = At(extent, 0);
        var c = wall ? b with { Y = new MapExactValue(3, 1) } : At(0, extent);
        if (shape == 5) c = a;
        if (shape == 6)
        {
            long n = 1L << 42;
            a = new(new(n, n), new(1, 1), new(0, 1));
            b = a with { X = new(n + 1, n) };
            c = a with { Z = new(1, 1) };
        }
        var polygon = shape == 3 ? new[] { c, b, a } : shape == 7 ? new[] { a, b, At(extent + 1, 1), At(extent, extent), c } : new[] { a, b, c };
        var paint = new MapPaintCoverage(key, shape == 4 ? (ushort)0 : (ushort)10,
            shape is 1 or 3 or 7 ? (ushort)11 : (ushort)0, shape is 1 or 3 or 7, shape is 1 or 7);
        var role = wall ? MapFaceRole.Wall : MapFaceRole.SupportFloor;
        Vector3 normal = wall ? Vector3.UnitZ : shape == 3 ? -Vector3.UnitY : Vector3.UnitY;
        var canonical = new MapTerrainCanonicalFace(new(key, role, 0, 1, 2, normal), new(a, b, c), paint, anchor);
        return (canonical, new(key, null, paint, polygon));
    }

    static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);
}
