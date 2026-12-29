using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public class TileWorldCatalogsTests
{
    [WindowsNativeFact]
    public void ASharedCatalogReadFailureKeepsTheWindowsErrorCode()
    {
        using var tmp = new TempDir();
        string path = tmp.Sub("catalog.json");
        File.WriteAllText(path, "{}");
        using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);

        var error = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.Load([path]));

        Assert.Equal((TileWorldRefusal.CatalogReadFailed, path), (error.Reason, error.SourceName));
        Assert.Equal(unchecked((int)0x80070020), Assert.IsType<IOException>(error.InnerException).HResult);
    }

    const string Ground = """
        { "materials": [ { "id": 1, "name": "grass", "color": "#4d8a3a", "kind": "Ground" },
                         { "id": 4, "name": "water", "color": "#2a5a9a", "kind": "Water" } ] }
        """;
    const string Arch = """
        { "archetypes": [ { "id": "wall", "name": "Wall", "meshRef": "kit/wall.glb", "collisionKind": "Wall" },
                          { "id": "rock", "name": "Rock", "meshRef": "kit/rock.glb", "sizeX": 2, "sizeZ": 3, "collisionKind": "Solid", "tags": ["nature"] } ] }
        """;

    [Fact]
    public void LoadJson_reads_both_kinds_with_defaults()
    {
        TileWorldCatalogs c = TileWorldCatalogs.Merge(TileWorldCatalogs.LoadJson(Ground, "g"), TileWorldCatalogs.LoadJson(Arch, "a"));
        Assert.Equal(GroundMaterialKind.Water, c.Material(4)!.Kind);
        Assert.Null(c.Material(9));
        TileObjectArchetype wall = c.Archetype("wall")!;
        Assert.Equal(1, wall.SizeX);
        Assert.Equal(TileCollisionKind.Wall, wall.CollisionKind);
        Assert.False(wall.IsRoof);
        Assert.Equal(new[] { "nature" }, c.Archetype("rock")!.Tags);
    }

    [Fact]
    public void Load_merges_each_file_before_opening_the_next()
    {
        using var tmp = new TempDir();
        File.WriteAllText(tmp.Sub("g\u2028.json"), Ground);
        File.WriteAllText(tmp.Sub("g2\u2028.json"), Ground);
        var ex = Assert.Throws<TileWorldException>(
            () => TileWorldCatalogs.Load([tmp.Sub("g\u2028.json"), tmp.Sub("g2\u2028.json"), tmp.Sub("missing.json")]));
        Assert.Equal(TileWorldRefusal.CatalogMaterialDuplicate, ex.Reason);
        Assert.Equal((ushort)1, ex.MaterialId);
        Assert.Equal("grass", ex.MaterialName);
        Assert.Equal(tmp.Sub("g2\u2028.json"), ex.SourceName);
        Assert.Equal(tmp.Sub("g\u2028.json"), ex.FirstSourceName);
        Assert.DoesNotContain("\u2028", ex.Message);
    }

    [Fact]
    public void A_duplicate_archetype_across_files_names_the_first_file_by_its_path()
    {
        using var tmp = new TempDir();
        File.WriteAllText(tmp.Sub("a\u2028.json"), Arch);
        File.WriteAllText(tmp.Sub("b\u2028.json"), Arch);
        var ex = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.Load(new[] { tmp.Sub("a\u2028.json"), tmp.Sub("b\u2028.json") }));
        Assert.Equal(TileWorldRefusal.CatalogArchetypeDuplicate, ex.Reason);
        Assert.Equal(tmp.Sub("b\u2028.json"), ex.SourceName);
        Assert.Equal(tmp.Sub("a\u2028.json"), ex.FirstSourceName);
        Assert.Equal("wall", ex.ArchetypeId);
        Assert.DoesNotContain("\u2028", ex.Message);
    }

    [Theory]
    [InlineData("{ oops", null)]
    [InlineData("{ \"materials\": [{ \"id\": 1.0, \"name\": \"A\", \"color\": \"#ffffff\" }] }", "$.materials[0].id")]
    public void Malformed_json_names_the_source(string json, string? field)
    {
        var ex = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.LoadJson(json, "bad.json"));
        Assert.Equal(TileWorldRefusal.CatalogJsonMalformed, ex.Reason);
        Assert.Equal("bad.json", ex.SourceName);
        Assert.Equal(field, ex.Field);
        Assert.IsAssignableFrom<JsonException>(ex.InnerException);
    }

    // Pins the embedded schema itself. Every case here is one the JsonStringEnumConverter and the
    // deserializer would happily accept, so gutting the schema to {} fails this test and only this test.
    [Theory]
    [InlineData("""{ "materials": [ { "id": 0, "name": "x", "color": "#000000" } ] }""")]
    [InlineData("""{ "archetypes": [ { "id": "a", "name": "A", "meshRef": "m", "sizeX": 0 } ] }""")]
    [InlineData("""{ "bogus": 1 }""")]
    public void Schema_rejects_what_the_converter_would_accept(string json)
    {
        var ex = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.LoadJson(json, "pin.json"));
        Assert.Equal(TileWorldRefusal.CatalogSchemaMismatch, ex.Reason);
        Assert.Equal("pin.json", ex.SourceName);
    }

    [Fact]
    public void Schema_rejects_a_bad_kind_and_names_the_source()
    {
        var ex = Assert.Throws<TileWorldException>(() =>
            TileWorldCatalogs.LoadJson("""{ "materials": [ { "id": 1, "name": "x", "color": "#000000", "kind": "Lava" } ] }""", "bad.json"));
        Assert.Equal(TileWorldRefusal.CatalogSchemaMismatch, ex.Reason);
        Assert.Equal("bad.json", ex.SourceName);
    }

    [Fact]
    public void LodMeshRef_loads_and_round_trips_as_optional_catalog_content()
    {
        const string json = """
            { "archetypes": [ { "id": "tree", "name": "Tree", "meshRef": "kit/tree.glb",
                                "lodMeshRef": "kit/lod/tree.glb" } ] }
            """;
        TileObjectArchetype loaded = TileWorldCatalogs.LoadJson(json, "trees.json").Archetype("tree")!;

        Assert.Equal("kit/lod/tree.glb", loaded.LodMeshRef);

        string written = JsonSerializer.Serialize(
            new { archetypes = new[] { loaded } },
            CatalogWriteOptions());
        Assert.Equal("kit/lod/tree.glb",
            TileWorldCatalogs.LoadJson(written, "round-trip.json").Archetype("tree")!.LodMeshRef);
    }

    // The shape a tool writes a catalog back in, shared with the other catalog field tests.
    internal static JsonSerializerOptions CatalogWriteOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    [Theory]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("{}")]
    public void Schema_rejects_a_non_string_lodMeshRef(string value)
    {
        var ex = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.LoadJson(
            $$"""{ "archetypes": [ { "id": "tree", "name": "Tree", "meshRef": "kit/tree.glb", "lodMeshRef": {{value}} } ] }""",
            "bad-lod.json"));
        Assert.Equal(TileWorldRefusal.CatalogSchemaMismatch, ex.Reason);
        Assert.Equal("bad-lod.json", ex.SourceName);
    }

    [Fact]
    public void An_omitted_or_blank_lodMeshRef_is_absent()
    {
        TileWorldCatalogs c = TileWorldCatalogs.LoadJson("""
            { "archetypes": [ { "id": "omitted", "name": "Omitted", "meshRef": "kit/tree.glb" },
                              { "id": "blank", "name": "Blank", "meshRef": "kit/tree.glb", "lodMeshRef": "   " } ] }
            """, "optional-lod.json");

        Assert.Null(c.Archetype("omitted")!.LodMeshRef);
        Assert.Null(c.Archetype("blank")!.LodMeshRef);
    }

    [Fact]
    public void WalkSurfaces_load_and_round_trip_with_null_extents()
    {
        const string json = """
            { "archetypes": [ { "id": "bridge", "name": "Bridge", "meshRef": "kit/bridge.glb", "sizeX": 3, "sizeZ": 3,
                                "walkSurfaces": [ { "height": 0.825, "minX": -2.5, "maxX": 2.5 },
                                                  { "height": -0.25, "minZ": -1, "maxZ": 0.5 } ] },
                              { "id": "rock", "name": "Rock", "meshRef": "kit/rock.glb" } ] }
            """;
        TileWorldCatalogs loaded = TileWorldCatalogs.LoadJson(json, "bridges.json");
        TileObjectArchetype bridge = loaded.Archetype("bridge")!;

        AssertDeck(bridge);
        Assert.Null(loaded.Archetype("rock")!.WalkSurfaces);

        string written = JsonSerializer.Serialize(new { archetypes = new[] { bridge } }, CatalogWriteOptions());
        Assert.DoesNotContain("minZ\":null", written);
        AssertDeck(TileWorldCatalogs.LoadJson(written, "round-trip.json").Archetype("bridge")!);

        static void AssertDeck(TileObjectArchetype a)
        {
            Assert.Equal(2, a.WalkSurfaces!.Count);
            TileWalkSurface deck = a.WalkSurfaces[0];
            Assert.Equal((0.825f, -2.5f, 2.5f), (deck.Height, deck.MinX!.Value, deck.MaxX!.Value));
            Assert.Null(deck.MinZ);
            Assert.Null(deck.MaxZ);
            TileWalkSurface sunk = a.WalkSurfaces[1];
            Assert.Equal((-0.25f, -1f, 0.5f), (sunk.Height, sunk.MinZ!.Value, sunk.MaxZ!.Value));
            Assert.Null(sunk.MinX);
            Assert.Null(sunk.MaxX);
        }
    }

    [Fact]
    public void An_empty_walkSurfaces_list_loads_as_none()
    {
        TileWorldCatalogs c = TileWorldCatalogs.LoadJson(
            """{ "archetypes": [ { "id": "a", "name": "A", "meshRef": "m", "walkSurfaces": [] } ] }""", "empty.json");

        Assert.Null(c.Archetype("a")!.WalkSurfaces);
    }

    [Theory]
    [InlineData("""{ "minX": 1 }""")]
    [InlineData("""{ "height": 1, "top": 2 }""")]
    [InlineData("""{ "height": "high" }""")]
    [InlineData("""{ "height": 1, "minX": null }""")]
    public void Schema_rejects_a_malformed_walk_surface(string surface)
    {
        var ex = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.LoadJson(
            $$"""{ "archetypes": [ { "id": "deck", "name": "Deck", "meshRef": "m", "walkSurfaces": [ {{surface}} ] } ] }""",
            "bad-surface.json"));
        Assert.Equal(TileWorldRefusal.CatalogSchemaMismatch, ex.Reason);
        Assert.Equal("bad-surface.json", ex.SourceName);
    }

    // An absent collisionHeight is null in memory, but a JSON null is refused like a walk surface's null extent.
    [Fact]
    public void Schema_rejects_a_null_collision_height()
    {
        var ex = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.LoadJson(
            """{ "archetypes": [ { "id": "rock", "name": "Rock", "meshRef": "m", "collisionHeight": null } ] }""",
            "null-height.json"));
        Assert.Equal(TileWorldRefusal.CatalogSchemaMismatch, ex.Reason);
        Assert.Equal("null-height.json", ex.SourceName);
    }

    [Theory]
    [InlineData("\"minX\": 2, \"maxX\": -2", "minX", "maxX", 2f, -2f)]
    [InlineData("\"minX\": 1, \"maxX\": 1", "minX", "maxX", 1f, 1f)]
    [InlineData("\"minZ\": 0.5, \"maxZ\": 0.25", "minZ", "maxZ", 0.5f, 0.25f)]
    public void A_walk_surface_whose_min_is_not_below_its_max_refuses_to_load(string extents, string field, string maxField, float minimum, float maximum)
    {
        var ex = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.LoadJson(
            $$"""{ "archetypes": [ { "id": "deck", "name": "Deck", "meshRef": "m", "walkSurfaces": [ { "height": 0 }, { "height": 1, {{extents}} } ] } ] }""",
            "inverted.json"));
        Assert.Equal(TileWorldRefusal.CatalogWalkSurfaceBoundsUnordered, ex.Reason);
        Assert.Equal("inverted.json", ex.SourceName);
        Assert.Equal("deck", ex.ArchetypeId);
        Assert.Equal(1, ex.SurfaceIndex);
        Assert.Equal(field, ex.MinField);
        Assert.Equal(maxField, ex.MaxField);
        Assert.Equal(minimum, ex.Minimum);
        Assert.Equal(maximum, ex.Maximum);
    }

    [Fact]
    public void A_one_sided_extent_is_not_judged_at_load()
    {
        // The other side resolves against a tile size the catalog does not know, so this rect is only inverted in a
        // world whose tiles are narrower than ten metres, and that is the query's business rather than the loader's.
        TileWorldCatalogs c = TileWorldCatalogs.LoadJson(
            """{ "archetypes": [ { "id": "deck", "name": "Deck", "meshRef": "m", "walkSurfaces": [ { "height": 1, "minX": 5 } ] } ] }""",
            "one-sided.json");

        Assert.Equal(5f, c.Archetype("deck")!.WalkSurfaces![0].MinX);
    }

    [Theory]
    [InlineData("height")]
    [InlineData("minX")]
    [InlineData("maxZ")]
    public void A_non_finite_walk_surface_value_refuses_to_merge(string field)
    {
        // JSON cannot carry a NaN, but a loaded catalog is mutable and Merge re-adds every archetype through the same
        // gate, so an in-memory edit cannot smuggle one past it.
        TileWorldCatalogs part = TileWorldCatalogs.LoadJson(
            """{ "archetypes": [ { "id": "deck", "name": "Deck", "meshRef": "m", "walkSurfaces": [ { "height": 1 } ] } ] }""",
            "deck.json");
        TileWalkSurface surface = part.Archetype("deck")!.WalkSurfaces![0];
        switch (field)
        {
            case "height": surface.Height = float.NaN; break;
            case "minX": surface.MinX = float.PositiveInfinity; break;
            default: surface.MaxZ = float.NegativeInfinity; break;
        }

        var ex = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.Merge(part));
        Assert.Equal(TileWorldRefusal.CatalogWalkSurfaceNonFinite, ex.Reason);
        Assert.Equal("deck.json", ex.SourceName);
        Assert.Equal("deck", ex.ArchetypeId);
        Assert.Equal(0, ex.SurfaceIndex);
        Assert.Equal(field, ex.Field);
        Assert.Equal(field == "height" ? float.NaN : field == "minX" ? float.PositiveInfinity : float.NegativeInfinity, ex.Value);
    }

    [Fact]
    public void A_walk_surface_height_past_the_float_range_refuses_to_load()
    {
        var ex = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.LoadJson(
            """{ "archetypes": [ { "id": "deck", "name": "Deck", "meshRef": "m", "walkSurfaces": [ { "height": 1e39 } ] } ] }""",
            "overflow.json"));
        Assert.Equal(TileWorldRefusal.CatalogWalkSurfaceNonFinite, ex.Reason);
        Assert.Equal("overflow.json", ex.SourceName);
        Assert.Equal("deck", ex.ArchetypeId);
        Assert.Equal(0, ex.SurfaceIndex);
        Assert.Equal("height", ex.Field);
        Assert.Equal(float.PositiveInfinity, ex.Value);
    }

    [Fact]
    public void ACatalogWithCollisionHeightLoadsIt()
    {
        TileWorldCatalogs loaded = TileWorldCatalogs.LoadJson("""
            { "archetypes": [ { "id": "rock", "name": "Rock", "meshRef": "kit/rock.glb", "collisionKind": "Solid", "collisionHeight": 2.5 },
                              { "id": "wall", "name": "Wall", "meshRef": "kit/wall.glb", "collisionKind": "Wall" } ] }
            """, "heights.json");

        Assert.Equal(2.5f, loaded.Archetype("rock")!.CollisionHeight);
        Assert.Null(loaded.Archetype("wall")!.CollisionHeight);
        Assert.Equal(2.5f, TileWorldCatalogs.Merge(loaded).Archetype("rock")!.CollisionHeight);

        string written = JsonSerializer.Serialize(new { archetypes = new[] { loaded.Archetype("rock") } }, CatalogWriteOptions());
        Assert.Equal(2.5f, TileWorldCatalogs.LoadJson(written, "round-trip.json").Archetype("rock")!.CollisionHeight);
    }

    // The schema refuses the JSON forms. Merge re-adds in-memory archetypes through the same gate, so a NaN or a
    // non-positive height edited in after load is refused there too.
    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    [InlineData(0f)]
    [InlineData(-1f)]
    public void ANonFiniteOrNonPositiveCollisionHeightIsRejected(float height)
    {
        TileWorldCatalogs part = TileWorldCatalogs.LoadJson(
            """{ "archetypes": [ { "id": "rock", "name": "Rock", "meshRef": "m", "collisionHeight": 1 } ] }""", "rock.json");
        part.Archetype("rock")!.CollisionHeight = height;

        var merged = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.Merge(part));
        Assert.Equal(TileWorldRefusal.CatalogCollisionHeightInvalid, merged.Reason);
        Assert.Equal("rock.json", merged.SourceName);
        Assert.Equal("rock", merged.ArchetypeId);
        Assert.Equal("collisionHeight", merged.Field);
        Assert.Equal(height, merged.Value);

        if (!float.IsFinite(height)) return;
        string value = height.ToString("R", CultureInfo.InvariantCulture);
        var loaded = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.LoadJson(
            $$"""{ "archetypes": [ { "id": "rock", "name": "Rock", "meshRef": "m", "collisionHeight": {{value}} } ] }""", "bad-height.json"));
        Assert.Equal(TileWorldRefusal.CatalogSchemaMismatch, loaded.Reason);
        Assert.Equal("bad-height.json", loaded.SourceName);
    }

    [Fact]
    public void AnUnknownFieldIsStillRejected()
    {
        var ex = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.LoadJson(
            """{ "archetypes": [ { "id": "rock", "name": "Rock", "meshRef": "m", "collisionHeight": 2, "collisionTop": 3 } ] }""",
            "unknown.json"));
        Assert.Equal(TileWorldRefusal.CatalogSchemaMismatch, ex.Reason);
        Assert.Equal("unknown.json", ex.SourceName);
    }

    [Fact]
    public void Catalog_hash_applies_the_existing_cosmetic_mesh_policy_to_the_lod_mesh()
    {
        TileWorldCatalogs baseline = TileWorldCatalogs.LoadJson("""
            { "archetypes": [ { "id": "tree", "name": "Tree", "meshRef": "kit/tree.glb" } ] }
            """, "baseline.json");
        TileWorldCatalogs changedFull = TileWorldCatalogs.LoadJson("""
            { "archetypes": [ { "id": "tree", "name": "Tree", "meshRef": "kit/tree-v2.glb" } ] }
            """, "full.json");
        TileWorldCatalogs changedLod = TileWorldCatalogs.LoadJson("""
            { "archetypes": [ { "id": "tree", "name": "Tree", "meshRef": "kit/tree.glb",
                                "lodMeshRef": "kit/lod/tree.glb" } ] }
            """, "lod.json");

        string baselineHash = TileWorldHash.OfCatalogs(baseline);
        Assert.NotEqual(baselineHash, TileWorldHash.OfCatalogs(changedFull));
        Assert.NotEqual(baselineHash, TileWorldHash.OfCatalogs(changedLod));
    }

    [Fact]
    public void An_unreadable_catalog_names_its_source()
    {
        using var tmp = new TempDir();
        string path = tmp.Sub("missing.json");
        var ex = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.Load(new[] { path }));
        Assert.Equal(TileWorldRefusal.CatalogReadFailed, ex.Reason);
        Assert.Equal(path, ex.SourceName);
        Assert.IsAssignableFrom<IOException>(ex.InnerException);
    }

    [Theory]
    [InlineData(TileWorldRefusal.CatalogMaterialIdReserved)]
    [InlineData(TileWorldRefusal.CatalogArchetypeIdMissing)]
    [InlineData(TileWorldRefusal.CatalogWalkSurfaceNull)]
    [InlineData(TileWorldRefusal.CatalogCollisionBoxNull)]
    public void Merge_rechecks_mutable_catalog_identifiers_and_surfaces(TileWorldRefusal reason)
    {
        TileWorldCatalogs part = TileWorldCatalogs.LoadJson(
            """
            { "materials": [ { "id": 1, "name": "grass", "color": "#ffffff" } ],
              "archetypes": [ { "id": "deck", "name": "Deck", "meshRef": "m", "collisionKind": "Solid",
                                "walkSurfaces": [ { "height": 1 } ],
                                "collisionBoxes": [ { "minX": -1, "maxX": 1, "minZ": -1, "maxZ": 1, "maxY": 1 } ] } ] }
            """,
            "edited.json");
        Assert.NotNull(TileWorldCatalogs.Merge(part).Archetype("deck"));
        TileObjectArchetype archetype = part.Archetype("deck")!;
        switch (reason)
        {
            case TileWorldRefusal.CatalogMaterialIdReserved: part.Material(1)!.Id = 0; break;
            case TileWorldRefusal.CatalogArchetypeIdMissing: archetype.Id = " "; break;
            case TileWorldRefusal.CatalogWalkSurfaceNull: archetype.WalkSurfaces![0] = null!; break;
            case TileWorldRefusal.CatalogCollisionBoxNull: archetype.CollisionBoxes![0] = null!; break;
        }

        var ex = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.Merge(part));
        Assert.Equal(reason, ex.Reason);
        // Changing an id loses its origin lookup, so these two guards truthfully know the merge label only.
        bool idKept = reason is TileWorldRefusal.CatalogWalkSurfaceNull or TileWorldRefusal.CatalogCollisionBoxNull;
        Assert.Equal(idKept ? "edited.json" : "catalog #0", ex.SourceName);
        if (reason == TileWorldRefusal.CatalogMaterialIdReserved) Assert.Equal((ushort)0, ex.MaterialId);
        else Assert.Equal(reason == TileWorldRefusal.CatalogArchetypeIdMissing ? " " : "deck", ex.ArchetypeId);
        if (reason == TileWorldRefusal.CatalogWalkSurfaceNull) Assert.Equal(0, ex.SurfaceIndex);
        if (reason == TileWorldRefusal.CatalogCollisionBoxNull) Assert.Equal(0, ex.CollisionBoxIndex);
    }

    [Fact]
    public void Greybox_is_non_empty_and_self_consistent()
    {
        TileWorldCatalogs g = TileWorldCatalogs.Greybox();
        Assert.True(g.Materials.Count >= 6);
        Assert.Equal(TileCollisionKind.Solid, g.Archetype("rock_large")!.CollisionKind);
        Assert.Equal((2, 2), TileFootprint.Rotated(g.Archetype("rock_large")!, 1));
        Assert.Equal(TileCollisionKind.Solid, g.Archetype("bench")!.CollisionKind);
        Assert.Equal((1, 2), TileFootprint.Rotated(g.Archetype("bench")!, 0));
        Assert.Equal((2, 1), TileFootprint.Rotated(g.Archetype("bench")!, 1));
        Assert.True(g.Archetype("roof_flat")!.IsRoof);
    }

    [Fact]
    public void A_null_or_blank_archetype_id_is_simply_undefined()
    {
        // Content can carry "archetypeId": null, and the validator has to be able to ASK about it without
        // a Dictionary.TryGetValue(null) throw taking the whole validation pass down.
        TileWorldCatalogs g = TileWorldCatalogs.Greybox();
        Assert.Null(g.Archetype(null));
        Assert.Null(g.Archetype(""));
        Assert.Null(g.Archetype("   "));
    }

    [Fact]
    public void Footprint_rotation_swaps_axes_and_anchors_at_the_SW_tile()
    {
        var a = new TileObjectArchetype { Id = "a", SizeX = 2, SizeZ = 3 };
        Assert.Equal((2, 3), TileFootprint.Rotated(a, 0));
        Assert.Equal((3, 2), TileFootprint.Rotated(a, 1));
        Assert.Equal((2, 3), TileFootprint.Rotated(a, 2));
        Assert.Equal(new TileRect(10, 20, 3, 2), TileFootprint.Of(a, 10, 20, 3));
    }

    const string Textured = """
        { "materials": [ { "id": 1, "name": "grass", "color": "#4d8a3a", "texture": "grass.png", "tilesPerMetre": 0.25 },
                         { "id": 2, "name": "dirt", "color": "#8a6a3a" } ] }
        """;
    const string OneMaterial = """{ "materials": [ { "id": 1, "name": "grass", "color": "#4d8a3a" } ] }""";
    const string OtherMaterial = """{ "materials": [ { "id": 2, "name": "dirt", "color": "#8a6a3a" } ] }""";

    [Fact]
    public void TilesPerMetre_round_trips_and_is_null_when_the_material_omits_it()
    {
        TileWorldCatalogs c = TileWorldCatalogs.LoadJson(Textured, "t.json");
        Assert.Equal(0.25f, c.Material(1)!.TilesPerMetre!.Value);
        Assert.Null(c.Material(2)!.TilesPerMetre);
    }

    // The schema is what rejects these: the deserializer takes any float, so a zero repeat would reach the
    // renderer as a divide-by-nothing UV scale.
    [Theory]
    [InlineData("-0.5")]
    [InlineData("0")]
    public void Schema_rejects_a_non_positive_tilesPerMetre(string value)
    {
        var ex = Assert.Throws<TileWorldException>(() => TileWorldCatalogs.LoadJson(
            $$"""{ "materials": [ { "id": 1, "name": "x", "color": "#000000", "tilesPerMetre": {{value}} } ] }""", "bad.json"));
        Assert.Equal(TileWorldRefusal.CatalogSchemaMismatch, ex.Reason);
        Assert.Equal("bad.json", ex.SourceName);
    }

    [Fact]
    public void MaterialSource_is_the_file_each_material_was_loaded_from()
    {
        using var tmp = new TempDir();
        File.WriteAllText(tmp.Sub("a.json"), OneMaterial);
        File.WriteAllText(tmp.Sub("b.json"), OtherMaterial);
        TileWorldCatalogs c = TileWorldCatalogs.Load(new[] { tmp.Sub("a.json"), tmp.Sub("b.json") });
        Assert.Equal(tmp.Sub("a.json"), c.MaterialSource(1));
        Assert.Equal(tmp.Sub("b.json"), c.MaterialSource(2));
        Assert.Null(c.MaterialSource(9));
    }

    [Fact]
    public void MaterialSource_is_null_when_the_catalog_did_not_come_from_a_file()
    {
        Assert.Null(TileWorldCatalogs.LoadJson(Ground, "g").MaterialSource(1));
        Assert.Null(TileWorldCatalogs.Merge(TileWorldCatalogs.LoadJson(Ground, "g")).MaterialSource(1));
        Assert.Null(TileWorldCatalogs.Greybox().MaterialSource(1));
    }

    [Fact]
    public void Merge_keeps_the_material_source_of_each_part()
    {
        using var tmp = new TempDir();
        File.WriteAllText(tmp.Sub("a.json"), OneMaterial);
        TileWorldCatalogs merged = TileWorldCatalogs.Merge(
            TileWorldCatalogs.Load(new[] { tmp.Sub("a.json") }),
            TileWorldCatalogs.LoadJson(OtherMaterial, "label"));
        Assert.Equal(tmp.Sub("a.json"), merged.MaterialSource(1));
        Assert.Null(merged.MaterialSource(2));
    }

    [Fact]
    public void ArchetypeSource_is_the_file_each_archetype_was_loaded_from()
    {
        using var tmp = new TempDir();
        File.WriteAllText(tmp.Sub("a.json"), Arch);
        File.WriteAllText(tmp.Sub("b.json"), """{ "archetypes": [ { "id": "bush", "name": "Bush", "meshRef": "kit/bush.glb" } ] }""");
        TileWorldCatalogs c = TileWorldCatalogs.Load(new[] { tmp.Sub("a.json"), tmp.Sub("b.json") });
        Assert.Equal(tmp.Sub("a.json"), c.ArchetypeSource("wall"));
        Assert.Equal(tmp.Sub("a.json"), c.ArchetypeSource("rock"));
        Assert.Equal(tmp.Sub("b.json"), c.ArchetypeSource("bush"));
        Assert.Null(c.ArchetypeSource("missing"));
        Assert.Null(c.ArchetypeSource(""));
    }

    [Fact]
    public void ArchetypeSource_is_null_when_the_catalog_did_not_come_from_a_file()
    {
        using var tmp = new TempDir();
        File.WriteAllText(tmp.Sub("a.json"), Arch);
        Assert.Null(TileWorldCatalogs.LoadJson(Arch, "a").ArchetypeSource("wall"));
        Assert.Null(TileWorldCatalogs.Greybox().ArchetypeSource("wall"));
        TileWorldCatalogs merged = TileWorldCatalogs.Merge(
            TileWorldCatalogs.Load(new[] { tmp.Sub("a.json") }),
            TileWorldCatalogs.LoadJson("""{ "archetypes": [ { "id": "bush", "name": "Bush", "meshRef": "kit/bush.glb" } ] }""", "label"));
        Assert.Equal(tmp.Sub("a.json"), merged.ArchetypeSource("wall"));
        Assert.Null(merged.ArchetypeSource("bush"));
    }
}
