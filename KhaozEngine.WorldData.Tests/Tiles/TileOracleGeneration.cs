using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Text;
using System.Text.Json;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileOracleGeneration
{
    [Fact]
    [Trait("Category", "Diagnostic")]
    public void Regenerate()
    {
        string? control = Environment.GetEnvironmentVariable("M5_ORACLE_O");
        string? output = Environment.GetEnvironmentVariable("M5_ORACLE_OUT");
        Assert.Equal(SourceInventory.Control, control);
        Assert.True(output is not null && Path.IsPathFullyQualified(output));
        DirectoryInfo destination = PhysicalDirectory(new DirectoryInfo(output!));
        Assert.True(destination.Exists);
        Assert.Empty(destination.EnumerateFileSystemInfos());

        string root = Git("rev-parse", "--show-toplevel");
        foreach (string entry in Git("worktree", "list", "--porcelain", "-z").Split('\0'))
        {
            if (!entry.StartsWith("worktree ", StringComparison.Ordinal)) continue;
            string checkout = PhysicalDirectory(new DirectoryInfo(entry[9..])).FullName;
            string relative = Path.GetRelativePath(checkout, destination.FullName);
            Assert.True(Path.IsPathRooted(relative) || relative == ".." ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal));
        }

        Assert.Equal("commit", Git("cat-file", "-t", SourceInventory.Control));
        Assert.Equal(SourceInventory.ControlTree, Git("rev-parse", SourceInventory.Control + "^{tree}"));
        string fixtures = Path.Combine(root, "native", "tests", "fixtures", "tiles");
        using var inventory = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(fixtures, "inventory.json")));
        Assert.Equal(SourceInventory.Control, inventory.RootElement.GetProperty("control").GetString());
        Assert.Equal(SourceInventory.ControlTree, inventory.RootElement.GetProperty("tree").GetString());
        Assert.Equal(TileRowCodec.Schema, inventory.RootElement.GetProperty("schema").GetUInt32());

        string[][] source = SourceInventory.Sources.Select(pin =>
        {
            string reference = $"{SourceInventory.Control}:{pin.Path}";
            Assert.Equal(pin.Blob, Git("rev-parse", reference));
            byte[] bytes = GitBytes("show", reference);
            Assert.Equal(pin.Sha256, TileOracleRunner.Hash(bytes));
            return Encoding.UTF8.GetString(bytes).Split('\n');
        }).ToArray();
        SourceInventory.VerifyExcerpts(source, File.ReadAllText(Path.Combine(root, SourceInventory.WitnessFile)));
        Assert.Null(TileOracleDependencies.Check());

        TileCommand[] common = TileOracleRunner.Common(fixtures);
        TileCommand[] pending = TileOracleRunner.Pending(fixtures).ToArray();
        CheckInventory(common, pending);
        TileProductStep[] products = TileInventory.Reviewed(fixtures);
        Assert.Equal(products.Select(product => product.Step),
            common.Where(TileOracleRunner.IsProduct).Select(command => command.Step));
        var reviewed = products.ToDictionary(product => product.Step);

        TileRowFrame[] frames = common.Select(command => Frame(command, portable: true)).ToArray();
        byte[] trace = Stream(common.Length, writer =>
        {
            foreach (TileCommand command in common)
            {
                writer.Write(command.Step);
                writer.Write((uint)command.Opcode);
                writer.Write((uint)command.Payload.Length);
                writer.Write(command.Payload);
            }
        });
        byte[] expected = Stream(common.Length, writer =>
        {
            foreach (TileRowFrame frame in frames)
                writer.Write(frame.Bytes);
        });

        Assert.Equal(SourceInventory.CatalogSchemaSources[0].Sha256,
            TileOracleRunner.Hash(Encoding.UTF8.GetBytes(CatalogSchemaOracle.Schema.ReplaceLineEndings("\n"))));
        using var cases = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(fixtures, "format1", "cases.json")));
        var duplicate = cases.RootElement.EnumerateArray().Single(row => row.TryGetProperty("third", out _));
        string third = duplicate.GetProperty("third").GetString()!;
        var manifest = new
        {
            control = SourceInventory.Control,
            tree = SourceInventory.ControlTree,
            schema = TileRowCodec.Schema,
            opcodeVersion = 1,
            families = Enum.GetValues<TileOpcode>().Select(opcode => new
            {
                name = opcode.ToString(),
                opcode = (uint)opcode,
                first = Math.Max(1u, ((uint)opcode - 1) * TileOracleRunner.FamilyWidth),
                last = (uint)opcode * TileOracleRunner.FamilyWidth - 1,
                commonCount = common.Count(command => command.Opcode == opcode),
                pendingCount = pending.Count(command => command.Opcode == opcode),
            }),
            commonCount = common.Length,
            engineFormat = EngineFormatInventory(root, common, pending),
            formatCasesSha256 = TileOracleRunner.Hash(File.ReadAllBytes(Path.Combine(fixtures, "format1", "cases.json"))),
            oracleApi = new
            {
                portableMath = new[] { "PortableMath.Sin(System.Single)", "PortableMath.Cos(System.Single)" },
                liveComparison = new[] { "TileWorldFile.Load", "TileWorldFile.Save" },
                rerouted = new[] { "HeightAt", "TryDescribe", "LatticePosition", "AnchorPosition", "IsWater", "CanStep" },
            },
            manifestOracle = new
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
            },
            metadataOracle = new
            {
                sources = SourceInventory.MetadataSources.Select(pin => new { path = pin.Path, blob = pin.Blob }),
                substitutions = new[]
                {
                    "Header includes detached Layer, Archetype, Clearance and Rule DTO arrays",
                    "TileFoliageLayer and TileClearanceSettings constructors -> MetadataOracle validation and normalization",
                    "TileWorldSource.Open -> ordinal index rows, family and BCL exceptions -> cause and typed identifiers",
                },
            },
            regionOracle = new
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
            },
            catalogSchemaOracle = new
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
            },
            catalogOracle = new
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
            },
            liveOracle = new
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
            },
            identityOracle = new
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
            },
            residencyOracle = new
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
            },
            coordinatesOracle = new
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
            },
            latticeOracle = new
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
            },
            cellsOracle = new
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
            },
            meshOracle = new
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
            },
            drawnOracle = new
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
            },
            groundRayOracle = new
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
            },
            mapOracle = new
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
            },
            movementOracle = new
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
            },
            bakeOracle = new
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
            },
            pathOracle = new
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
            },
            publicationContract = new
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
            },
            originalReadback = new
            {
                executingSides = new[] { "managed-original", "native-format" },
                steps = common.Where(TileOracleRunner.OriginalReadback).Select(command => command.Step),
                catalogSteps = common.Where(TileOracleRunner.CatalogReadback).Select(command => command.Step),
                catalogFiles = cases.RootElement.EnumerateArray()
                    .Where(row => row.TryGetProperty("catalog", out _) && row.TryGetProperty("fileHex", out _))
                    .Select(row => new { step = row.GetProperty("step").GetUInt32(), raw = row.GetProperty("fileHex").GetString() }),
                materializationSteps = new[] { 4001, 5105, 6201, 6205 },
                orderedFileMerge = new { duplicateStep = duplicate.GetProperty("step").GetUInt32(), third,
                    sha256 = TileOracleRunner.Hash(File.ReadAllBytes(Path.Combine(fixtures, "format1", third))) },
            },
            companions = new
            {
                managed = new
                {
                    callbacks = "TileTraceTests.TileTraceMatchesGolden",
                    residency = "TileTraceTests.TileTraceMatchesGolden",
                    selection = "TileBridgeTests.EqualCatalogsSwitchClearAndReselectOnOneLineage",
                    capture = "TileBridgeTests.FailedCaptureCannotServeAnOldMatchOrReplayTheCommittedBase",
                    unchanged = "TileBridgeTests.UnchangedReaderFinishesWhileTheSlowWriterHoldsTheGate",
                    retirement = "TileBridgeTests.RetirementBetweenComparisonAndBorrowRetriesTheNewPublication",
                    directEdit = "TileBridgeTests.CleanSaveDoesNotHideDirectChangesAndNarrowReadsCannotExpandThroughAFullHit",
                    height = "TileBridgeTests.HeightOnlyBorrowStillDeniesCopyAndIdentityAfterNullMarkerRepair",
                    recapture = "TileBridgeTests.MatchingRecaptureAdoptsThePendingGenerationExactlyOnce",
                    adoption = "TileBridgeTests.FailedAdoptionKeepsTheCommitPendingUntilTheNextReadFinishesItOnce",
                    repair = "TileBridgeTests.FurtherEditAfterFailureKeepsTheSwitchedCatalogAndOldBorrowSeparate",
                    sparse = "TileBridgeTests.KnownOnlyDeletionSurvivesScopedAdoptionAndFailedFullCapture",
                    reload = "TileResidencyTests.KeyedReloadRequiresHeaderAndRemovesTheAdoptedSourceWithResidencyCause",
                    layout = "TileLayoutTests.RecordsMatchC11Layout",
                    refusal = "TilePatchTests.PartialHeightRefusalRetainsFieldAcrossShortRetryAndReleasesEvenWhenTranslationFails",
                    lineage = "TilePatchTests.EqualGenerationsAndEqualCatalogsDoNotSubstituteForRetainedOwner",
                    missing = "TileFormatParityTests.ReuseAndMissPrecedeFileIoAndFailedLoadKeepsThePublishedBody",
                    owner = "TileFormatParityTests.DuplicateOwnerWinsBeforeBrokenThirdCatalog",
                    canonical = "TileFormatParityTests.CanonicalTreeSurvivesIndependentReconstruction",
                    migrated = "TileFormatParityTests.LegacyTreeRestoresPlaneHeightBeforeReconstruction",
                    normalized = "TileFormatParityTests.NoncanonicalLayersNormalizeOnForcedSave",
                    streaming = "TileFormatParityTests.ComparisonReadsPreserveDirtyOnlySavesAndRollback",
                    productScope = "TileProductReadTests.NarrowBorrowCannotSpendFullCoverage",
                    productRefresh = "TileProductReadTests.EarlierPairStaysOnItsPublicationAcrossRefreshAndDisposal",
                    productAccess = "TileProductReadTests.ValuesThatFailOnlyWhenReachedLeaveTheirWorldAdmissible",
                    strictOwner = "TileLatticeParityTests.StrictOwnerStopsAtKnownUnloaded",
                    farHeight = "TileLatticeParityTests.HeightsFollowTheLiveReadPastTheLattice",
                    authoredSplit = "TileCellsParityTests.MissingOverlayKeepsAuthoredDiagonal",
                    liveCells = "TileCellsParityTests.EveryShapeTurnAndSettingByteMatchesTheLiveCell",
                    localMesh = "TileMeshParityTests.MeshKeepsOrderedRegionLocalVertices",
                    liveMesh = "TileMeshParityTests.WholeRegionMeshMatchesTheLiveBuildAcrossItsSeams",
                    drawnSplit = "TileDrawnParityTests.DrawnHeightDoesNotInterpolateAcrossTheSplit",
                    liveDrawn = "TileDrawnParityTests.SamplesFollowTheLiveSurfaceAcrossCutsAndSeams",
                    rayCrossing = "TileGroundRayParityTests.EqualCrossingVisitsZFirst",
                    liveRays = "TileGroundRayParityTests.RaysFollowTheLivePickAcrossCutsAndSeams",
                    mapAdmission = "TileMapParityTests.MapRejectsWorldAndReaderWriterSubstitution",
                    mapCopy = "TileMapParityTests.CopiesKeepTheLiveKeyOrderAndFlagsAfterLaterPatchesAndTeardown",
                    farWall = "TileMovementParityTests.DestinationWallStopsAnOtherwiseOpenStep",
                    everyFlag = "TileMovementParityTests.EachFlagNearABodyAnswersAsTheLiveMap",
                    mapRepair = "TileMapBridgeTests.FailedMapCaptureRepairsBeforeReusingAnOldMatch",
                    mapRefused = "TileMapBridgeTests.RefusedPatchKeepsEveryChangeForTheNextRead",
                    mapSteps = "TileMapBridgeTests.MirroredEditsAnswerEveryCollisionStepAsTheOracle",
                    mapUnchanged = "TileMapBridgeTests.EditsThatChangeNothingStayOffTheWriterAndWarmReadsAllocateNothing",
                    mapRestored = "TileMapBridgeTests.RestoredRegionsKeepTheGenerationThatAlreadyHoldsThem",
                    mapBorrow = "TileMapBridgeTests.EndedMapReadsCannotReleaseAnotherBorrow",
                    mapRefresh = "TileMapBridgeTests.ReadersThatWaitForARefreshShareItsPublication",
                    mapRetry = "TileMapBridgeTests.ReaderCaughtByAnEditRetriesOnTheNewPublication",
                    hiddenGround = "TileBakeParityTests.FullBakeRetainsHiddenGroundAndDropsSpill",
                    liveBake = "TileBakeParityTests.EveryKindAndTurnAlongTheSeamsMatchesTheLiveBake",
                    failedBake = "TileBakeParityTests.FailedBakesNameTheirRegionAndLeaveTheWorldReadable",
                },
                native = new
                {
                    scope = "TilesPatch", format = "TilesFormat", restart = "TilesCatalogFailure",
                    layout = "TilesLayout", refusal = "TilesWire", product = "TilesProductRead",
                    lattice = "TilesLattice", cells = "TilesCells", mesh = "TilesMesh",
                    drawn = "TilesDrawn",
                    groundRay = "TilesGroundRay",
                    map = "TilesMapAbi",
                    movement = "TilesMovement",
                    bake = "TilesBake",
                    path = "TilesPath",
                },
            },
            residencyCanonical = new[] { ResidencyOracle.Canonical(1), ResidencyOracle.Canonical(9) },
            common = common.Select(Entry),
            pending = pending.Select(Entry),
        };

        object Entry(TileCommand command) => new
        {
            step = command.Step,
            opcode = (uint)command.Opcode,
            operation = reviewed.GetValueOrDefault(command.Step)?.Operation,
            @case = reviewed.GetValueOrDefault(command.Step)?.Case,
            pair = reviewed.GetValueOrDefault(command.Step)?.Pair,
            phase = reviewed.GetValueOrDefault(command.Step)?.Phase,
            executingSides = TileOracleRunner.ExecutingSides(command),
            nativeInput = TileOracleRunner.NativeHeaderInput(command),
            liveCanonical = command.Opcode == TileOpcode.Live ? LiveOracle.Canonical(command.Step) : null,
            liveInput = command.Opcode == TileOpcode.Live ? Convert.ToHexStringLower(Frame(command).Bytes.AsSpan(4)) : null,
            input = Convert.ToHexStringLower(command.Payload),
            expected = Convert.ToHexStringLower(Frame(command).Bytes),
        };
        string json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true, NewLine = "\n", DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull }) + "\n";
        Assert.DoesNotContain('\r', json);
        string digests = TileOracleRunner.Digests(common, frames);
        File.WriteAllText(Path.Combine(destination.FullName, "inventory.json"), json);
        File.WriteAllBytes(Path.Combine(destination.FullName, "tiles.trace"), trace);
        File.WriteAllBytes(Path.Combine(destination.FullName, "tiles.expected"), expected);
        File.WriteAllText(Path.Combine(destination.FullName, "tiles.sha256"), digests);
    }

    private static object EngineFormatInventory(string root, TileCommand[] common, TileCommand[] pending)
    {
        string[] shipped = Git("-C", root, "ls-files", "--", "*world.json", "*/regions/r_*.json", "*tileworld*.json",
            "KhaozEngine.TileWorld.Tests/*.json").Split('\n');
        Assert.Equal(new[]
        {
            "KhaozEngine.TileWorld/tileworld.catalog.schema.json",
            "native/tests/fixtures/tiles/format1/regions/r_-1_0.json",
            "native/tests/fixtures/tiles/format1/world.json",
        }, shipped);

        const string tests = "KhaozEngine.TileWorld.Tests/TileWorld/";
        var migrations = common.Concat(pending).Where(c => c.Opcode == TileOpcode.Migration)
            .Select(TileOracleRunner.MigrationCase).ToArray();
        Assert.Equal(new[] { tests + "TileWorldFileTests.cs", tests + "TileWorldManifestRefusalTests.cs" },
            Git("-C", root, "grep", "-l", "-w", "RegisterMigration", "--", "KhaozEngine.TileWorld.Tests/*.cs").Split('\n'));
        CheckMigrationSource("TileWorldFileTests.cs", 134, 155, (3005, 0, 5));
        CheckMigrationSource("TileWorldManifestRefusalTests.cs", 104, 125, (3003, 0, 3), (3006, 0, 6));
        Assert.Equal(new[] { tests + "TilePrefabTests.cs", tests + "TileWorldFileTests.cs" },
            Git("-C", root, "grep", "-l", "-F", "TilePrefabFile.", "--", tests + "*.cs").Split('\n'));

        return new
        {
            files = new[] { "cases.json", "catalog-a.json", "catalog-b.json", "catalog-c.json", "legacy.json",
                "metadata.json", "regions/r_-1_0.json", "schema-cases.json", "world.json" },
            input = "format1/cases.json and schema-cases.json supply bytes. Matching common and pending steps carry expected fields or typed refusals.",
            families = new[]
            {
                Family("manifest", 2001, 2042, "header", "TileWorldManifestRefusalTests", "TileWorldFileTests"),
                Family("migration", 3001, 3006, "prepared header or callback failure", "TileWorldFileTests", "TileWorldManifestRefusalTests"),
                Family("metadata", 4001, 4069, "streaming index and settings", "TileFoliageLayerPersistenceTests",
                    "TileFoliageLayerRefusalTests", "TileWorldClearanceSettingsTests", "TileWorldSourceTests"),
                Family("region", 5001, 5105, "raw hash and detached layers, objects and markers", "TileWorldFileTests"),
                Family("schema", 6001, 6127, "ordered findings", "TileWorldSchemaTests", "TileWorldCatalogsTests"),
                Family("catalog", 6201, 6255, "ordered sources and effective catalog", "TileWorldCatalogsTests",
                    "GroundMaterialSteepTests", "GroundMaterialReliefTests", "TileCollisionBoxCatalogTests"),
                Family("identity", 8001, 8007, "scheme 2", "TileWorldHashTests"),
            },
            migrations = new[]
            {
                new { step = 3001, from = -1, action = 1, outcome = "replace, set id, accept" },
                new { step = 3002, from = -1, action = 2, outcome = "replace, ManifestMigrationMissing at 0" },
                new { step = 3003, from = 0, action = 3, outcome = "ManifestMigrationReturnedNull" },
                new { step = 3004, from = 0, action = 4, outcome = "same callback exception" },
                new { step = 3005, from = 0, action = 5, outcome = "set plane height, accept" },
                new { step = 3006, from = 0, action = 6, outcome = "return unchanged, accept" },
            },
            saves = new[]
            {
                new { id = "canonical", source = "CanonicalWorld", outcome = "forced and dirty-only equal source" },
                new { id = "migrated", source = "3005 with body 5105", outcome = "forced equals control, clean body reused" },
                new { id = "normalized", source = "5001", outcome = "null marker key refused, planes alone normalize on forced save" },
                new { id = "streaming", source = "CanonicalWorld", outcome = "clean edits, dirty save, unload, failed load and save, delete, restore" },
            },
            managedOnly = new[]
            {
                "TileWorldFileTests.Loaded_layers_keep_the_source_plane_and_layer_on_refusal(prefab=true)",
                "TilePrefabTests standalone TilePrefabFile reads and writes",
            },
        };

        static object Family(string id, int first, int last, string projection, params string[] sources) =>
            new { id, first, last, projection, sources };

        void CheckMigrationSource(string file, int first, int last, params (uint Step, int From, byte Action)[] cases)
        {
            // Pin each attributed test and its whole body at the control revision, independent of its current line numbers.
            string path = tests + file;
            var original = Git("show", $"{SourceInventory.Control}:{path}").Split('\n');
            string excerpt = string.Join('\n', original[(first - 1)..last]);
            string source = File.ReadAllText(Path.Combine(root, path)).ReplaceLineEndings("\n");
            int start = source.IndexOf(excerpt, StringComparison.Ordinal);
            Assert.True(start >= 0, $"Review the shipped migration cases in {path} against the control at lines {first} to {last}.");
            Assert.DoesNotContain("RegisterMigration", source.Remove(start, excerpt.Length), StringComparison.Ordinal);
            Assert.NotEmpty(cases);
            Assert.All(cases, item => Assert.Contains(item, migrations));
        }
    }

    private static void CheckInventory(TileCommand[] common, TileCommand[] pending)
    {
        Assert.NotEmpty(common);
        Assert.Equal(TileOracleRunner.CommonFamilies(), common.Select(command => command.Opcode).Distinct());
        TileCommand[] all = [.. common, .. pending];
        Assert.Equal(all.Length, all.Select(command => command.Step).Distinct().Count());
        Assert.All(all, command => Assert.True(TileOracleRunner.InFamily(command.Step, command.Opcode)));
    }

    private static TileRowFrame Frame(TileCommand command, bool portable = false)
    {
        TileRow[] rows = portable ? TileOracleRunner.Portable(command) : TileOracleRunner.Evaluate(command);
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write(command.Step);
        writer.Write((uint)rows.Length);
        foreach (TileRow row in rows)
        {
            byte[] payload = row.Present ? Value(row) : [];
            writer.Write(row.Id);
            writer.Write((byte)row.Type);
            writer.Write(row.Present ? (byte)1 : (byte)0);
            writer.Write((uint)payload.Length);
            writer.Write(payload);
        }
        return new(command.Step, [], buffer.ToArray());
    }

    private static byte[] Value(TileRow row)
    {
        using var value = new MemoryStream();
        using var writer = new BinaryWriter(value);
        switch (row.Type)
        {
            case TileFieldType.Bool:
            case TileFieldType.U8:
            case TileFieldType.I8:
                writer.Write((byte)row.Bits);
                break;
            case TileFieldType.I16:
            case TileFieldType.U16:
                writer.Write((ushort)row.Bits);
                break;
            case TileFieldType.I32:
            case TileFieldType.U32:
            case TileFieldType.F32:
                writer.Write((uint)row.Bits);
                break;
            case TileFieldType.I64:
            case TileFieldType.U64:
            case TileFieldType.F64:
                writer.Write(row.Bits);
                break;
            case TileFieldType.Utf8:
                writer.Write(new UTF8Encoding(false, true).GetBytes(row.Text!));
                break;
            case TileFieldType.RawUtf16LE:
                foreach (char codeUnit in row.Text!) writer.Write((ushort)codeUnit);
                break;
            case TileFieldType.Bytes:
            case TileFieldType.Sha256:
                writer.Write(row.Bytes!);
                break;
            default:
                throw new InvalidDataException($"No golden encoding for {row.Type}.");
        }
        return value.ToArray();
    }

    private static byte[] Stream(int count, Action<BinaryWriter> writeFrames)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write("KETT"u8);
        writer.Write(TileRowCodec.Schema);
        writer.Write(Convert.FromHexString(SourceInventory.Control));
        writer.Write((uint)count);
        writeFrames(writer);
        return buffer.ToArray();
    }

    private static DirectoryInfo PhysicalDirectory(DirectoryInfo path)
    {
        if (path.Parent is not { } parent)
            return path;
        var resolved = new DirectoryInfo(Path.Combine(PhysicalDirectory(parent).FullName, path.Name));
        return resolved.ResolveLinkTarget(returnFinalTarget: true) is DirectoryInfo target ? target : resolved;
    }

    private static string Git(params string[] arguments) => Encoding.UTF8.GetString(GitBytes(arguments)).TrimEnd('\r', '\n');

    private static byte[] GitBytes(params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { RedirectStandardOutput = true, UseShellExecute = false };
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        start.Environment["GIT_NO_REPLACE_OBJECTS"] = "1";
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);

        using var git = Process.Start(start)!;
        using var output = new MemoryStream();
        git.StandardOutput.BaseStream.CopyTo(output);
        git.WaitForExit();
        if (git.ExitCode != 0)
            throw new InvalidDataException($"Git exited {git.ExitCode} while running {string.Join(' ', arguments)}.");
        return output.ToArray();
    }
}
