using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public class TilePrefabTests
{
    static readonly TileWorldCatalogs Cat = TileWorldCatalogs.Greybox();

    static TileWorldDocument HouseWorld()
    {
        TileWorldDocument doc = TileWorldTestData.FlatWorld(4, new RegionCoord(0, 0), new RegionCoord(1, 0), new RegionCoord(0, 1), new RegionCoord(1, 1));
        for (int x = 10; x < 13; x++) for (int z = 10; z < 12; z++) doc.SetOverlay(x, z, 0, 5);
        doc.SetOverlayShape(10, 10, 0, TileOverlayShape.DiagonalHalf);
        doc.SetOverlayRotation(10, 10, 0, 1);
        doc.SetSettings(11, 11, 0, TileSettings.Indoors);
        doc.SetCornerHeightCm(10, 10, 0, 100);
        doc.SetCornerHeightCm(13, 12, 0, 300);
        doc.AddObject("wall", 10, 10, 0, 0);
        doc.AddObject("rock_large", 11, 10, 0, 0);
        doc.SetMarker("door", 12, 10, 0);
        doc.SetUnderlay(10, 10, 1, 5);
        return doc;
    }

    [Fact]
    public void Extract_captures_layers_relative_heights_objects_and_markers()
    {
        TileWorldDocument doc = HouseWorld();
        TilePrefab p = TilePrefabs.Extract(doc, Cat, new TileRect(10, 10, 3, 2), 0, 2, name: "house");
        Assert.Equal((3, 2, 2), (p.Width, p.Height, p.PlaneCount));
        Assert.Equal(5, p.Planes[0]!.Overlay![0]);
        Assert.Equal((byte)TileOverlayShape.DiagonalHalf, p.Planes[0]!.OverlayShape![0]);
        Assert.Equal((byte)TileSettings.Indoors, p.Planes[0]!.Settings![1 * 3 + 1]);
        Assert.Equal(0, p.Planes[0]!.HeightsRelative![0]);
        Assert.Equal(200, p.Planes[0]!.HeightsRelative![2 * 4 + 3]);
        Assert.Equal(2, p.Objects.Count);
        Assert.Contains(p.Objects, o => o.ArchetypeId == "rock_large" && o.X == 1 && o.Z == 0);
        Assert.Single(p.Markers);
        Assert.Equal(5, p.Planes[1]!.Underlay![0]);
    }

    [Fact]
    public void Extract_can_leave_an_unauthored_upper_plane_derived_at_its_destination()
    {
        TileWorldDocument source = TileWorldTestData.FlatWorld(2, new RegionCoord(0, 0));
        source.SetUnderlay(10, 10, 1, 5);
        TilePrefab p = TilePrefabs.Extract(source, Cat, new TileRect(10, 10, 2, 2), 0, 2,
            includeDerivedHeights: false);
        Assert.Null(p.Planes[1]!.HeightsRelative);

        TileWorldDocument destination = TileWorldTestData.FlatWorld(2, new RegionCoord(0, 0));
        destination.SetCornerHeightCm(30, 30, 0, 175);
        destination.SetCornerHeightCm(32, 32, 0, -60);
        TilePrefabs.Place(destination, p, 30, 30, 0, 0);

        Assert.Null(destination.GetRegion(new RegionCoord(0, 0))!.Plane(1).Heights);
        Assert.Equal(175 + destination.PlaneHeightCm, destination.CornerHeightCm(30, 30, 1));
        Assert.Equal(-60 + destination.PlaneHeightCm, destination.CornerHeightCm(32, 32, 1));
    }

    [Fact]
    public void Extract_preserves_an_authored_upper_plane_that_matches_its_derivation()
    {
        TileWorldDocument source = TileWorldTestData.FlatWorld(2, new RegionCoord(0, 0));
        source.SetUnderlay(10, 10, 1, 5);
        source.SetCornerHeightCm(10, 10, 1, (short)source.PlaneHeightCm);
        TilePrefab p = TilePrefabs.Extract(source, Cat, new TileRect(10, 10, 2, 2), 0, 2,
            includeDerivedHeights: false);
        Assert.NotNull(p.Planes[1]!.HeightsRelative);

        TileWorldDocument destination = TileWorldTestData.FlatWorld(2, new RegionCoord(0, 0));
        destination.SetCornerHeightCm(30, 30, 0, 175);
        destination.SetCornerHeightCm(32, 32, 0, -60);
        TilePrefabs.Place(destination, p, 30, 30, 0, 0);

        Assert.NotNull(destination.GetRegion(new RegionCoord(0, 0))!.Plane(1).Heights);
        Assert.Equal(175 + source.PlaneHeightCm, destination.CornerHeightCm(30, 30, 1));
        Assert.Equal(175 + source.PlaneHeightCm, destination.CornerHeightCm(32, 32, 1));
    }

    [Fact]
    public void A_rotated_prefab_refuses_an_object_anchor_that_would_wrap()
    {
        var prefab = new TilePrefab { Name = "wide", Width = 2, Height = 1, PlaneCount = 1, Planes = [null] };
        prefab.Objects.Add(new TilePrefabObject { ArchetypeId = "crate", X = 1, SizeX = int.MinValue });

        var error = Assert.Throws<TileWorldException>(() => TilePrefabs.Rotate(prefab, 1));

        Assert.Equal(TileWorldRefusal.PrefabObjectOutsideBounds, error.Reason);
        Assert.Equal("wide", error.PrefabName);
        Assert.Equal("crate", error.ArchetypeId);
        Assert.Equal(new TileCoord(1, 0, 0), error.Tile);
    }

    [Fact]
    public void Rotate_once_clockwise_moves_north_to_east()
    {
        TilePrefab p = TilePrefabs.Extract(HouseWorld(), Cat, new TileRect(10, 10, 3, 2), 0, 1);
        TilePrefab r = TilePrefabs.Rotate(p, 1);
        Assert.Equal((2, 3), (r.Width, r.Height));
        TilePrefabObject rock = r.Objects.First(o => o.ArchetypeId == "rock_large");
        Assert.Equal((0, 0), (rock.X, rock.Z));
        TilePrefabObject wall = r.Objects.First(o => o.ArchetypeId == "wall");
        Assert.Equal((0, 2, 1), (wall.X, wall.Z, wall.Rotation));
        Assert.Equal(2, r.Planes[0]!.OverlayRotation![0 * 2 + 0 + 2 * 2]);
        // The rotated SW corner came from the old (3, 0) corner at relative -100, so re-basing lifts every corner by 100.
        Assert.Equal(300 - 100 + 100, r.Planes[0]!.HeightsRelative![0 * 3 + 2]);
        Assert.Equal(0, r.Planes[0]!.HeightsRelative![0]);
        TilePrefabMarker door = r.Markers.Single();
        Assert.Equal((0, 0), (door.X, door.Z));
    }

    [Fact]
    public void Rotating_bumps_overlay_rotation_even_when_the_layer_was_trimmed()
    {
        TileWorldDocument doc = TileWorldTestData.FlatWorld(2, new RegionCoord(0, 0));
        for (int x = 4; x < 6; x++)
            for (int z = 4; z < 6; z++)
            {
                doc.SetOverlay(x, z, 0, 6);
                doc.SetOverlayShape(x, z, 0, TileOverlayShape.DiagonalHalf);
            }
        TilePrefab p = TilePrefabs.Extract(doc, Cat, new TileRect(4, 4, 2, 2), 0, 1);
        Assert.Null(p.Planes[0]!.OverlayRotation);
        TilePrefab r = TilePrefabs.Rotate(p, 1);
        Assert.NotNull(r.Planes[0]!.OverlayRotation);
        for (int i = 0; i < r.Planes[0]!.Overlay!.Length; i++)
            Assert.Equal(r.Planes[0]!.Overlay![i] != 0 ? 1 : 0, r.Planes[0]!.OverlayRotation![i]);
    }

    [Fact]
    public void Rotating_four_times_is_the_identity()
    {
        TilePrefab p = TilePrefabs.Extract(HouseWorld(), Cat, new TileRect(10, 10, 3, 2), 0, 2);
        TilePrefab r = TilePrefabs.Rotate(TilePrefabs.Rotate(TilePrefabs.Rotate(TilePrefabs.Rotate(p, 1), 1), 1), 1);
        Assert.Equal(p.Planes[0]!.Overlay, r.Planes[0]!.Overlay);
        Assert.Equal(p.Planes[0]!.HeightsRelative, r.Planes[0]!.HeightsRelative);
        Assert.Equal(p.Planes[1]!.HeightsRelative, r.Planes[1]!.HeightsRelative);
        Assert.Equal(p.Objects.Select(o => (o.X, o.Z, o.Rotation)), r.Objects.Select(o => (o.X, o.Z, o.Rotation)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Place_then_extract_round_trips_under_every_rotation(int rotation)
    {
        TileWorldDocument doc = HouseWorld();
        TilePrefab p = TilePrefabs.Extract(doc, Cat, new TileRect(10, 10, 3, 2), 0, 2);
        doc.SetCornerHeightCm(40, 40, 0, 50);
        TileRect touched = TilePrefabs.Place(doc, p, 40, 40, 0, rotation);
        TilePrefab expected = TilePrefabs.Rotate(p, rotation);
        TilePrefab back = TilePrefabs.Extract(doc, Cat, new TileRect(40, 40, expected.Width, expected.Height), 0, 2);
        Assert.Equal(expected.Planes[0]!.Overlay, back.Planes[0]!.Overlay);
        Assert.Equal(expected.Planes[0]!.OverlayShape, back.Planes[0]!.OverlayShape);
        Assert.Equal(expected.Planes[0]!.OverlayRotation, back.Planes[0]!.OverlayRotation);
        Assert.Equal(expected.Planes[0]!.Settings, back.Planes[0]!.Settings);
        Assert.Equal(expected.Planes[0]!.HeightsRelative, back.Planes[0]!.HeightsRelative);
        Assert.Equal(expected.Planes[1]!.Underlay, back.Planes[1]!.Underlay);
        Assert.Equal(expected.Objects.Select(o => (o.ArchetypeId, o.X, o.Z, o.Plane, o.Rotation)).OrderBy(t => t),
                     back.Objects.Select(o => (o.ArchetypeId, o.X, o.Z, o.Plane, o.Rotation)).OrderBy(t => t));
        // The datum invariant: the prefab's SW corner lands on the target's existing ground under every rotation,
        // and the re-base moves every plane by the same shift, so plane 1 keeps its lift above plane 0.
        Assert.Equal(50, doc.CornerHeightCm(40, 40, 0));
        Assert.Equal(50 + doc.PlaneHeightCm, doc.CornerHeightCm(40, 40, 1));
        Assert.True(touched.Contains(39, 39));
        Assert.True(touched.Contains(40 + expected.Width, 40 + expected.Height));
        Assert.All(doc.AllObjects().Where(o => o.X >= 40), o => Assert.True(o.Id > 2));
    }

    [Fact]
    public void Place_into_a_missing_region_throws_before_writing()
    {
        TileWorldDocument doc = HouseWorld();
        TilePrefab p = TilePrefabs.Extract(doc, Cat, new TileRect(10, 10, 3, 2), 0, 1);
        var ex = Assert.Throws<TileWorldException>(() => TilePrefabs.Place(doc, p, 126, 5, 0, 0));
        Assert.Equal(TileWorldRefusal.RegionMissing, ex.Reason);
        Assert.Equal(new RegionCoord(2, 0), ex.Region);
        Assert.Equal(128, ex.TileX);
        Assert.Equal(5, ex.TileZ);
        Assert.Equal(1, doc.GetUnderlay(126, 5, 0));
        Assert.Equal(0, doc.GetOverlay(126, 5, 0));
    }

    [Fact]
    public void Place_at_the_edge_of_the_authored_world_skips_the_far_corners_and_still_stamps_the_tiles()
    {
        TilePrefab p = TilePrefabs.Extract(HouseWorld(), Cat, new TileRect(10, 10, 3, 2), 0, 1, name: "house");
        // One region only, so the stamp's east corner column at x = 64 falls in a region that does not exist.
        TileWorldDocument doc = TileWorldTestData.FlatWorld(4, new RegionCoord(0, 0));
        TilePrefabs.Place(doc, p, 61, 10, 0, 0);
        Assert.Equal(5, doc.GetOverlay(61, 10, 0));
        Assert.Equal(5, doc.GetOverlay(63, 11, 0));
        Assert.Equal(TileOverlayShape.DiagonalHalf, doc.GetOverlayShape(61, 10, 0));
        Assert.Equal(TileSettings.Indoors, doc.GetSettings(62, 11, 0));
        // The dropped corner is edge-extended from the last authored column, which is the value it would have
        // read whatever the stamp wrote there.
        Assert.Equal(doc.CornerHeightCm(63, 10, 0), doc.CornerHeightCm(64, 10, 0));
        Assert.Equal(0, doc.CornerHeightCm(61, 10, 0));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_prefab_with_an_object_on_a_plane_it_does_not_have_is_refused(bool fromFile)
    {
        using var tmp = new TempDir();
        string? source = fromFile ? tmp.Sub("bad-object-plane.json") : null;
        TileWorldDocument doc = HouseWorld();
        TilePrefab p = TilePrefabs.Extract(doc, Cat, new TileRect(10, 10, 3, 2), 0, 1, name: "house");
        p.Objects[0].Plane = -1;
        TileWorldException ex = Assert.Throws<TileWorldException>(() => AdmitPrefab(p, doc, source));
        Assert.Equal(TileWorldRefusal.PrefabObjectPlaneOutsideRange, ex.Reason);
        Assert.Equal("house", ex.PrefabName);
        Assert.Equal(source, ex.SourceName);
        Assert.Equal("wall", ex.ArchetypeId);
        Assert.Equal(-1, ex.Plane);
        Assert.Equal(1, ex.PlaneCount);
        Assert.Equal(new TileCoord(0, 0, -1), ex.Tile);
        // Nothing was written: the layers go down before the first object is placed, so a plane caught late
        // would have torn the stamp.
        Assert.Equal(0, doc.GetOverlay(40, 40, 0));
        Assert.Equal(TileOverlayShape.Full, doc.GetOverlayShape(40, 40, 0));

        p.Objects[0].Plane = 0;
        AdmitPrefab(p, doc, source);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_prefab_with_a_marker_on_a_plane_it_does_not_have_is_refused(bool fromFile)
    {
        using var tmp = new TempDir();
        string? source = fromFile ? tmp.Sub("bad-plane.json") : null;
        TileWorldDocument doc = HouseWorld();
        TilePrefab p = TilePrefabs.Extract(doc, Cat, new TileRect(10, 10, 3, 2), 0, 1, name: "house");
        p.Markers[0].Plane = 4;
        TileWorldException ex = Assert.Throws<TileWorldException>(() => AdmitPrefab(p, doc, source));
        Assert.Equal(TileWorldRefusal.PrefabMarkerPlaneOutsideRange, ex.Reason);
        Assert.Equal("house", ex.PrefabName);
        Assert.Equal(source, ex.SourceName);
        Assert.Equal("door", ex.MarkerName);
        Assert.Equal(4, ex.Plane);
        Assert.Equal(1, ex.PlaneCount);
        Assert.Equal(new TileCoord(2, 0, 4), ex.Tile);
        Assert.Equal(0, doc.GetOverlay(40, 40, 0));
        Assert.DoesNotContain(doc.AllObjects(), o => o.X >= 40);

        p.Markers[0].Plane = 0;
        AdmitPrefab(p, doc, source);
    }

    [Fact]
    public void Prefab_file_round_trips()
    {
        using var tmp = new TempDir();
        TilePrefab p = TilePrefabs.Extract(HouseWorld(), Cat, new TileRect(10, 10, 3, 2), 0, 2, name: "house");
        TilePrefabFile.Save(p, tmp.Sub("house.json"));
        byte[] first = File.ReadAllBytes(tmp.Sub("house.json"));
        Assert.Contains((byte)'\n', first);
        Assert.DoesNotContain((byte)'\r', first);
        TilePrefab back = TilePrefabFile.Load(tmp.Sub("house.json"));
        Assert.Equal("house", back.Name);
        Assert.Equal(p.Planes[0]!.HeightsRelative, back.Planes[0]!.HeightsRelative);
        Assert.Equal(p.Objects.Count, back.Objects.Count);
        TilePrefabObject rock = back.Objects.First(o => o.ArchetypeId == "rock_large");
        Assert.Equal((2, 2), (rock.SizeX, rock.SizeZ));
        Assert.Null(back.Planes[1]!.Overlay);
        TilePrefabFile.Save(back, tmp.Sub("house.json"));
        Assert.Equal(first, File.ReadAllBytes(tmp.Sub("house.json")));
    }

    [Theory]
    [InlineData("heights", 11, 12, false)]
    [InlineData("underlay", 5, 6, false)]
    [InlineData("overlay", 5, 6, false)]
    [InlineData("overlayShape", 5, 6, false)]
    [InlineData("overlayRotation", 5, 6, false)]
    [InlineData("settings", 5, 6, false)]
    [InlineData("heights", 11, 12, true)]
    [InlineData("underlay", 5, 6, true)]
    [InlineData("underlay", 7, 6, true)]
    public void Stamps_and_turns_reject_layers_that_do_not_match_the_prefab_size(string layer, int actual, int expected, bool turnOnly)
    {
        TileWorldDocument doc = HouseWorld();
        TilePrefab p = TilePrefabs.Extract(doc, Cat, new TileRect(10, 10, 3, 2), 0, 1, name: "house");
        SetLayer(p.Planes[0]!, layer, actual);
        void Admit()
        {
            if (turnOnly) TilePrefabs.Rotate(p, 1);
            else TilePrefabs.Place(doc, p, 40, 40, 0, 1);
        }

        TileWorldException ex = Assert.Throws<TileWorldException>(Admit);
        Assert.Equal(TileWorldRefusal.PrefabLayerCountMismatch, ex.Reason);
        Assert.Equal("house", ex.PrefabName);
        Assert.Null(ex.SourceName);
        Assert.Equal(0, ex.Plane);
        Assert.Equal(layer, ex.LayerName);
        Assert.Equal(actual, ex.ActualCount);
        Assert.Equal(expected, ex.ExpectedCount);
        Assert.Equal(3, ex.Width);
        Assert.Equal(2, ex.Height);
        Assert.Equal(0, doc.GetOverlay(40, 40, 0));

        SetLayer(p.Planes[0]!, layer, expected);
        Admit();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Loading_a_prefab_with_an_object_or_marker_outside_its_footprint_throws(bool marker)
    {
        using var tmp = new TempDir();
        string source = tmp.Sub("bad.json");
        TilePrefab p = TilePrefabs.Extract(HouseWorld(), Cat, new TileRect(10, 10, 3, 2), 0, 1, name: "house");
        TilePrefabFile.Save(p, source);
        var json = JsonNode.Parse(File.ReadAllText(source))!;
        json[marker ? "markers" : "objects"]![0]!["x"] = 7;
        File.WriteAllText(source, json.ToJsonString());
        TileWorldException ex = Assert.Throws<TileWorldException>(() => TilePrefabFile.Load(source));
        Assert.Equal(marker ? TileWorldRefusal.PrefabMarkerOutsideBounds : TileWorldRefusal.PrefabObjectOutsideBounds, ex.Reason);
        Assert.Equal("house", ex.PrefabName);
        Assert.Equal(source, ex.SourceName);
        if (marker) Assert.Equal("door", ex.MarkerName);
        else Assert.Equal("wall", ex.ArchetypeId);
        Assert.Equal(new TileCoord(7, 0, 0), ex.Tile);
        Assert.Equal(3, ex.Width);
        Assert.Equal(2, ex.Height);

        TilePrefabFile.Save(p, source);
        Assert.Equal("house", TilePrefabFile.Load(source).Name);
    }

    [Theory]
    [InlineData("place", 0, 2)]
    [InlineData("place", 3, 0)]
    [InlineData("file", 0, 2)]
    [InlineData("file", 3, 0)]
    [InlineData("turn", int.MinValue, 2)]
    [InlineData("turn", 3, 0)]
    public void Prefab_admission_and_turns_require_positive_dimensions(string operation, int width, int height)
    {
        using var tmp = new TempDir();
        string? source = operation == "file" ? tmp.Sub("size.json") : null;
        TileWorldDocument doc = HouseWorld();
        var p = new TilePrefab { Name = "house", Width = width, Height = height, PlaneCount = 1, Planes = { null } };
        void Admit()
        {
            if (operation == "turn") TilePrefabs.Rotate(p, 1);
            else AdmitPrefab(p, doc, source);
        }

        TileWorldException ex = Assert.Throws<TileWorldException>(Admit);
        Assert.Equal(TileWorldRefusal.PrefabSizeNonPositive, ex.Reason);
        Assert.Equal("house", ex.PrefabName);
        Assert.Equal(source, ex.SourceName);
        Assert.Equal(width, ex.Width);
        Assert.Equal(height, ex.Height);
        if (operation == "turn")
        {
            TilePrefab copy = TilePrefabs.Rotate(p, 0);
            Assert.Equal((width, height), (copy.Width, copy.Height));
        }

        p.Width = 3;
        p.Height = 2;
        Admit();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Prefab_plane_lists_must_match_the_declared_count_through_both_admission_doors(bool fromFile)
    {
        using var tmp = new TempDir();
        string? source = fromFile ? tmp.Sub("plane-count.json") : null;
        TileWorldDocument doc = HouseWorld();
        var p = new TilePrefab { Name = "house", Width = 3, Height = 2, PlaneCount = 2, Planes = { null } };
        TileWorldException ex = Assert.Throws<TileWorldException>(() => AdmitPrefab(p, doc, source));
        Assert.Equal(TileWorldRefusal.PrefabPlaneCountMismatch, ex.Reason);
        Assert.Equal("house", ex.PrefabName);
        Assert.Equal(source, ex.SourceName);
        Assert.Equal(1, ex.ActualPlaneCount);
        Assert.Equal(2, ex.ExpectedPlaneCount);

        p.Planes.Add(null);
        AdmitPrefab(p, doc, source);
    }

    [Fact]
    public void A_prefab_file_requires_a_positive_plane_count()
    {
        using var tmp = new TempDir();
        string source = tmp.Sub("no-planes.json");
        File.WriteAllText(source, """{"name":"house","width":3,"height":2,"planeCount":0,"planes":[]}""");
        TileWorldException ex = Assert.Throws<TileWorldException>(() => TilePrefabFile.Load(source));
        Assert.Equal(TileWorldRefusal.PrefabPlaneCountNonPositive, ex.Reason);
        Assert.Equal("house", ex.PrefabName);
        Assert.Equal(source, ex.SourceName);
        Assert.Equal(0, ex.PlaneCount);

        var p = new TilePrefab { Name = "house", Width = 3, Height = 2, PlaneCount = 1, Planes = [null] };
        TilePrefabFile.Save(p, source);
        Assert.Equal(1, TilePrefabFile.Load(source).PlaneCount);
    }

    [Fact]
    public void A_null_prefab_file_keeps_its_source_name()
    {
        using var tmp = new TempDir();
        string source = tmp.Sub("empty.json");
        File.WriteAllText(source, "null");
        TileWorldException ex = Assert.Throws<TileWorldException>(() => TilePrefabFile.Load(source));
        Assert.Equal(TileWorldRefusal.PrefabEmpty, ex.Reason);
        Assert.Equal(source, ex.SourceName);
        Assert.Null(ex.PrefabName);

        TilePrefabFile.Save(new TilePrefab { Width = 1, Height = 1, PlaneCount = 1, Planes = { null } }, source);
        Assert.Equal(1, TilePrefabFile.Load(source).Width);
    }

    [Theory]
    [InlineData("{", "$")]
    [InlineData("{\"name\":\"house\",\"width\":\"bad\",\"height\":2,\"planeCount\":1,\"planes\":[null]}", "$.width")]
    public void Malformed_prefab_json_keeps_the_source_parser_path_and_cause(string json, string field)
    {
        using var tmp = new TempDir();
        string source = tmp.Sub("malformed.json");
        File.WriteAllText(source, json);
        TileWorldException ex = Assert.Throws<TileWorldException>(() => TilePrefabFile.Load(source));
        Assert.Equal(TileWorldRefusal.PrefabJsonMalformed, ex.Reason);
        Assert.Equal(source, ex.SourceName);
        Assert.Equal(field, ex.Field);
        Assert.Null(ex.PrefabName);
        Assert.IsAssignableFrom<JsonException>(ex.InnerException);

        TilePrefabFile.Save(new TilePrefab { Width = 1, Height = 1, PlaneCount = 1, Planes = { null } }, source);
        Assert.Equal(1, TilePrefabFile.Load(source).Width);
    }

    [Fact]
    public void An_unreadable_prefab_keeps_the_source_and_original_cause()
    {
        using var tmp = new TempDir();
        string source = tmp.Sub("missing.json");
        TileWorldException ex = Assert.Throws<TileWorldException>(() => TilePrefabFile.Load(source));
        Assert.Equal(TileWorldRefusal.PrefabReadFailed, ex.Reason);
        Assert.Equal(source, ex.SourceName);
        Assert.Null(ex.PrefabName);
        Assert.IsAssignableFrom<IOException>(ex.InnerException);

        TilePrefabFile.Save(new TilePrefab { Width = 1, Height = 1, PlaneCount = 1, Planes = { null } }, source);
        Assert.Equal(1, TilePrefabFile.Load(source).Width);
    }

    [Theory]
    [InlineData("shape", typeof(TileWorldException), null, TileWorldRefusal.PrefabLayerCountMismatch)]
    [InlineData("tag copy changes plane", typeof(TileWorldException), null, TileWorldRefusal.PrefabObjectPlaneOutsideRange)]
    [InlineData("turn", typeof(TileWorldException), null, TileWorldRefusal.PrefabObjectOutsideBounds)]
    [InlineData("tiles", typeof(TileWorldException), null, TileWorldRefusal.RegionMissing)]
    [InlineData("unloaded tiles", typeof(TileWorldException), null, TileWorldRefusal.RegionNotLoaded)]
    [InlineData("plane", typeof(ArgumentOutOfRangeException), "plane", null)]
    [InlineData("region plane", typeof(ArgumentOutOfRangeException), "p", null)]
    [InlineData("area", typeof(ArgumentOutOfRangeException), "x1", null)]
    [InlineData("archetype", typeof(ArgumentNullException), "archetypeId", null)]
    [InlineData("object anchor", typeof(TileWorldException), null, TileWorldRefusal.RegionMissing)]
    [InlineData("used last id", typeof(TileWorldException), null, TileWorldRefusal.ObjectIdDuplicate)]
    [InlineData("last id", typeof(OverflowException), null, null)]
    [InlineData("object list busy", typeof(InvalidOperationException), null, null)]
    [InlineData("marker name", typeof(ArgumentException), "name", null)]
    [InlineData("marker anchor", typeof(TileWorldException), null, TileWorldRefusal.RegionMissing)]
    [InlineData("unloaded marker", typeof(TileWorldException), null, TileWorldRefusal.MarkerNameInUnloadedRegion)]
    [InlineData("object translation", typeof(TileWorldException), null, TileWorldRefusal.PrefabObjectOutsideBounds)]
    [InlineData("marker translation", typeof(TileWorldException), null, TileWorldRefusal.PrefabMarkerOutsideBounds)]
    [InlineData("marker turn", typeof(TileWorldException), null, TileWorldRefusal.PrefabMarkerOutsideBounds)]
    [InlineData("marker list busy", typeof(InvalidOperationException), null, null)]
    public void A_refused_stamp_keeps_authored_state_even_when_an_action_catches_it(
        string failure, Type exceptionType, string? parameter, TileWorldRefusal? reason)
    {
        using var scratch = new TempDir();
        var world = TileWorldTestData.FlatWorld(1);
        world.SetMarker("door", 12, 12, 0);
        var prefab = new TilePrefab
        {
            Name = "stamp", Width = 2, Height = 1, PlaneCount = 1,
            Planes = [new TilePrefabPlane { Underlay = [7, 8] }],
            Objects = [new TilePrefabObject { ArchetypeId = "wall" }, new TilePrefabObject { ArchetypeId = "wall", X = 1 }],
            Markers = [new TilePrefabMarker { Name = "door" }, new TilePrefabMarker { Name = "window", X = 1 }],
        };
        int x = 10, plane = 0, rotation = 0;
        switch (failure)
        {
            case "shape": prefab.Planes[0]!.Underlay = [7]; break;
            case "tag copy changes plane": prefab.Objects[0].Tags = new PlaneChangingTags(prefab.Objects[1]) { "tag" }; break;
            case "turn": prefab.Objects[1].X = int.MinValue; rotation = 1; break;
            case "tiles": x = TileRegion.Size - 1; break;
            case "unloaded tiles":
                x = TileRegion.Size - 1;
                world.UnloadedRegionHashes[new RegionCoord(1, 0)] = new string('1', 64);
                break;
            case "plane": plane = -1; break;
            case "region plane":
                world.PlaneCount = 2;
                prefab.PlaneCount = 2;
                prefab.Planes.Add(new TilePrefabPlane { Underlay = [7, 8] });
                break;
            case "area":
                x = int.MinValue;
                world.GetOrCreateRegion(RegionCoord.Of(x, 10));
                break;
            case "archetype": prefab.Objects[1].ArchetypeId = null!; break;
            case "object anchor": prefab.Objects[1].X = TileRegion.Size; break;
            case "used last id":
                world.RegionAt(12, 12)!.Objects.Add(new TileObject { Id = long.MaxValue, ArchetypeId = "wall", X = 12, Z = 12 });
                world.RebuildObjectIndex();
                world.NextObjectId = long.MaxValue;
                break;
            case "last id": world.NextObjectId = long.MaxValue - 1; break;
            case "object list busy": world.AddObject("wall", 12, 12, 0, 0); break;
            case "marker name": prefab.Markers[1].Name = ""; break;
            case "marker anchor": prefab.Markers[1].X = TileRegion.Size; break;
            case "object translation": prefab.Objects[1].X = int.MaxValue; break;
            case "marker translation": prefab.Markers[1].X = int.MaxValue; break;
            case "marker turn": prefab.Markers[1].X = int.MinValue; rotation = 1; break;
            case "unloaded marker":
                world.GetOrCreateRegion(new RegionCoord(1, 0));
                world.SetMarker("window", TileRegion.Size, 10, 0);
                string path = scratch.Sub("world");
                TileWorldFile.Save(world, path);
                var source = TileWorldSource.Open(path);
                source.EnsureLoaded(new RegionCoord(0, 0));
                world = source.Document;
                break;
            case "marker list busy":
                world.GetOrCreateRegion(new RegionCoord(1, 0));
                world.SetMarker("door", TileRegion.Size, 10, 0);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(failure));
        }
        foreach (var region in world.LoadedRegions) region.Dirty = false;

        void RefusesWithoutWriting(TileWorldDocument target)
        {
            string hash = Identity();
            var before = (target.NextObjectId, target.AuthoredAt, target.Now, target.DirtyWrites);
            // A world whose regions have another plane count has no hash.
            string Identity() => failure == "region plane"
                ? string.Concat(target.LoadedRegions.Select(TileWorldHash.OfRegion)) : TileWorldHash.OfWorld(target);
            void Stamp()
            {
                if (failure == "tag copy changes plane") prefab.Objects[1].Plane = 0;
                TilePrefabs.Place(target, prefab, x, 10, plane, rotation);
            }
            var ex = failure switch
            {
                "object list busy" => Record.Exception(() =>
                    target.RegionAt(12, 12)!.Objects.RemoveAll(_ => { Stamp(); return false; })),
                "marker list busy" => Record.Exception(() =>
                    target.RegionAt(TileRegion.Size, 10)!.Markers.RemoveAll(_ => { Stamp(); return false; })),
                _ => Record.Exception(Stamp),
            };
            Assert.Equal(before, (target.NextObjectId, target.AuthoredAt, target.Now, target.DirtyWrites));
            Assert.Equal(hash, Identity());
            Assert.All(target.Regions.Values, region => Assert.False(region.Dirty));
            Assert.IsType(exceptionType, ex);
            Assert.Equal(parameter, (ex as ArgumentException)?.ParamName);
            Assert.Equal(reason, (ex as TileWorldException)?.Reason);
        }

        RefusesWithoutWriting(world);
        new SnapshotRectCommand("stamp in an action", new TileRect(20, 20, 1, 1), [0], doc =>
        {
            RefusesWithoutWriting(doc);
            doc.SetUnderlay(20, 20, 0, 4);
        }).Apply(world);
        Assert.Equal(4, world.GetUnderlay(20, 20, 0));
    }

    [Theory]
    [InlineData("direct")]
    [InlineData("history")]
    [InlineData("caught in an action")]
    public void A_stamp_over_used_ids_passes_them_over_and_then_lands(string door)
    {
        var world = TileWorldTestData.FlatWorld(1);
        for (int i = 0; i < 3; i++) world.AddObject("wall", 12 + i, 12, 0, 0);
        world.NextObjectId = 1;
        var prefab = new TilePrefab
        {
            Name = "stamp", Width = 1, Height = 1, PlaneCount = 1,
            Planes = [new TilePrefabPlane { Underlay = [7] }],
            Objects = [new TilePrefabObject { ArchetypeId = "tree" }],
        };
        var history = new TileEditHistory();

        for (long used = 1; used <= 3; used++)
        {
            var refusal = Assert.Throws<TileWorldException>(Stamp);
            Assert.Equal(TileWorldRefusal.ObjectIdDuplicate, refusal.Reason);
            Assert.Equal(used, refusal.ObjectId);
            Assert.Equal((1, 3), (world.GetUnderlay(20, 20, 0), world.AllObjects().Count()));
        }
        Stamp();

        Assert.Equal(7, world.GetUnderlay(20, 20, 0));
        Assert.Equal(4, Assert.Single(world.AllObjects(), item => item.ArchetypeId == "tree").Id);

        void Stamp()
        {
            switch (door)
            {
                case "direct": TilePrefabs.Place(world, prefab, 20, 20, 0, 0); break;
                case "history": history.Execute(world, TileEditOps.PlacePrefab(prefab, 20, 20, 0, 0)); break;
                default:
                    TileWorldException? caught = null;
                    new SnapshotRectCommand("stamp in an action", new TileRect(20, 20, 1, 1), [0], doc =>
                    {
                        try { TilePrefabs.Place(doc, prefab, 20, 20, 0, 0); }
                        catch (TileWorldException refusal) { caught = refusal; }
                    }).Apply(world);
                    if (caught is not null) throw caught;
                    break;
            }
        }
    }

    private sealed class PlaneChangingTags(TilePrefabObject later) : List<string>, ICollection<string>
    {
        void ICollection<string>.CopyTo(string[] array, int index)
        {
            later.Plane = -1;
            base.CopyTo(array, index);
        }
    }

    [Fact]
    public void Place_skips_destination_checks_for_rows_clipped_above_the_world()
    {
        var doc = TileWorldTestData.FlatWorld(1);
        var prefab = new TilePrefab
        {
            Width = 1, Height = 1, PlaneCount = 2,
            Planes = [new TilePrefabPlane { Underlay = [7] }, null],
            Objects = [new TilePrefabObject { Plane = 1, X = int.MaxValue }],
            Markers = [new TilePrefabMarker { Name = "upper", Plane = 1, X = int.MaxValue }],
        };

        TilePrefabs.Place(doc, prefab, 20, 20, 0, 0);

        Assert.Equal(7, doc.GetUnderlay(20, 20, 0));
        Assert.Empty(doc.AllObjects());
        Assert.Empty(doc.AllMarkers());
    }

    [Theory]
    [InlineData(65536)]
    [InlineData(46340)]
    public void Extract_refuses_an_unrepresentable_tile_or_corner_buffer(int width)
    {
        var doc = TileWorldTestData.FlatWorld();

        Assert.Throws<ArgumentOutOfRangeException>("rect", () => TilePrefabs.Extract(doc, Cat, new TileRect(0, 0, width, width), 0, 1));
    }

    [Fact]
    public void Extract_refuses_a_plane_list_that_exceeds_the_array_limit()
    {
        var doc = new TileWorldDocument { PlaneCount = int.MaxValue };

        Assert.Throws<ArgumentOutOfRangeException>("planeCount", () =>
            TilePrefabs.Extract(doc, Cat, new TileRect(0, 0, 1, 1), 0, int.MaxValue));
    }

    [Fact]
    public void A_zero_turn_keeps_a_supplied_layer_whose_turned_grid_would_not_fit()
    {
        var prefab = new TilePrefab { Width = 65536, Height = 65536, PlaneCount = 1, Planes = [new() { Underlay = [1] }] };

        Assert.Equal(new ushort[] { 1 }, TilePrefabs.Rotate(prefab, 0).Planes[0]!.Underlay);
        Assert.Throws<ArgumentOutOfRangeException>("prefab", () => TilePrefabs.Rotate(prefab, 1));
    }

    static void AdmitPrefab(TilePrefab prefab, TileWorldDocument doc, string? source)
    {
        if (source is null) TilePrefabs.Place(doc, prefab, 40, 40, 0, 0);
        else
        {
            TilePrefabFile.Save(prefab, source);
            TilePrefabFile.Load(source);
        }
    }

    static void SetLayer(TilePrefabPlane plane, string layer, int count)
    {
        switch (layer)
        {
            case "heights": plane.HeightsRelative = new short[count]; break;
            case "underlay": plane.Underlay = new ushort[count]; break;
            case "overlay": plane.Overlay = new ushort[count]; break;
            case "overlayShape": plane.OverlayShape = new byte[count]; break;
            case "overlayRotation": plane.OverlayRotation = new byte[count]; break;
            case "settings": plane.Settings = new byte[count]; break;
        }
    }

    [Fact]
    public void Loading_a_prefab_with_null_object_and_marker_arrays_gives_empty_lists()
    {
        using var tmp = new TempDir();
        string path = tmp.Sub("sparse.json");
        File.WriteAllText(path, "{\"name\":\"s\",\"width\":1,\"height\":1,\"planeCount\":1,\"planes\":[null],\"objects\":null,\"markers\":null}");
        TilePrefab p = TilePrefabFile.Load(path);
        Assert.Empty(p.Objects);
        Assert.Empty(p.Markers);
    }
}
