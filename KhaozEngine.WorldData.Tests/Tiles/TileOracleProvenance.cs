using System;
using System.IO;
using System.Linq;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Names the control sources behind each frozen oracle and what replaces them there.</summary>
internal static class TileOracleProvenance
{
    internal static object Manifest => new
    {
        sources = SourceInventory.Sources.Where(pin => pin.Path.EndsWith("/Jsonc.cs", StringComparison.Ordinal) ||
            pin.Path.Contains("/TileWorld", StringComparison.Ordinal) &&
            (pin.Path.EndsWith("/TileWorldFile.cs", StringComparison.Ordinal) ||
             pin.Path.EndsWith("/TileWorldManifest.cs", StringComparison.Ordinal) ||
             pin.Path.EndsWith("/TileWorldDocument.cs", StringComparison.Ordinal) ||
             pin.Path.EndsWith("/TileWorldLoadOptions.cs", StringComparison.Ordinal)))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "TileWorldManifest -> Header, TileWorldManifestRegion -> Region, TileWorldManifestMarker -> Marker",
            "Lists -> ordered arrays, File.ReadAllText -> StreamReader over raw fixture bytes",
            "Registered callbacks -> fixed fixture steps including format 0 planeHeight = 2.5 and pass-through, TileWorldException -> typed rows",
            "InvalidOperationException at root lookup or node serialization -> untyped Unicode failure",
        },
    };

    internal static object Metadata => new
    {
        sources = SourceInventory.MetadataSources.Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Header includes detached Layer, Archetype, Clearance and Rule DTO arrays",
            "TileFoliageLayer and TileClearanceSettings constructors -> MetadataOracle validation and normalization",
            "TileWorldSource.Open -> ordinal index rows, family and BCL exceptions -> cause and typed identifiers",
        },
    };

    internal static object Region => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.RegionSources.Contains(pin) ||
            pin.Path.EndsWith("/TileWorldManifest.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldSource.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldRefusal.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldException.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "u32 manifest length, one pinned manifest entry, then original region bytes",
            "TileRegionFileDto, TileRegionPlaneDto, TileObjectDto and TileMarkerDto -> Body, Layers, Placement and ManifestOracle.Marker",
            "EnsureLoaded and Parse -> raw SHA-256 then ordered typed rows, unregistered revision zero",
            "TileLayerCodec -> checked little-endian byte rows, TileRect -> checked exclusive bounds",
        },
    };

    internal static object CatalogSchema(string fixtures) => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.CatalogSchemaSources.Contains(pin) ||
            pin.Path.EndsWith("/Jsonc.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldRefusal.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldException.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        schemaSha256 = SourceInventory.CatalogSchemaSources[0].Sha256,
        casesSha256 = TileOracleRunner.Hash(File.ReadAllBytes(Path.Combine(fixtures, "format1", "schema-cases.json"))),
        substitutions = new[]
        {
            "TileWorldSchema.GetCatalogJson -> frozen O schema text, Jsonc -> O document options",
            "Catalog schema input -> strict UTF-8 of the instance text after file decoding",
            "InvalidOperationException during schema evaluation -> untyped Unicode failure",
            "JsonSchemaValidator.CollectFindings -> ordered location, keyword and property rows (JsonSchema.Net 9.1.3)",
            "TileWorldCatalogs.LoadJson schema phase -> reason, source, field, cause and first distinct locations",
        },
    };

    internal static object Catalog => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.CatalogSources.Contains(pin) ||
            SourceInventory.CatalogSchemaSources.Contains(pin) ||
            pin.Path.EndsWith("/GroundMaterialSteep.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldRefusal.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldException.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/Jsonc.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/PortableMath.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/portable_math.cpp", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "CatalogFile -> Body, GroundMaterial -> Material, TileObjectArchetype -> Archetype, lists -> arrays",
            "GroundMaterialKind -> Kind, GroundMaterialAntiTiling -> Tiling, TileCollisionKind -> Collision",
            "GroundMaterialFeather and Steep, TileWalkSurface and TileCollisionBox -> Feather, Steep, Surface, Box",
            "LoadJson, AddMaterial, AddArchetype, validation and MergeFrom -> per-source typed rows and refusals",
            "File.ReadAllText -> StreamReader with BOM detection and replacement, raw bytes in originalReadback.catalogFiles",
            "u32 optional first length, u8 file flag, UTF-8 sources in order, relative catalog-a.json and catalog-b.json",
            "GroundMaterialSteepRules.CosOf -> TileOracleMath.Cos, checked against O",
        },
    };

    internal static object Live => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.RegionSources.Contains(pin) ||
            pin.Path.EndsWith("/TileWorldManifest.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldCatalogs.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/GroundMaterialFeather.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.Heights.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "TileWorldDocument -> empty header (1), cleared metadata with raw unloaded hashes (10)",
            "TileWorldCatalogs -> label, original keys and edited entries (2)",
            "TileRegion -> tied object slots before and after turn edit (3,4), scoped heights (5,6,7), irregular lengths (8), null slots (9)",
            "TileRegionFile.WriteCanonical -> frozen compact liveCanonical for complete writable bodies only",
        },
    };

    internal static object Identity => new
    {
        sources = SourceInventory.Sources.Where(pin => pin.Path.EndsWith("/TileWorldHash.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileRegionFile.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "TileRegionFile.WriteCanonical -> frozen empty one-plane region at (0,0)",
            "OfManifestRegions -> Z/X ordered detached keys and invariant casing, null refusal first",
            "OfCatalogs -> sorted edited archetypes B, C, A with tied supplementary ids and literal yaw bits",
            "OfWorldAndCatalogs -> lowercase hex composition, raw SHA-256 output",
        },
    };

    internal static object Residency => new
    {
        sources = SourceInventory.Sources.Where(pin => pin.Path.EndsWith("/TileWorldSource.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldManifest.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileRegion.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldFile.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileRegionFile.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldHash.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldRefusal.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "TileWorldSource -> known (0,0), gate at (1,2,0) tagged north, indexed until unload or delete",
            "TileRegion -> one empty plane and a marker, TileRegionFile -> frozen canonical bytes for X 1 and 9",
            "TileWorldDocument -> L load, M move gate to X 9, S save, U unload, D delete, R restore",
            "TileWorldException -> optional RegionDirty reason, absent bodies retain no live fields",
        },
    };

    internal static object Coordinates => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.CoordinateSources.Contains(pin) ||
            pin.Path.EndsWith("/TileCoords.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileCollisionBoxes.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> u32 operation, then i32 or f32 operands in repeated groups",
            "TileRegion.Size -> 64, RegionCoord and TileRect members -> locals over one moved and grown region",
            "TileRect.Edge InvalidOperationException and Create ArgumentOutOfRangeException -> absent fields",
            "TilePathfinder.NearestReachable squared distance -> low 64 bits, carry and order against the previous row",
            "TileCollisionBoxes inclusive corner total -> low 64 bits and carry",
        },
    };

    internal static object Lattice => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.LatticeSources.Contains(pin) ||
            pin.Path.EndsWith("/TileWorldDocument.Heights.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldSpace.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileRegion.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileLayers.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileCoords.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> u32 operation and world count, worlds in publication order, then queries that every world answers",
            "TileWorldDocument -> World with plane count, plane height, tile size, unloaded keys and regions",
            "TileRegion and TilePlaneData -> Region and Layers holding heights and the length of an unread shape layer",
            "TileCornerHeightRead -> rows with centimetres, metres, owner, source plane, source centimetres and authorship",
            "Span<RegionCoord> -> array of four, missingRegion -> blocking owner, absent when a corner resolves",
            "ArgumentOutOfRangeException and IndexOutOfRangeException -> fields 900 and 901",
        },
    };

    internal static object Cells => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.CellSources.Contains(pin) ||
            pin.Path.EndsWith("/TileWorldDocument.Heights.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldSpace.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileRegion.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileLayers.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileCoords.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> u32 operation and world count, worlds in publication order, then queries that every world answers",
            "TileWorldDocument -> Cells, the LatticeOracle world for corner heights and five int layers per plane",
            "TileOverlayShape and TileSettings -> raw values, TileLatticePoint -> Point, TileLatticeTriangle -> Triangle",
            "TryDescribe and TryDescribeIncludingNoDraw -> one flag, TileGroundCell -> Cell with the authored shape and overlay",
            "Span<TileLatticeTriangle> -> array of four, its length refusal left out, corner cut switch -> one Fan per turn",
            "Vector2 and Vector3 -> scalars, TileWorldSpace.ToWorld and MidEdgePosition inlined",
            "ArgumentOutOfRangeException and IndexOutOfRangeException -> fields 900 and 901",
        },
    };

    internal static object Mesh => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.MeshSources.Contains(pin) ||
            pin.Path.EndsWith("/TileGroundTriangles.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileRegion.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileCoords.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> the worlds of the cell steps, then region x, z and plane queries that every world answers",
            "TryDescribe and LatticePosition -> the frozen copies in cellsOracle",
            "RegionCoord.OriginX and OriginZ -> key times 64, List<Vector3> -> List<Position>, stackalloc -> array of four",
            "TileGroundMesh -> both array lengths, then the positions and the indices",
            "ArgumentOutOfRangeException and IndexOutOfRangeException -> fields 900 and 901",
        },
    };

    internal static object Drawn => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.DrawnSources.Contains(pin) ||
            pin.Path.EndsWith("/TileGroundTriangles.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileTriangulation.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.Heights.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldSpace.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> the worlds of the cell steps, then f32 world x, z and i32 plane queries that every world answers",
            "TryDescribe, LatticePosition and Local -> the frozen copies in cellsOracle, HeightAt -> the one in latticeOracle",
            "DrawnGroundEvaluation<Scalar> -> float, Vector2 -> two floats, Vector3 -> Position, stackalloc -> array of four",
            "ArgumentNullException for the document left out",
            "ArgumentOutOfRangeException and IndexOutOfRangeException -> fields 900 and 901",
        },
    };

    internal static object GroundRay => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.GroundRaySources.Contains(pin) ||
            pin.Path.EndsWith("/TileGroundTriangles.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileTriangulation.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldSpace.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> the worlds of the cell steps, then f32 origin, direction and limit and i32 plane queries that every world answers",
            "TryDescribeIncludingNoDraw and LatticePosition -> the frozen copies in cellsOracle, TileWorldSpace.TileX and TileZ inlined",
            "Vector3 and its operators, Cross, Dot, LengthSquared and Normalize -> the same System.Numerics members",
            "TileHit? -> Hit behind a bool, absent fields after a miss, stackalloc -> array of four",
            "ArgumentNullException for the document and the includeTile filter left out",
            "ArgumentOutOfRangeException and IndexOutOfRangeException -> fields 900 and 901",
        },
    };

    internal static object Map => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.CollisionSources.Contains(pin) ||
            pin.Path.EndsWith("/TileCoords.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileLayers.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileRegion.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> u32 operation, i32 plane count, counted tiles, then ordered patches",
            "TileCollisionMap -> its region dictionary, TileCollisionFlags -> raw u16, Blocked -> 1, TileRegion.Size -> 64",
            "RegionCoord -> equal two-field key, RegionCoord.Of and TilePlaneData.Index -> CoordinatesOracle floors",
            "One patch region -> EnsureRegion, Clear over its 64 by 64 tiles on every plane, then Or per listed index",
            "Or and Clear plane refusals left out, payload indices stay inside the plane count",
        },
    };

    internal static object Movement => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.MovementSources.Contains(pin) ||
            SourceInventory.CollisionSources.Contains(pin) ||
            pin.Path.EndsWith("/TileCoords.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileLayers.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileRegion.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> u32 operation, i32 plane count, counted queries, then the mapOracle patches",
            "TileCollisionMap -> the mapOracle dictionary and reads, null map refusals left out",
            "TileDirection -> u8, TileCollisionFlags -> raw bits, (dx, dz) and corner tuples -> Offset, OwnCorner and TargetCorner",
            "ArgumentOutOfRangeException -> fields 900 and 901, EdgeFlag message left out",
        },
    };

    internal static object Bake => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.MovementSources.Contains(pin) ||
            SourceInventory.CollisionSources.Contains(pin) ||
            pin.Path.EndsWith("/TileWorldCatalogs.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileObject.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.Tiles.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileCoords.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileLayers.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileRegion.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> the worlds of the cell steps, each with its archetypes and the objects of each region, then one mode per bake",
            "TileCollisionMap -> the mapOracle dictionary and writes, its Or plane refusal left out behind the plane checks before it",
            "GetUnderlay and GetSettings -> the frozen copies in cellsOracle, groundBlocked callback left out",
            "TileObject -> five words or null, TileObjectArchetype -> Archetype, ids -> one UTF-16 unit, 0 empty and -1 null",
            "TileDirection -> u8, TileCollisionFlags -> raw bits, TileRect -> Rect, (dx, dz) and corner tuples -> Offset and Corner",
            "Result map -> runs of equal flags per region in key order, EnsureRegion calls -> add operations in call order",
            "ArgumentOutOfRange, IndexOutOfRange, NullReference and InvalidOperation exceptions -> fields 900 and 901",
        },
    };

    internal static object Rebake => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.MovementSources.Contains(pin) ||
            SourceInventory.CollisionSources.Contains(pin) ||
            pin.Path.EndsWith("/TileWorldCatalogs.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileObject.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.Tiles.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileCoords.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileLayers.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileRegion.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> the worlds of the bake steps, counted prior maps with a layer of raw flags per plane, then rebakes",
            "AddRegionWithGround, IsGroundBlocked, ApplyObject and the result rows -> the frozen copies in bakeOracle",
            "GetRegion, RegionAt and RegionsTouching -> an index lookup in the captured regions, walked by Z, then X",
            "TileRect.Expand, Intersects and IsEmpty -> Expand, Intersects and IsEmpty over Rect, exception text left out",
            "RemoveRegion and EnsureRegion calls -> remove and add operations in call order",
            "Map after a failed rebake -> a separate managed assertion, never a portable row",
        },
    };

    internal static object Paths => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.MovementSources.Contains(pin) ||
            SourceInventory.CollisionSources.Contains(pin) ||
            pin.Path.EndsWith("/TilePathfinder.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileCoords.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> u32 operation, i32 plane count, counted queries, then the mapOracle patches",
            "TileCollisionMap and CanStep -> the frozen copies in mapOracle and movementOracle",
            "TileCoord -> Tile, TilePath -> Found, SearchWindow -> Window with new arrays, List.Reverse -> a reversed copy",
            "TilePathfinderScratch -> Counters with the deltas of one search, null map, goals and tiles refusals left out",
            "ArgumentOutOfRangeException -> fields 900 and 901, its value and message left out",
        },
    };

    internal static object PathWindows => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.MovementSources.Contains(pin) ||
            SourceInventory.CollisionSources.Contains(pin) ||
            pin.Path.EndsWith("/TilePathfinder.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileCoords.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> the one of pathOracle, with operations 3 and 4 for the sizes of its operations 1 and 2",
            "Searches -> pathOracle",
            "SearchWindow arrays and goalCells -> their lengths, Queue growth -> its limit of one entry per cell",
            "Flood -> its first CanStep from movementOracle, west from the start, or none when a goal is the start",
        },
    };

    internal static object Placement => new
    {
        sources = SourceInventory.Sources.Where(pin => pin.Path.EndsWith("/TileObjectPlacement.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileColliderBuilder.Objects.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldCatalogs.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileObject.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.Heights.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldSpace.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/PortableMath.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/portable_math.cpp", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> the worlds of the cell steps, each with its archetypes and the objects of each region, then attached or supplied queries that every world answers",
            "TileObject -> six words or null, TileObjectArchetype -> Archetype, ids -> one UTF-16 unit, 0 empty and -1 null",
            "YawRadians, PlanarBasis, LocalToWorld and YawOrientation -> the checked excerpts in TileOracleWitness, PortableMath -> TileOracleMath",
            "TileFootprint.Rotated, AnchorPlanar and AnchorPosition -> locals, HeightAt -> the frozen copy in latticeOracle",
            "AddWalkSurfaces -> its quarter turn test and orientation, null archetype -> an unresolved row with the slot and the object",
            "Local anchor -> not in O, the exact tile difference from the origin in the order of AnchorPlanar",
            "ArgumentOutOfRangeException, IndexOutOfRangeException and NullReferenceException -> fields 900 and 901",
        },
    };

    internal static object WalkRows => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.WalkSources.Contains(pin) ||
            pin.Path.EndsWith("/TileWalkSurface.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileObjectPlacement.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldCatalogs.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileObject.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.Heights.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldSpace.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> the worlds of the placement steps, each with the surface list of every archetype, then row or reach queries that every world answers",
            "TileWalkSurface -> Surface with a flag for a null slot, TileObject and TileObjectArchetype -> the copies in placementOracle",
            "ReachTiles -> a copy over the archetypes in list order, which cannot change the result",
            "Rows -> not in O, one per object and surface slot in the order of the loops in TryHeightAt and Raycast, without the search window",
            "Anchor, extents and top of a row -> the values that TryHighestCovering and Covers test a point against, yaw axes -> the checked excerpt in TileOracleWitness",
            "Validity -> whether any point can satisfy Covers, local anchor -> not in O, the exact tile difference from the region in the order of AnchorPlanar",
            "HeightAt -> the frozen copy in latticeOracle, read once per object at its first valid slot, its exceptions -> fields 900 and 901",
        },
    };

    internal static object WalkQueries => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.WalkSources.Contains(pin) ||
            SourceInventory.WalkRaySources.Contains(pin) || SourceInventory.GroundRaySources.Contains(pin) ||
            pin.Path.EndsWith("/TileWalkSurface.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileObjectPlacement.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldCatalogs.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileObject.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.Heights.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileCoords.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldSpace.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> the worlds of the walk row steps, then height or ray queries that every world answers",
            "Raycast -> a copy without the include and acceptPoint filters, TileHit -> the Hit of groundRayOracle",
            "ReachTiles and the DTOs -> walkRowsOracle, the archetype lookup -> placementOracle, HeightAt -> the frozen copy in latticeOracle",
            "GetRegion -> an index lookup in the captured regions, LoadedRegions -> their captured order",
            "AnchorPlanar and the TileWorldSpace conversions -> locals, PlanarBasis -> the checked excerpt in TileOracleWitness",
            "IntersectSlabs -> its part of IntersectAabb, without the exit distance",
            "ArgumentOutOfRangeException, IndexOutOfRangeException and NullReferenceException -> fields 900 and 901",
        },
    };

    internal static object Lowest => new
    {
        sources = SourceInventory.Sources.Where(pin => pin.Path.EndsWith("/TileCollisionBoxes.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.Heights.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileCoords.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldSpace.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> the worlds of the cell steps, then corner ranges or f64 world extents with a plane that every world answers",
            "TileLoadedCorners -> Corners, taken again for each query, TileWorldSpace.TileX and TileZ over double inlined",
            "CornerHeightCm, RequirePlane, LiftedCm and RegionCoord.Of -> the frozen copies in latticeOracle, UnsuppliedCornerHeightCm -> both of them",
            "Regions.Keys and GetRegion -> the captured regions in order, RegionCoord -> Key",
            "ArgumentOutOfRangeException and IndexOutOfRangeException -> fields 900 and 901",
        },
    };

    internal static object Boxes => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.BoxSources.Contains(pin) ||
            pin.Path.EndsWith("/TileCollisionBoxes.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileCollisionBox.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileColliderBuilder.Objects.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileObjectPlacement.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldCatalogs.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileObject.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.Heights.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldSpace.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> the worlds of the placement steps, each with the collision kind and box list of every archetype, then supplied, attached or region queries that every world answers",
            "TileCollisionBox -> Box with a flag for a null slot, TilePlacedCollisionBox -> PlacedBox, TileObject and TileObjectArchetype -> the copies in placementOracle",
            "AddObjects and AddBoxes -> their loops and Describes over the objects of one region and plane, without colliders, with the raw slots beside each box",
            "AnchorPlanar -> locals, PlanarBasis, YawRadians and YawOrientation -> the checked excerpts in TileOracleWitness, HeightAt -> the frozen copy in latticeOracle",
            "TileLoadedCorners and LowestCornerCm -> the frozen copies in lowestOracle, the corners taken again for each box",
            "IncludeBox, Include and Widened -> one loop and both steps in HoldsBox, FloatUlp -> its integer steps without the stored subnormals, float.IsFinite -> a test of the bits",
            "ArgumentOutOfRangeException, IndexOutOfRangeException and NullReferenceException -> fields 900 and 901",
        },
    };

    internal static object PhysicsRows => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.PhysicsRowSources.Contains(pin) ||
            pin.Path.EndsWith("/TileColliderBuilder.Objects.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileColliderBounds.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileCollisionBoxes.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWalkSurface.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileObjectPlacement.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldCatalogs.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileObject.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.Heights.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> the worlds of the walk row steps, each with the collision kind and box list of every archetype, then regions with a plane and a thickness that every world answers",
            "PlacedObjects -> the slots of one region and plane, OrderBy, ThenBy and ThenBy -> a stable insertion, the constant plane 0 -> the plane of the query",
            "AddObjects -> its loop over the archetypes that Describes takes, without the footprint and anchor tile boxes, their reads and Span, AddBoxes and TryPlace -> the frozen copy in boxesOracle",
            "AddWalkSurfaces -> a copy over the surface lists, AnchorPlanar -> locals, PlanarBasis, YawRadians and YawOrientation -> the checked excerpts in TileOracleWitness, HeightAt -> the frozen copy in latticeOracle",
            "HoldsBox and float.IsFinite -> the frozen copies in boxesOracle, TileWalkSurface -> Surface with a flag for a null slot",
            "TileCollider and provenance -> the TileColliderKind value, the raw slots, the object id, the pose and the half extents",
            "ArgumentOutOfRangeException, IndexOutOfRangeException and NullReferenceException -> fields 900 and 901",
        },
    };

    internal static object WaterMask => new
    {
        sources = SourceInventory.WaterSources.Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> u32 operation, then counted masks, each with its width, its height and one word per cell in X-fast order",
            "bool[x, z] -> the same array filled from the payload, TileRect -> Rect, the cell tuples -> Cell",
            "Components and Rectangles -> copies that return arrays, foreach over the cells -> an index loop",
            "Rows -> the list of Rectangles without bodies, then the lists of Components end to end with the offset and length of each",
            "ArgumentNullException for the mask left out",
        },
    };

    internal static object Water => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.WaterSources.Contains(pin) ||
            pin.Path.EndsWith("/TileGroundTriangles.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldCatalogs.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.Heights.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.Tiles.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileCoords.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileLayers.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileRegion.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> u32 operation, then the worlds of the cell steps, each with its materials and its unloaded regions, then queries that every world answers",
            "IsDrawable and GetUnderlay -> the frozen copies in cellsOracle, CornerHeightCm -> the one in latticeOracle, Components -> the one in waterMaskOracle",
            "TileWorldCatalogs.Material -> a search for the key, GroundMaterialKind -> its raw value",
            "Unloaded regions -> read past, because no legacy corner read looks at them",
            "TileWaterBody -> the rectangles of all bodies end to end, with the offset, the length and the height of each, the empty list without water -> no rows of either",
            "ArgumentNullException for the document and the catalogs left out",
            "ArgumentOutOfRangeException and IndexOutOfRangeException -> fields 900 and 901",
        },
    };

    internal static object Geometry => new
    {
        sources = SourceInventory.ClearanceSources.Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> u32 operation, counted meshes with counted positions and indices, and in sample steps the counted pitches of each mesh",
            "ClearanceMesh -> Mesh, IReadOnlyList -> array, its ArgumentException -> the parameter name and the element that the message names",
            "ForEachSample callback and List<Vector3> -> rows in visiting order, RequireSamplePitch ArgumentOutOfRangeException -> the parameter name",
            "Vector3 and its operators, Min, Max, Distance, Cross and Length -> the same System.Numerics members",
            "ArgumentNullException for the lists and the mesh left out",
        },
    };

    internal static object Solid => new
    {
        sources = SourceInventory.SolidSources.Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> u32 operation, then counted meshes, each with its cell size, u32 product mask and counted points",
            "ClearanceMesh and ClearanceSamples -> the copies in geometryOracle, mask -> samples at the cell size, then the solid",
            "ClearanceSolid -> Grid, its ArgumentOutOfRangeException -> the parameter name, ClearanceTooLargeException -> its Cells",
            "ForEachSample callback -> the sample list at half the cell size, Array.Fill -> a loop, SampleCell -> inlined in Mark",
            "ArgumentNullException for the mesh left out",
        },
    };

    internal static object Probe => new
    {
        sources = SourceInventory.ProbeSources.Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> u32 operation, then counted meshes with counted matrices, counted matrices alone, or counted placed pairs with their tolerances",
            "Matrix4x4.Invert, Vector3.Transform and Vector2 -> the same System.Numerics members, for inputs on which every form of them agrees",
            "ClearanceSamples and ClearanceSolid -> the copies in geometryOracle and solidOracle, ClearancePenetration -> Penetration",
            "The tuple of PlanarBounds -> out parameters, the ArgumentException of Deepest -> the parameter name",
            "ArgumentNullException for the samples and the solid left out",
        },
    };

    internal static object Plan => new
    {
        sources = SourceInventory.Sources.Where(pin => pin.Path.EndsWith("/TileWorldClearance.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldCatalogs.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> u32 operation, then counted worlds of settings, archetypes and regions with their object slots",
            "TileWorldDocument.AllObjects -> the slots of each region in payload order, object ids -> the count of slots from 1",
            "TileWorldCatalogs.Archetype -> a search by key that finds nothing for a null or empty one",
            "The Piece and Geometry dictionaries -> searches by ordinal equality in order of first use, OrderBy -> insertion by string.CompareOrdinal",
            "Rule issues -> one flag for each side, the issue of a blank reference -> a piece without an ordinal",
            "Mesh loading, solids, samples, placement and overlaps left out",
        },
    };

    internal static object ClearanceRules => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.ClearanceSources.Contains(pin) || SourceInventory.SolidSources.Contains(pin) ||
            SourceInventory.ProbeSources.Contains(pin) || pin.Path.EndsWith("/TileWorldClearance.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileObjectPlacement.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileObject.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileCoords.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.Heights.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldSpace.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> u32 operation, then counted worlds, each a world of the placement steps with its settings, ids, meshes, tags and mesh sources, or counted lists of i64 ids",
            "PlacedObjects, the tag tests and the order of the pieces -> the frozen copies in planOracle",
            "Piece and Geometry -> Prepared, built again for each piece instead of shared, ITileMeshGeometry.TryLoad -> the outcome and geometry of the source",
            "ClearanceMesh, ClearanceSamples, ClearanceSolid and ClearanceProbe -> the frozen copies in geometryOracle, solidOracle and probeOracle, ClearanceTooLargeException -> its Cells",
            "TileObjectPlacement.LocalToWorld -> the checked excerpt in TileOracleWitness, AnchorPosition -> locals, HeightAt and RegionCoord.Of -> the frozen copies in latticeOracle",
            "List<Placed>.Sort by id -> List<int>.Sort by the ids of the same objects, which makes the same comparisons",
            "Messages -> typed fields, a mesh reason -> a number with the cells, parameter or element behind it",
            "ArgumentOutOfRangeException and IndexOutOfRangeException of a placement -> fields 900 and 901 with the object that was being placed",
        },
    };

    internal static object ClearanceReports => new
    {
        sources = SourceInventory.Sources.Where(pin => pin.Path.EndsWith("/TileWorldClearance.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> u32 operation, then counted worlds as in clearanceRulesOracle, which evaluates them",
            "The tags in the message of RuleIssue, and both archetype keys and the tile of the obstacle in the message of OverlapIssue -> typed fields",
            "The MeshRef in the message of a mesh issue -> a field that keeps a blank reference as it is authored",
            "The order of ITileMeshGeometry.TryLoad -> the ordinal of the first load of the mesh of each failed piece",
        },
    };

    internal static object GroundChannels => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.LatticeSources.Contains(pin) || SourceInventory.CellSources.Contains(pin) ||
            pin.Path.EndsWith("/TileWorldDocument.Heights.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileCoords.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> u32 operation, the worlds of the cell steps with the known unloaded regions of the lattice steps before their regions, then region x, z and plane queries that every world answers",
            "CornerHeightCm and TryReadCornerHeight -> the frozen copies in latticeOracle, asked for each corner in both modes",
            "TryDescribe, LatticePosition, GetUnderlay and GetSettings -> the frozen copies in cellsOracle, asked for each cell",
            "GetOverlay, GetOverlayShape and GetOverlayRotation of a cell that draws nothing -> a lookup in the same layers",
            "RegionCoord.OriginX and OriginZ -> key times 64, a halo cell outside the signed 32-bit range -> a clear row",
        },
    };

    internal static object WaterChannels => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.WaterSources.Contains(pin) ||
            pin.Path.EndsWith("/TileWorldCatalogs.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/GroundMaterialAntiTiling.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/GroundMaterialFeather.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/GroundMaterialSteep.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileCoords.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload of build-materials -> u32 operation, then counted catalogs of counted materials, each optional text and scalar behind a u32 flag",
            "Command payload of build-water -> the one of waterOracle, under an operation of this family",
            "GroundMaterial, GroundMaterialFeather and GroundMaterialSteep -> Material, a missing record -> a clear flag and no values",
            "TileWorldCatalogs.Materials -> its entries, taken by ascending key, with the source and the file flag of each",
            "Collect -> the frozen copy in waterOracle, each answer behind its origin, with the surface before the rectangle range",
            "RegionCoord.OriginX and OriginZ -> key times 64",
        },
    };

    internal static object WalkChannels => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.WalkSources.Contains(pin) ||
            pin.Path.EndsWith("/TileWalkSurface.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileObjectPlacement.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileCoords.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> u32 operation, the worlds of the walk row steps, then region x, z and plane queries that every world answers",
            "Walk rows -> the rows of walkRowsOracle, asked for one region at a time, with the fields in the order of the channel and an absent one as zero",
            "RegionCoord.OriginX and OriginZ -> key times 64, which wraps, local anchor -> not in O, the exact tile difference from that origin",
            "Reach -> not in O, the valid rows of every resident region whose box meets the region, by region x, then z",
            "Box -> not in O, the extents and the yaw axes that Covers undoes, added up from the nearer and the farther end of each mesh axis in doubles",
        },
    };

    internal static object ObjectChannels => new
    {
        sources = SourceInventory.Sources.Where(pin => pin.Path.EndsWith("/TileObjectPlacement.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileObject.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldCatalogs.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileCoords.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload of build-objects -> u32 operation, the worlds of the placement steps, then region x, z and plane queries that every world answers. A key above 65535 is a code point of two units",
            "Command payload of build-archetypes -> u32 operation, then counted catalogs of counted archetypes, each text and tag list behind a u32 flag",
            "Command payload of describe-world -> u32 operation, then counted worlds: plane count, tile size, plane height, the residents and the unloaded regions",
            "TileObjectPlacement -> the frozen placement of placementOracle, asked for one slot at a time with the origin of its region, and an absent field as zero",
            "RegionCoord.OriginX and OriginZ -> key times 64, which wraps",
            "TileWorldCatalogs.Archetypes -> its entries by ordinal comparison of the lookup key, without the empty key that Archetype refuses, with the source and the file flag of each",
            "TileWorldDocument.Regions and UnloadedRegionHashes -> their keys by z, then x",
        },
    };

    internal static object Cover => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.CoverSources.Contains(pin) ||
            pin.Path.EndsWith("/TileTriangulation.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileGroundTriangles.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.Heights.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldDocument.Tiles.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldSpace.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldCatalogs.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileCoords.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileLayers.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload -> u32 operation, then counted worlds: a world of the placement steps, the collision kind and tags of each archetype, the tags of each object, materials as key, id and kind, unloaded regions and foliage layers. Queries of region x and z, layer, smooth normals, world x and z follow, which every world answers",
            "TileWorldDocument -> the 16 tiles around a point with their corner heights, from the frozen copies in latticeOracle and cellsOracle",
            "TileFoliageSurface.IndexObjects and TileCoverObjectIndex.Capture -> one look at every object for each question, without the sets of tiles and the door list",
            "TileFootprint.Of and Rotated -> copies, TileRect -> far edges in 64 bits, where it throws past the last tile, TileOverlayShape and TileSettings -> their numbers",
            "TileFoliageSurface.SampleDetailed and its rules, TileGroundMesher.CornerNormal -> copies over plain values, TileTriangulation and TileGroundTriangles -> copies, so that a project without the native bridge can compile them",
            "Vector2 of a point inside a tile -> Plan, GroundMaterialKind -> the list of the water keys, TileFoliageRejection -> Reason with the same numbers",
            "ArgumentException for a point that is not finite left out, InvalidOperationException for a point without a triangle -> fields 900 and 901",
        },
    };

    internal static object CoverChannels => new
    {
        sources = SourceInventory.Sources.Where(pin => SourceInventory.CoverChannelSources.Contains(pin) ||
            pin.Path.EndsWith("/TileFoliageLayer.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldCatalogs.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileCoverObjectIndex.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileFoliageSurface.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldSpace.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileCoords.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "Command payload of build-cover -> u32 operation, then counted worlds: a world of coverOracle, the seed, spacing, scales, root offset and counted models of each layer, and whether the captured build gives other rows. Queries of region x and z, smooth normals and a quality follow, which every world answers",
            "Command payload of lay-lattice -> u32 operation, then counted rows of region x and z, tile size and spacing",
            "Command payload of transform-cover -> u32 operation, then counted rows of position, normal, scale and yaw with the 16 elements that .NET 10 made of them on macOS with ARM64",
            "TileCoverBuildInput.Generate -> each layer over the frozen sample of coverOracle, GroundCoverBatch -> the rows of its instances with their layer, model, normal, scale and yaw instead of the matrix",
            "TileCoverBuildInput.Capture -> the objects cut to one tile outside the region, and the doors that reach it",
            "GroundCoverDistribution.Run -> copies of its area, lattice, limit and scan. The observer is left out",
            "GroundCoverCandidateEvaluator.Decide -> the arithmetic of native/src/worlddata/terrain/cover.cpp, with the managed SurfaceTransform copied",
            "ArgumentException of an area, an address or the limit -> state 2, an area without a width or a depth -> state 1",
            "A turned element of a matrix -> whether it is within three steps of the scale of the held one, and natively within one",
        },
    };

    internal static object Interiors => new
    {
        sources = SourceInventory.CollectorSources.Select(pin => new { path = pin.Path, blob = pin.Blob }),
        excerpts = SourceInventory.CollectorExcerpts.Select(part => new { path = part.Path, first = part.First.Trim(), lines = part.Lines, sha256 = part.Sha256 }),
        substitutions = new[]
        {
            "Command payload of collect-interiors -> u32 operation, then counted worlds: a world of the placement steps, then collision kind, record id key and mesh key of each archetype. Counted mesh sets of counted meshes follow, each with its key, positions and indices, then windows as mesh set, least x and z, cell size and cells, which every world answers",
            "Command payload of fill-interior -> u32 operation, the worlds of the cells steps, then the seeds as x, z and plane, which every world answers",
            "TileWorldInteriors.Collect, CellSizeFor and LastIssues -> called as they are, over a live document and catalogs of the payload. Generation refuses a checkout in which one of the sources is not the pinned one, an excerpt is another one or a live row does not keep what it is given. The rest of TileWorldDocument.cs and TileWorldCatalogs.cs is that of the checkout",
            "Arrays of a plane -> layers in native memory. The files that hold and read them are pinned as reviewed and not as they stand in O. The rows of the steps are those that the collector of O gave",
            "ITileMeshGeometry -> the mesh set of the window, so that a mesh can change without an edit of the document",
            "TileWorldIssue -> code, tile, and the object id and archetype from the start of the message",
            "TileInteriorFill.Rebuild -> a copy over the settings of plain regions that reads the seed itself, with its tiles as runs along x",
            "Exceptions of GetSettings -> the reason and the region of the native refusal",
        },
    };

    internal static object PublicationContract => new
    {
        sources = SourceInventory.Sources.Where(pin => pin.Path.EndsWith("/TileWorldDocument.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileWorldCatalogs.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileRegion.cs", StringComparison.Ordinal) ||
            pin.Path.EndsWith("/TileLayers.cs", StringComparison.Ordinal))
            .Select(pin => new { path = pin.Path, blob = pin.Blob }),
        substitutions = new[]
        {
            "TileWorldDocument -> frozen single-plane residents A(0,0) and B(1,0), B height 7 edited to 37",
            "TileWorldCatalogs -> two distinct empty selections, then explicit none",
            "Contract only. Generation, catalog presence, transport, refusal and admitted B height",
            "Full, scoped A, held full, repair, repeat, switch, clear, wrong owner, bad order, bad final upsert",
            "Unchanged after failure, heights only, refused region and identity, held after destruction",
        },
    };
}
