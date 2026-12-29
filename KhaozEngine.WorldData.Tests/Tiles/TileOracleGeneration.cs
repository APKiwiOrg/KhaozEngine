using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Text;
using System.Text.Json;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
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
        // The interior oracle calls the collector of this checkout, so what it runs has to be the reviewed code.
        Assert.All(SourceInventory.CollectorSources, pin => Assert.Equal(pin.Blob, Git("hash-object", Path.Combine(root, pin.Path))));
        SourceInventory.VerifyCollector(source, root);
        CheckCollectorRows();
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
            families = TileInventory.Families.Select((name, index) => new
            {
                name,
                opcode = (uint)index + 1,
                first = Math.Max(1u, (uint)index * TileOracleRunner.FamilyWidth),
                last = ((uint)index + 1) * TileOracleRunner.FamilyWidth - 1,
                commonCount = common.Count(command => (uint)command.Opcode == (uint)index + 1),
                pendingCount = pending.Count(command => (uint)command.Opcode == (uint)index + 1),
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
            manifestOracle = TileOracleProvenance.Manifest,
            metadataOracle = TileOracleProvenance.Metadata,
            regionOracle = TileOracleProvenance.Region,
            catalogSchemaOracle = TileOracleProvenance.CatalogSchema(fixtures),
            catalogOracle = TileOracleProvenance.Catalog,
            identityOracle = TileOracleProvenance.Identity,
            residencyOracle = TileOracleProvenance.Residency,
            coordinatesOracle = TileOracleProvenance.Coordinates,
            latticeOracle = TileOracleProvenance.Lattice,
            cellsOracle = TileOracleProvenance.Cells,
            meshOracle = TileOracleProvenance.Mesh,
            drawnOracle = TileOracleProvenance.Drawn,
            groundRayOracle = TileOracleProvenance.GroundRay,
            mapOracle = TileOracleProvenance.Map,
            movementOracle = TileOracleProvenance.Movement,
            bakeOracle = TileOracleProvenance.Bake,
            rebakeOracle = TileOracleProvenance.Rebake,
            pathOracle = TileOracleProvenance.Paths,
            pathWireOracle = TileOracleProvenance.PathWindows,
            placementOracle = TileOracleProvenance.Placement,
            walkRowsOracle = TileOracleProvenance.WalkRows,
            walkOracle = TileOracleProvenance.WalkQueries,
            lowestOracle = TileOracleProvenance.Lowest,
            boxesOracle = TileOracleProvenance.Boxes,
            physicsRowsOracle = TileOracleProvenance.PhysicsRows,
            waterMaskOracle = TileOracleProvenance.WaterMask,
            waterOracle = TileOracleProvenance.Water,
            geometryOracle = TileOracleProvenance.Geometry,
            solidOracle = TileOracleProvenance.Solid,
            probeOracle = TileOracleProvenance.Probe,
            planOracle = TileOracleProvenance.Plan,
            clearanceRulesOracle = TileOracleProvenance.ClearanceRules,
            clearanceOracle = TileOracleProvenance.ClearanceReports,
            groundChannelOracle = TileOracleProvenance.GroundChannels,
            waterChannelOracle = TileOracleProvenance.WaterChannels,
            walkChannelOracle = TileOracleProvenance.WalkChannels,
            objectChannelOracle = TileOracleProvenance.ObjectChannels,
            coverOracle = TileOracleProvenance.Cover,
            coverChannelOracle = TileOracleProvenance.CoverChannels,
            interiorOracle = TileOracleProvenance.Interiors,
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
                    selection = "TileNativeWorldTests.EqualCatalogsReuseTheVersionAndRememberTheLastSelection",
                    capture = "TileNativeWorldTests.AnUncertainPrepareReturnsToTheShownBasisAndKeepsEarlierHolds(basis: \"shown\")",
                    unchanged = "TileRendererLeaseTests.ARendererCanReadItsVersionWhileTheDocumentPreparesShowsAndAbandons",
                    retirement = "TileRendererLeaseTests.ASecondDisposeLeavesTheNextLeaseAlone",
                    directEdit = "TileNativeWorldTests.IncrementalQuestionsMatchTheManagedWorldAndAFreshNativeTwin",
                    adoption = "TileNativeWorldTests.AnUncertainPublishRecoversTheVersionNativeAlreadyShows(hasShown: True)",
                    repair = "TileNativeWorldCauseTests.AnAbandonedPrepareRetriesTheCurrentCatalogAndKnownRegionEdits(deleteKnown: False)",
                    knownDeletion = "TileNativeWorldCauseTests.AnAbandonedPrepareRetriesTheCurrentCatalogAndKnownRegionEdits(deleteKnown: True)",
                    reload = "TileNativeWorldCauseTests.LoadingAKnownRegionRemovesItsSourceWithResidencyCause",
                    layout = "TileLayoutTests.RecordsMatchC11Layout",
                    refusal = "TileNativeWorldTests.TranslatingAFullVersionFieldsRefusalAlwaysReleasesItsDetail(wrongReason: null)",
                    refusalUnknown = "TileNativeWorldTests.TranslatingAFullVersionFieldsRefusalAlwaysReleasesItsDetail(wrongReason: 4294967295)",
                    lineage = "TileNativeWorldTests.StaleBaseAbandonsHiddenVersionsAndResetsOnlyForAForeignShow(foreignShown: True, duringPublish: False)",
                    missing = "TileFormatParityTests.ReuseAndMissPrecedeFileIoAndFailedLoadKeepsThePublishedBody",
                    owner = "TileFormatParityTests.DuplicateOwnerWinsBeforeBrokenThirdCatalog",
                    canonical = "TileFormatParityTests.CanonicalTreeSurvivesIndependentReconstruction",
                    migrated = "TileFormatParityTests.LegacyTreeRestoresPlaneHeightBeforeReconstruction",
                    normalized = "TileFormatParityTests.NoncanonicalLayersNormalizeOnForcedSave",
                    streaming = "TileFormatParityTests.ComparisonReadsPreserveDirtyOnlySavesAndRollback",
                    productHold = "TileNativeWorldTests.TwoHoldsOutliveEndAndCopiesOfAHoldEndTogether",
                    rawHandover = "TileNativeWorldTests.RawHeaderAndDuplicateObjectRowsSurviveReadback",
                    productRefresh = "TileProductReadTests.EarlierPairStaysOnItsPublicationAcrossRefreshAndDisposal",
                    productAccess = "TileNativeWorldTests.PlaneCountRefusalPreservesItsFieldsAndThePreviousVersion",
                    productCheckpoint = "TileProductCheckpointTests.OneBorrowKeepsEveryProductOnTheSameEdit",
                    strictOwner = "TileLatticeParityTests.StrictOwnerStopsAtKnownUnloaded",
                    farHeight = "TileLatticeParityTests.HeightsFollowTheLiveReadPastTheLattice",
                    unsuppliedBase = "TileLowestParityTests.FullDomainIncludesTheUnsuppliedBase",
                    liveLowest = "TileLowestParityTests.RangesFollowTheLiveScanAcrossSeamsAndLimits",
                    raisedBox = "TileBoxParityTests.RaisedBoxSkipsGroundLowering",
                    liveBoxes = "TileBoxParityTests.BoxesFollowTheLivePlacementOfEverySlot",
                    limitBoxes = "TileBoxParityTests.SuppliedBoxesFollowTheLiveOnesToTheFloatLimits",
                    heldBoxes = "TileBoxParityTests.HeldBoxesKeepTheirSlotsThroughEdits",
                    deckOrder = "TilePhysicsRowsParityTests.DeckProjectionUsesStablePlacementOrder",
                    heldPhysicsRows = "TilePhysicsRowsParityTests.HeldRowsKeepBothPassesThroughEdits",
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
                    onePlane = "TileRebakeParityTests.RebakeTouchesOnlyTheRequestedPlaneOfExistingKeys",
                    liveRebake = "TileRebakeParityTests.EveryRebakeAlongTheSeamsMatchesTheLiveOne",
                    freeSlot = "TileRebakeParityTests.ReplayedOperationsGiveTheLiveOrderThroughAnEarlierFreeSlot",
                    failedRebake = "TileRebakeParityTests.FailedRebakesKeepThePriorMapThatTheLiveOneHasHalfChanged",
                    keptView = "TileBakeBridgeTests.RebakePreservesPreviouslyReturnedRegions",
                    installedSteps = "TileBakeBridgeTests.BothBakesInstallEveryStepAsTheOracle",
                    keptMarks = "TileBakeBridgeTests.FailedRebakesKeepTheMapItsViewAndItsMarks",
                    refusedRebake = "TileBakeBridgeTests.RebakesThatNeverRanStayApartAndChangeNothing",
                    resultRelease = "TileBakeBridgeTests.EveryExitReleasesItsResultAndItsMapLease",
                    installMemory = "TileBakeBridgeTests.InstallAllocatesNothingOnceTheMapHasRoom",
                    reusedPath = "TilePathWireParityTests.ReusedWorkspaceRejectsTheOldPath",
                    pathStorage = "TilePathWireParityTests.ShortSharedOrDamagedStorageLeavesTheEarlierPathReadable",
                    pathScratch = "TilePathBridgeTests.ScratchKeepsPriorPathsAndCumulativeCounters",
                    pathSteps = "TilePathBridgeTests.PathStepsAnswerAsTheOracleExceptTheLargestWindow",
                    pathRefused = "TilePathBridgeTests.SearchesWithoutAWindowTakeANewIdAndRefusedOnesChangeNothing",
                    pathFailedRead = "TilePathBridgeTests.FailedReadsReleaseTheArraysAndTheNextSearchStartsClean",
                    pathMemory = "TilePathBridgeTests.WarmScratchStopsAllocatingTheSearchArrays",
                    placementMatrix = "TilePlacementParityTests.MatrixKeepsUnsnappedPortableYaw",
                    livePlacements = "TilePlacementParityTests.SuppliedPlacementsFollowTheLiveOnesAtEveryTurnAndOffset",
                    attachedPlacements = "TilePlacementParityTests.AttachedPlacementsFollowTheirSlotThroughCatalogEdits",
                    walkOverhang = "TileWalkRowsParityTests.OverhangBelongsToItsOriginalSlot",
                    liveWalkRows = "TileWalkRowsParityTests.RowsFollowTheLivePlacementOfEverySurfaceSlot",
                    heldWalkRows = "TileWalkRowsParityTests.HeldRowsKeepTheirCatalogThroughEdits",
                    walkLanding = "TileWalkParityTests.WalkRayKeepsTheNearestCoveredPoint",
                    liveWalkQueries = "TileWalkParityTests.QueriesFollowTheLiveSurfacesAcrossTurnsAndSeams",
                    probeForms = "TileProbeParityTests.GenericTurnsAnswerInTheFormsThatThisRuntimeShows",
                    liveMasks = "TileWaterMaskParityTests.MasksFollowTheLiveCutsAcrossShapesAndDensities",
                    liveWater = "TileWaterParityTests.BodiesFollowTheLiveCollectionAcrossSeamsAndPlanes",
                    planFirstUse = "TilePlanParityTests.PlanRetainsFirstUseAcrossCatalogReplacement",
                    liveSchedules = "TilePlanParityTests.SchedulesFollowTheLoadsOfTheLiveCheck",
                    ownedClearance = "TileClearanceParityTests.ResultOutlivesItsPlanAndOwnsEveryIdentifier",
                    farTurns = "TileClearanceParityTests.GenericTurnsFarFromTheOriginMatchTheLiveCheck",
                    preCallback = "TileClearanceBridgeTests.AcquisitionUsesThePreCallbackWorldAndOwnsEachReturn",
                    sourceFailures = "TileClearanceBridgeTests.ArgumentFailuresBecomeFindingsAndOthersLeaveAsTheSameObject",
                    managedOnly = "TileClearanceBridgeTests.WorldsThatOnlyTheManagedCheckTakesThrowATypeOfTheirOwn",
                    noDemand = "TileClearanceBridgeTests.AWorldWithoutRulesNeedsASourceButAsksItNothing",
                    clearanceRelease = "TileClearanceBridgeTests.EveryExitReleasesItsPlanAndItsResult",
                },
                native = new
                {
                    format = "TilesFormat", restart = "TilesCatalogFailure",
                    layout = "TilesLayout", refusal = "TilesWire", product = "TilesProductRead",
                    lattice = "TilesLattice", lowest = "TilesLowest", boxes = "TilesBoxes", physicsRows = "TilesPhysicsRows", cells = "TilesCells", mesh = "TilesMesh",
                    drawn = "TilesDrawn",
                    groundRay = "TilesGroundRay",
                    map = "TilesMapAbi",
                    movement = "TilesMovement",
                    bake = "TilesBake",
                    rebake = "TilesRebake",
                    path = "TilesPath",
                    pathWire = "TilesPathWire",
                    placement = "TilesPlacement",
                    walkRows = "TilesWalkRows",
                    walk = "TilesWalk",
                    waterMask = "TilesWaterMask",
                    water = "TilesWater",
                    geometry = "TilesGeometry",
                    solid = "TilesSolid",
                    probe = "TilesProbe",
                    plan = "TilesPlan",
                    clearanceRules = "TilesClearanceRules",
                    clearance = "TilesClearance",
                    groundChannels = "TilesGroundChannels",
                    catalogChannels = "TilesCatalogChannels",
                    walkChannels = "TilesWalkChannels",
                    objectChannels = "TilesObjectChannels",
                    cover = "TilesCover",
                    coverChannel = "TilesCoverChannel",
                    interiors = "TilesInteriors",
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
        // SavedWorldJudgeTests judges its own scripts and worlds against the frozen engine, so the corpus leaves them out.
        const string judged = ":(exclude)KhaozEngine.TileWorld.Tests/TileWorld/Saves";
        string[] shipped = Git("-C", root, "ls-files", "--", "*world.json", "*/regions/r_*.json", "*tileworld*.json",
            "KhaozEngine.TileWorld.Tests/*.json", ":(exclude)KhaozEngine.TileWorld.Tests/Fixtures/SavedWorlds",
            ":(exclude)native/tests/fixtures/saved-worlds").Split('\n');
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
            Git("-C", root, "grep", "-l", "-w", "RegisterMigration", "--", "KhaozEngine.TileWorld.Tests/*.cs", judged).Split('\n'));
        CheckMigrationSource("TileWorldFileTests.cs", 134, 155, (3005, 0, 5));
        CheckMigrationSource("TileWorldManifestRefusalTests.cs", 104, 125, (3003, 0, 3), (3006, 0, 6));
        Assert.Equal(new[] { tests + "TilePrefabTests.cs", tests + "TileWorldFileTests.cs" },
            Git("-C", root, "grep", "-l", "-F", "TilePrefabFile.", "--", tests + "*.cs", judged).Split('\n'));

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

    /// <summary>The numbers of the collision kinds, and that the rows which the interior oracle fills keep what they are given. Neither shows in a pinned source.</summary>
    private static void CheckCollectorRows()
    {
        string[] kinds = ["None", "Solid", "Wall", "WallCorner", "Diagonal"];
        Assert.Equal(kinds, kinds.Select((_, value) => ((TileCollisionKind)value).ToString()));
        Assert.True(new TileWorldDocument { PlaneCount = 7, PlaneHeight = float.NaN, TileSize = -1e-30f } is
            { PlaneCount: 7, PlaneHeight: float.NaN, TileSize: -1e-30f });
        Assert.True(new TileObjectArchetype
        {
            SizeX = -3, SizeZ = int.MaxValue, YawOffsetDegrees = float.NaN, IsRoof = true, CollisionKind = (TileCollisionKind)9, Id = null!, MeshRef = null!,
        } is { SizeX: -3, SizeZ: int.MaxValue, YawOffsetDegrees: float.NaN, IsRoof: true, CollisionKind: (TileCollisionKind)9, Id: null, MeshRef: null });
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
