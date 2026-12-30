using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed class TileInteriorNativeParityTests
{
    [Theory]
    [InlineData("storeys", 0)]
    [InlineData("walls", 3)]
    [InlineData("window-edge", 0)]
    [InlineData("large-tiles", 1)]
    [InlineData("no-rooms", 0)]
    [InlineData("unreadable", 3)]
    [InlineData("small-tiles", 1)]
    public void The_native_field_and_its_log_lines_are_the_managed_ones(string name, int lines)
    {
        Scene scene = Build(name);
        InteriorSourceResult collected = new TileWorldInteriors(scene.Document, scene.Catalogs, scene.Meshes)
            .Collect(scene.Window);
        InteriorHeightField expected =
            InteriorHeightFieldBuilder.Build(collected.Volumes, scene.Window, collected.Encoding);
        // A scene that fills no cell or logs other rows than it was built for would compare nothing.
        Assert.Equal(name != "no-rooms", expected.Texels.Span.ContainsAnyExcept((byte)0));
        Assert.Equal(lines, collected.Issues.Count);

        TileInteriorBuildOutput actual = Native(scene);

        AssertSameField(expected, actual.Field);
        Assert.Equal(collected.Issues, actual.Issues);
    }

    [Theory]
    [InlineData("ceiling-below-floor", "interior.room:")]
    [InlineData("equal-sides", "interior.room:")]
    [InlineData("placed-not-finite", "interior.roof-mesh:")]
    public void What_the_managed_collector_cannot_draw_is_left_out_with_one_line(string name, string line)
    {
        Scene twin = Build("plain");
        InteriorSourceResult collected =
            new TileWorldInteriors(twin.Document, twin.Catalogs, twin.Meshes).Collect(twin.Window);
        Scene broken = Build("plain");
        Break(broken, name);

        TileInteriorBuildOutput actual = Native(broken);

        AssertSameField(InteriorHeightFieldBuilder.Build(collected.Volumes, twin.Window, collected.Encoding),
            actual.Field);
        Assert.Empty(collected.Issues);
        Assert.StartsWith(line, Assert.Single(actual.Issues), StringComparison.Ordinal);
    }

    static TileInteriorBuildOutput Native(Scene scene)
    {
        // A reused buffer arrives full of the last field, so the call has to clear it.
        var texels = new TileInteriorTexels();
        var used = new byte[scene.Window.Cells * scene.Window.Cells * 4];
        used.AsSpan().Fill(0xff);
        texels.Keep(used);
        using TileRendererLease lease = TileGroundLease.Take(scene.Document, scene.Catalogs);
        return TileInteriorBuild.Run(new TileInteriorBuildInput(lease, scene.Meshes, scene.Window, null, texels));
    }

    static void AssertSameField(InteriorHeightField expected, InteriorHeightField? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Window, actual.Window);
        Assert.Equal(BitConverter.SingleToInt32Bits(expected.BaseY), BitConverter.SingleToInt32Bits(actual.BaseY));
        Assert.Equal(BitConverter.SingleToInt32Bits(expected.StepY), BitConverter.SingleToInt32Bits(actual.StepY));
        Assert.Equal(expected.MergedCells, actual.MergedCells);
        Assert.Equal(expected.OutOfRangeCells, actual.OutOfRangeCells);
        ReadOnlySpan<byte> want = expected.Texels.Span, got = actual.Texels.Span;
        int same = want.CommonPrefixLength(got);
        int cell = same / 4;
        Assert.True(same == want.Length && got.Length == want.Length,
            $"first difference at cell ({cell % expected.Window.Cells}, {cell / expected.Window.Cells})");
    }

    sealed record Scene(TileWorldDocument Document, TileWorldCatalogs Catalogs, Meshes Meshes, InteriorWindow Window);

    static Scene Build(string name)
    {
        var doc = new TileWorldDocument();
        // The roof that only the broken scene places has to be in the catalog from the start.
        TileWorldCatalogs catalogs = WithRoofs(TileWorldCatalogs.Greybox(), ("roof_far", "far"));
        TileObjectArchetype roof = catalogs.Archetype("roof_flat")!;
        var meshes = new Meshes();
        meshes.Add(roof.MeshRef!, Pitched(4f, 3.137f, 0.271f));
        int cells = 256;
        var focus = new Vector2(8f, -8f);
        switch (name)
        {
            case "plain":
                Indoors(doc, 4, 4, 4, 4, 0);
                Indoors(doc, 12, 4, 3, 3, 0);
                Resize(roof, 4, 4);
                doc.AddObject("roof_flat", 4, 4, 1, 0);
                break;
            case "storeys":
                doc.TileSize = 1.2f;
                Indoors(doc, 4, 4, 6, 5, 0, 1);
                Indoors(doc, 10, 4, 4, 5, 0);
                Indoors(doc, 16, 4, 3, 3, 3);
                Indoors(doc, 4, 12, 2, 2, 0, 1, 3);
                for (int x = 4; x <= 14; x++) doc.SetCornerHeightCm(x, 4 + x % 3, 0, (short)(-13 - x * 7));
                doc.SetCornerHeightCm(5, 6, 2, 512);
                Resize(roof, 8, 4);
                roof.YawOffsetDegrees = 33f;
                // One roof over two rooms of different heights, one turned and one on the top plane.
                doc.AddObject("roof_flat", 6, 4, 2, 0);
                doc.AddObject("roof_flat", 6, 4, 1, 1);
                doc.AddObject("roof_flat", 3, 3, 2, 3);
                focus = new Vector2(12f, -12f);
                break;
            case "walls":
                doc.GetOrCreateRegion(new RegionCoord(1, 0));
                Indoors(doc, 58, 4, 6, 4, 0);
                Indoors(doc, 4, 4, 5, 5, 0);
                for (int z = 4; z < 8; z++) doc.AddObject("wall", 58, z, 0, 0);
                // A wall is unsafe when the side away from it is outside, unless another wall closes that side. At the
                // region border the closing wall of the second row is in the next region.
                doc.AddObject("wall", 63, 4, 0, 0);
                doc.AddObject("wall", 63, 5, 0, 0);
                doc.AddObject("wall", 64, 5, 0, 0);
                doc.AddObject("wall", 4, 6, 0, 2);
                doc.AddObject("wall", 6, 6, 0, 2);
                doc.AddObject("diag_wall", 4, 8, 0, 0);
                doc.AddObject("wall_corner", 4, 4, 0, 3);
                Resize(roof, 8, 4);
                doc.AddObject("roof_flat", 58, 4, 1, 2);
                focus = new Vector2(36f, -8f);
                break;
            case "window-edge":
                Indoors(doc, -36, -12, 8, 6, 0);
                Indoors(doc, 20, 20, 6, 6, 0);
                Indoors(doc, -200, -12, 4, 4, 0);
                for (int x = -200; x <= -196; x++)
                    for (int z = -12; z <= -8; z++) doc.SetCornerHeightCm(x, z, 0, -500);
                // The anchor of this roof lies outside the window and its footprint reaches a room inside.
                Resize(roof, 64, 64);
                meshes.Add(roof.MeshRef!, Pitched(32f, 2.5f, 0.0313f));
                doc.GetOrCreateRegion(RegionCoord.Of(-90, -40));
                doc.AddObject("roof_flat", -90, -40, 1, 1);
                cells = 250;
                focus = Vector2.Zero;
                break;
            case "large-tiles":
                doc.TileSize = 1000f;
                Indoors(doc, 0, 0, 1, 1, 0);
                Indoors(doc, 1, 0, 1, 1, 0, 1, 2, 3);
                // The height range passes 655.35 m, so the codes need a longer step and the collector logs it.
                doc.PlaneHeight = 1000f;
                meshes.Add(roof.MeshRef!, Pitched(20f, 3f, 0.051f));
                doc.AddObject("roof_flat", 0, 0, 1, 0);
                focus = new Vector2(500f, -500f);
                break;
            case "small-tiles":
                // Half a cell is below the finest pitch that a mesh is sampled at, so its roof is unreadable.
                doc.TileSize = 0.015f;
                Indoors(doc, 4, 4, 4, 4, 0);
                doc.AddObject("roof_flat", 4, 4, 1, 0);
                focus = new Vector2(0.12f, -0.12f);
                break;
            case "no-rooms":
                doc.GetOrCreateRegion(default);
                doc.AddObject("tree", 3, 3, 0, 0);
                break;
            case "unreadable":
                Indoors(doc, 4, 4, 8, 4, 0);
                catalogs = WithRoofs(catalogs, ("roof_missing", "missing"), ("roof_blank", "blank"),
                    ("roof_refused", "refused"));
                // Only a live edit can leave a roof without a mesh key, because a catalog file has to name one.
                catalogs.Archetype("roof_blank")!.MeshRef = " ";
                meshes.Refuse("refused");
                doc.AddObject("roof_missing", 4, 4, 1, 0);
                doc.AddObject("roof_blank", 5, 4, 1, 0);
                doc.AddObject("roof_refused", 6, 4, 1, 0);
                doc.AddObject("roof_missing", 7, 4, 1, 0);
                break;
        }
        float cell = TileWorldInteriors.CellSizeFor(doc.TileSize);
        return new Scene(doc, catalogs, meshes, InteriorWindow.Centred(focus, cell, cells));
    }

    static void Break(Scene scene, string name)
    {
        TileWorldDocument doc = scene.Document;
        switch (name)
        {
            case "ceiling-below-floor":
                Indoors(doc, 8, 10, 2, 2, 0);
                for (int x = 8; x <= 10; x++)
                    for (int z = 10; z <= 12; z++) doc.SetCornerHeightCm(x, z, 1, -100);
                break;
            case "equal-sides":
                // Float32 cannot tell the two edges of one tile apart here.
                Indoors(doc, 1 << 26, 0, 1, 1, 0);
                break;
            case "placed-not-finite":
                scene.Catalogs.Archetype("roof_far")!.YawOffsetDegrees = 45f;
                var far = new Vector3(3e38f, 3f, 3e38f);
                scene.Meshes.Add("far", new ClearanceMesh([far, far, far], [0, 1, 2]));
                doc.AddObject("roof_far", 12, 4, 1, 0);
                break;
        }
    }

    static void Indoors(TileWorldDocument doc, int x, int z, int width, int height, params int[] planes)
    {
        for (int dz = 0; dz < height; dz++)
            for (int dx = 0; dx < width; dx++)
            {
                doc.GetOrCreateRegion(RegionCoord.Of(x + dx, z + dz));
                foreach (int plane in planes) doc.SetSettings(x + dx, z + dz, plane, TileSettings.Indoors);
            }
    }

    static void Resize(TileObjectArchetype archetype, int x, int z) => (archetype.SizeX, archetype.SizeZ) = (x, z);

    static TileWorldCatalogs WithRoofs(TileWorldCatalogs catalogs, params (string Id, string MeshRef)[] roofs)
    {
        IEnumerable<string> rows = roofs.Select(roof =>
            $$"""{ "id": "{{roof.Id}}", "name": "{{roof.Id}}", "meshRef": "{{roof.MeshRef}}", "isRoof": true }""");
        string json = $$"""{ "archetypes": [{{string.Join(",", rows)}}] }""";
        return TileWorldCatalogs.Merge(catalogs, TileWorldCatalogs.LoadJson(json, "parity"));
    }

    // A ridge of eight by eight quads whose heights fall between two centimetres.
    static ClearanceMesh Pitched(float half, float eaves, float slope)
    {
        var positions = new List<Vector3>();
        var indices = new List<int>();
        for (int z = 0; z <= 8; z++)
            for (int x = 0; x <= 8; x++)
                positions.Add(new Vector3(x * half / 4f - half,
                    eaves + (half - MathF.Abs(x * half / 4f - half)) * slope, z * half / 4f - half));
        for (int z = 0; z < 8; z++)
            for (int x = 0; x < 8; x++)
            {
                int at = z * 9 + x;
                indices.AddRange([at, at + 9, at + 1, at + 1, at + 9, at + 10]);
            }
        return new ClearanceMesh(positions, indices);
    }

    sealed class Meshes : ITileMeshGeometry
    {
        readonly Dictionary<string, ClearanceMesh> _meshes = new(StringComparer.Ordinal);
        readonly HashSet<string> _refused = new(StringComparer.Ordinal);

        public void Add(string meshRef, ClearanceMesh mesh) => _meshes[meshRef] = mesh;
        public void Refuse(string meshRef) => _refused.Add(meshRef);

        public bool TryLoad(string meshRef, [NotNullWhen(true)] out ClearanceMesh? mesh,
            [NotNullWhen(false)] out string? error)
        {
            if (_refused.Contains(meshRef)) throw new ArgumentException("refused by the source");
            error = _meshes.TryGetValue(meshRef, out mesh) ? null : "no such file";
            return mesh is not null;
        }
    }
}
