using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Tests.MapDoc.Scene;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed partial class MapPlacementCellTraceTests
{
    [Fact]
    public void PlacementWindowInventoryMatchesManagedCellsAndMemberOrder()
    {
        var rows = new List<string> { "map\twindow\tpolicy\tlimits\tpeak\tscopes\tfaces\tresources\tstep\tstatus\tcapacity\tcells\tplacements\troofs\tdomains\troof-indexes\trefusal-ids\tplants" };
        foreach (string name in new[] { "cave", "rooms", "shore" })
        {
            string folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", "maps", name);
            var doc = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
            var assets = MapAssetClosure.Load(doc.NativeAssets, new MapDirectoryAssetSource(folder));
            using var documents = MapDocumentSource.OpenTiled(Path.Combine(folder, "tiled"), new() { VerifyTileHashes = true });
            foreach (bool border in new[] { false, true })
            {
                long faces = Add(name, border, "cluster", Open(documents, assets), Policy("tree", 30, [])).Faces;
                Add(name, border, "ordinary", Open(documents, assets), new([], 256));
                if (name == "cave" && !border)
                    Add(name, border, "cluster-faces", Open(documents, assets, new(Faces: (int)faces - 1)), Policy("tree", 30, []));
                if (name == "shore" && !border)
                {
                    Add(name, border, "cluster-budget", Open(documents, assets), Policy("tree", 30, []), saturate: true);
                    Add(name, border, "cluster-animated-budget", Open(documents, assets), Policy("tree", 30, []), saturate: true, animated: "tree");
                }
            }
            if (name == "shore")
            {
                Joined(documents, assets);
                Painted(MapDocumentSource.FromDocument(ShoreUnderPaint(folder)), assets);
            }
        }
        foreach (string name in new[] { "river", "stacked", "yard" })
        {
            string folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", "maps", name);
            var assets = MapAssetClosure.Load(MapDocumentFile.Load(Path.Combine(folder, "whole.json")).NativeAssets, new MapDirectoryAssetSource(folder));
            using var documents = MapDocumentSource.OpenTiled(Path.Combine(folder, "tiled"), new() { VerifyTileHashes = true });
            if (name == "yard") Add(name, false, "ordinary", Open(documents, assets), new([], 256), plants: true, room: "village-cave");
            foreach (bool border in new[] { false, true })
            {
                var ends = Add(name, border, "ordinary", Open(documents, assets), new([], 256), plants: true).Ends;
                // A cell of the old tile recipe reserves 768 faces that the limit of its chunk does not know.
                if (name == "yard" && !border)
                    foreach (long faces in new[] { ends["placement_cells"].Faces + 768, ends["plant_rows"].Faces - 1 })
                        Assert.Null(Add(name, border, "ordinary", Open(documents, assets, new(Faces: (int)faces)), new([], 256), plants: true).Whole);
                foreach (string kind in name == "yard" ? new[] { "item", "roof" } : ["tree"])
                    Add(name, border, "cluster-" + kind, Open(documents, assets), Policy(kind, 30, []), plants: true);
            }
        }
        foreach (var (map, variant) in new[] { ("yard", "yard-narrow"), ("shore", "shore-bare") })
        {
            string folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", "maps", map);
            var doc = MapDocumentFile.LoadText(Changed(variant, File.ReadAllText(Path.Combine(folder, "whole.json")).ReplaceLineEndings("\n")));
            var assets = MapAssetClosure.Load(doc.NativeAssets, new MapDirectoryAssetSource(folder));
            using var documents = MapDocumentSource.FromDocument(doc);
            Add(variant, false, "ordinary", Open(documents, assets), new([], 256), plants: true);
        }
        string root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");
        var unionDoc = MapDocumentFile.Load(Path.Combine(root, "placement-cell-roof-union.json"));
        var unionAssets = MapAssetClosure.Load(unionDoc.NativeAssets, new MapScenesUnionAssets(root));
        using var unionSource = MapDocumentSource.FromDocument(unionDoc);
        var unionScene = Open(unionSource, unionAssets);
        Add("shore-union", true, "cluster", unionScene, Policy("tree", 30, []));
        Add("shore-union", true, "ordinary", unionScene, new([], 256));
        using (var twoRoofs = MapDocumentSource.FromDocument(MapDocumentFile.LoadText(Changed("shore-two-roofs",
            File.ReadAllText(Path.Combine(root, "placement-cell-roof-union.json")).ReplaceLineEndings("\n")))))
            Add("shore-two-roofs", true, "cluster", Open(twoRoofs, unionAssets), Policy("tree", 30, []));
        var twoLayers = new MapPlacementPolicy([
            new("props", new HashSet<string> { "tree" }, [], 0, 256, 30, 0, 0, true),
            new("landscape", new HashSet<string> { "ordinary-tree" }, [], 0, 256, 30, 0, 0, true)
        ], 256);
        using (var fixture = NativeSceneFixtures.Create("empty"))
        {
            var doc = fixture.Document;
            doc.NativeAssets = unionDoc.NativeAssets;
            doc.NumericIdHighWaterMark = 2;
            doc.Placements.Add(new() { Id = "fir", Kind = "cosmetic", NumericId = 1, AssetId = "tree", X = 2, Y = 4, Z = 1 });
            doc.Placements.Add(new() { Id = "oak", Kind = "cosmetic", NumericId = 2, AssetId = "ordinary-tree", X = 3, Y = 5, Z = 1 });
            foreach (var variant in new[] { "shore-two-layers", "shore-moved-member" })
            {
                if (variant == "shore-moved-member") doc.Placements[0].X += .25f;
                if (Environment.GetEnvironmentVariable("KE_MAP_SPACES_UPDATE") is { } directory)
                    MapDocumentFile.Save(doc, Path.Combine(directory, "placement-cell-" + variant + ".json"));
                using var documents = MapDocumentSource.FromDocument(doc);
                Add(variant, false, "cluster-two", Open(documents, unionAssets), twoLayers);
            }
        }
        foreach (var (name, doc, windows) in RoofMaps(root))
        {
            Pin(name, doc);
            using var documents = MapDocumentSource.FromDocument(doc);
            foreach (Slice window in windows)
            {
                Add(name, false, "ordinary", Open(documents, unionAssets), new([], 256), slice: window);
                Add(name, false, "cluster-two", Open(documents, unionAssets), twoLayers, slice: window);
            }
            // The window sees only the building. Its cell finds the animated roof.
            if (name == "roof-lost")
                Add(name, false, "cluster-placed", Open(documents, unionAssets), Policy("tree", 30, []), animated: "ordinary-tree", slice: new(895, 905));
        }
        Compare("placement-cell-windows.tsv", rows);

        // Plants and cells on one ledger. Each pair of ceilings shows which of two refusals comes first.
        void Joined(MapDocumentSource documents, MapAssetClosure assets)
        {
            Add("shore", true, "ordinary", Open(documents, assets), new([], 256), plants: true);
            Add("shore", true, "cluster", Open(documents, assets), Policy("tree", 30, []), plants: true);
            var ends = Add("shore", false, "cluster", Open(documents, assets), Policy("tree", 30, []), plants: true).Ends;
            Refuse(new(Scopes: ends["scene"].Scopes - 1, Chunks: ends["scene"].Chunks));
            Refuse(new(Scopes: ends["plant_inputs"].Scopes, Chunks: ends["scene"].Chunks));
            Refuse(new(Chunks: ends["scene"].Chunks), animated: true);
            Refuse(new(), animated: true);
            Refuse(new(Scopes: ends["plant_inputs"].Scopes, Samples: 0));
            Refuse(new(Samples: ends["plant_rows"].Samples - 1));
            Refuse(new(Scopes: ends["placement_cells"].Scopes + 1));
            Refuse(new(Faces: (int)ends["placement_cells"].Faces + 1));
            Refuse(new(Scopes: ends["plant_rows"].Scopes - 1));
            Refuse(new(Faces: (int)ends["plant_rows"].Faces - 1));
            var ordinary = Add("shore", false, "ordinary", Open(documents, assets, new(Samples: ends["plant_rows"].Samples)), new([], 256), plants: true);
            var roofs = new WindowCeilings(Faces: (int)ordinary.Faces - 1);
            Add("shore", false, "ordinary", Open(documents, assets, roofs), new([], 256), plants: true);
            Add("shore", false, "ordinary", Open(documents, assets, roofs with { Samples = 0 }), new([], 256), plants: true);

            void Refuse(WindowCeilings ceilings, bool animated = false) =>
                Assert.Null(Add("shore", false, animated ? "cluster-animated" : "cluster", Open(documents, assets, ceilings),
                    Policy("tree", 30, []), animated: animated ? "tree" : null, plants: true).Whole);
        }

        // Paint takes faces that the limit of a chunk does not know, so the chunk or the ledger can be full first.
        void Painted(MapDocumentSource source, MapAssetClosure assets)
        {
            using var documents = source;
            var ends = Add("shore-painted", false, "ordinary", Open(documents, assets), new([], 256), plants: true).Ends;
            long before = ends["placement_cells"].Faces, chunks = ends["plant_rows"].Faces - before;
            for (int part = 1; part <= 16; part++)
                Assert.Null(Add("shore-painted", false, "ordinary", Open(documents, assets, new(Faces: (int)(before + chunks * part / 16) - 1)),
                    new([], 256), plants: true).Whole);
        }

        WindowRun Add(string name, bool border, string label, (MapSceneSource Source, WindowCeilings Ceilings) opened, MapPlacementPolicy policy,
            bool saturate = false, string? animated = null, bool plants = false, string? room = null, Slice? slice = null)
        {
            var source = opened.Source;
            var admission = new MapSceneAdmission(source.Data.Limits);
            var scope = slice?.Scope ?? (border ? MapScenesWindow.Border(name) : MapScenesWindow.Whole(name.Split('-')[0] is "yard" ? "yard" : name));
            if (room is not null) scope = scope with { Surfaces = scope.Surfaces with { SpaceIds = [room] } };
            var ends = new Dictionary<string, WindowEnd>(StringComparer.Ordinal);
            string step = "scene", ids = "-";
            long samples = 0;
            void End(string next)
            {
                ends.Add(step, new(admission.PatchScopes, admission.PreparedFaces, admission.FoliageChunks, samples));
                step = next;
            }
            WindowRun Row(string status, string capacity, string answer, string rowsOfPlants)
            {
                rows.Add(FormattableString.Invariant(
                    $"{name}\t{slice?.Text ?? room ?? (border ? "border" : "full")}\t{label}{(plants ? "+plants" : "")}\t{opened.Ceilings.Text}\t{admission.PeakBytes}\t{admission.PatchScopes}\t{admission.PreparedFaces}\t{admission.AdmittedResources.Count}\t{step}\t{status}\t{capacity}\t{answer}\t{ids}\t{rowsOfPlants}"));
                return new(admission.PreparedFaces, ends, status == "CompleteForScope" ? answer : null);
            }
            WindowRun Refused(object status, MapSceneCapacity? capacity) =>
                Row($"{status}", WindowCapacity(capacity), "-\t-\t-\t-\t-", "-");
            try
            {
                var acquired = MapSceneAcquisition.Run(source, scope, admission);
                var window = acquired.Scene ?? throw new MapSceneSourceException(acquired.Status, name, acquired.Capacity);
                using var release = window.PreparationOwnership;
                using var active = admission.Enter();
                using var workspace = saturate ? admission.Workspace() : null;
                workspace?.Reserve(admission.RemainingPreparedBytes);
                End("plant_inputs");
                var context = plants ? MapRenderPlan.CaptureFoliage(source, scope) : null;
                using var releaseContext = context?.PreparationOwnership;
                End("placement_cells");
                var routed = MapPlacementRouting.Create(window, policy, animated is null ? [] : new HashSet<string> { animated });
                if (routed.Routing is not { } routing)
                {
                    ids = "props,tree";
                    throw new MapRenderAssetRefusal(MapRenderAssetStatus.Invalid, "The routing refused.")
                    { RoofPlacementId = routed.RoofPlacementId, RoofAssetId = routed.RoofAssetId };
                }
                using var cells = MapPlacementCellInventory.Capture(window, routing);
                End("placements");
                var ordinary = window.Placements.Where(p => routing.Entries[p.PlacementId] == MapPlacementRoute.Ordinary);
                if (name == "shore-union" && label == "cluster")
                {
                    Assert.Contains(window.CapturedBuildingIntent.Roofs, r => r.Id == "door");
                    Assert.Equal(MapPlacementRoute.Ordinary, routing.Entries["door"]);
                    Assert.Contains(cells.Cells, c => c.RoofIds.Contains("door"));
                }
                End("plant_rows");
                using var readers = new MapFoliageRenderCache.Readers();
                string rowsOfPlants = context is null ? "-" : PlantRows(source, context, admission, readers, out samples);
                End("window_roofs");
                var primaryRoofs = ordinary.Any(p => window.CapturedBuildingIntent.Roofs.Any(r => r.Id == p.PlacementId))
                    ? WindowRoofs(window, admission)
                    : null;
                using var releasePrimary = primaryRoofs?.PreparationOwnership;
                End("-");
                var selected = ordinary.Select(p => (Placement: p, Roofs: primaryRoofs))
                    .Concat(cells.Cells.SelectMany(c => c.Members.Select(p => (Placement: p, Roofs: c.RoofEvaluation))));
                var drawn = selected.Select(p => p.Placement.PlacementId).ToHashSet(StringComparer.Ordinal);
                Assert.Equal(selected.Count(), drawn.Count);
                Assert.All(window.Placements.Where(p => routing.Entries[p.PlacementId] != MapPlacementRoute.Animated), p => Assert.Contains(p.PlacementId, drawn));
                if (label == "cluster-two" && slice is null)
                    Assert.Equal(new[] { "landscape", "props" }, cells.Cells.Select(c => c.Key.LayerId));
                var roofs = window.CapturedBuildingIntent.Roofs.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
                roofs.UnionWith(cells.Cells.SelectMany(c => c.RoofIds));
                string placements = string.Join(',', selected.Select(p => p.Placement.PlacementId).DefaultIfEmpty("-"));
                string roofIds = string.Join(',', selected.Select(p => p.Placement.PlacementId).Where(roofs.Contains).DefaultIfEmpty("-"));
                string summaries = string.Join(';', cells.Cells.Select(c => FormattableString.Invariant(
                    $"{c.Key.LayerId}/{c.Key.X}/{c.Key.Z}/{c.Key.Plane}/{c.Key.Cohort}:{string.Join(',', c.Members.Select(p => p.PlacementId))}"))
                    .DefaultIfEmpty("-"));
                string domains = string.Join(';', cells.Cells.Select(c =>
                {
                    long lowest = c.Members.Min(p => checked((long)Math.Floor(NativeMapPlacements.Pose(c.Scene, p).Y)));
                    var (anchor, area) = MapPlacementCells.Domain(c.Key, window.Source.Data.TileSize, lowest);
                    return FormattableString.Invariant($"{anchor.X},{anchor.Y},{anchor.Z},{Bits(area.MinX)},{Bits(area.MinZ)},{Bits(area.MaxX)},{Bits(area.MaxZ)}");
                }).DefaultIfEmpty("-"));
                string indices = string.Join(',', selected.Select(p => WindowRoofIndex(p.Placement.PlacementId, p.Roofs)).DefaultIfEmpty("-"));
                return Row("CompleteForScope", "-", $"{summaries}\t{placements}\t{roofIds}\t{domains}\t{indices}", rowsOfPlants);
            }
            catch (MapSceneSourceException error) { return Refused(error.Status, error.Capacity); }
            catch (MapSceneCapacityException error) { return Refused(MapSceneStatus.CapacityExceeded, error.Capacity); }
            catch (MapRenderAssetRefusal error)
            {
                if (error.RoofPlacementId is { } roof) ids = $"{roof},{error.RoofAssetId}";
                return Refused(error.Status, null);
            }
        }
    }

    /// <summary>The text of a public map with one change, which the native test makes too.</summary>
    static string Changed(string variant, string text)
    {
        switch (variant)
        {
            case "yard-narrow":
                return text.Replace("\"originX\": -4,", "\"originX\": -4.5,", StringComparison.Ordinal)
                    .Replace("\"cellSize\": 0.25,", "\"cellSize\": 0.125,", StringComparison.Ordinal);
            case "shore-two-roofs":
                // The house far away has a roof of its own, which only the cell knows. So the roofs of the cell and of the window count differently.
                return text.Replace("\"numericIdHighWaterMark\": \"3\"", "\"numericIdHighWaterMark\": \"4\"", StringComparison.Ordinal)
                    .Replace("\"placements\": [", """
                    "placements": [
                        {"id": "shed", "kind": "roof", "x": 2, "z": 0.5, "y": 0.25, "yaw": 0, "scale": 1, "tags": [], "numericId": "4", "assetId": "ordinary-tree"},
                    """, StringComparison.Ordinal)
                    .Replace("\"markers\": [],", """
                    "markers": [],
                        "roofs": [{"scope": "World", "kind": "Placement", "id": "roof"}, {"scope": "World", "kind": "Placement", "id": "shed"}],
                    """, StringComparison.Ordinal);
            case "shore-bare":
                const string end = "\n          }";
                int chunk = text.IndexOf(",\n          {\n            \"x\": 1,", StringComparison.Ordinal);
                return text.Remove(chunk, text.IndexOf(end, chunk, StringComparison.Ordinal) + end.Length - chunk);
            default: return text;
        }
    }

    static MapDocument ShoreUnderPaint(string folder)
    {
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "whole.json")))!;
        var surfaces = root["surfaces"]!.AsArray();
        var paint = surfaces.Single(s => (string?)s!["id"] == "floor")!.DeepClone();
        paint["id"] = "wet";
        paint["role"] = "PaintOverride";
        paint["paintTargetSurfaceId"] = "floor";
        surfaces.Add(paint);
        var patches = root["surfacePatches"]!.AsArray();
        foreach (var patch in patches.Where(p => (string?)p!["key"]!["surfaceId"] == "floor").Select(p => p!.DeepClone()).ToArray())
        {
            patch["key"]!["surfaceId"] = "wet";
            patch["records"] = new JsonArray();
            var cells = Convert.FromBase64String((string)patch["cells"]!);
            for (int i = 0; i < cells.Length; i += 24) cells[i] = 2;
            patch["cells"] = Convert.ToBase64String(cells);
            patches.Add(patch);
        }
        var painted = MapDocumentFile.LoadText(root.ToJsonString());
        if (Environment.GetEnvironmentVariable("KE_MAP_SPACES_UPDATE") is { } directory)
            MapDocumentFile.Save(painted, Path.Combine(directory, "placement-cell-shore-painted.json"));
        return painted;
    }

    static (MapSceneSource Source, WindowCeilings Ceilings) Open(MapDocumentSource documents, MapAssetClosure assets, WindowCeilings? ceilings = null)
    {
        ceilings ??= new();
        var captured = MapSceneSource.Capture(documents, assets, new()
        {
            MaxPreparedFaces = ceilings.Faces,
            MaxPatchScopes = ceilings.Scopes,
            Preparation = new(ceilings.Samples is { } samples ? new() { MaxQuerySamples = samples } : null,
                ceilings.Chunks is { } chunks ? new() { MaxChunkDescriptors = (int)chunks } : null),
        });
        return (Assert.IsType<MapSceneSource>(captured.Source), ceilings);
    }

    /// <summary>The loop of <c>NativeMapFoliage.Prepare</c>, whose decoded models serve only what follows the rows.</summary>
    static string PlantRows(MapSceneSource source, MapWindowFoliageContext context, MapSceneAdmission admission,
        MapFoliageRenderCache.Readers readers, out long count)
    {
        var cache = MapFoliageRenderCache.For(context);
        var declared = source.Data.Limits.Preparation?.Foliage;
        var requested = declared ?? new MapFoliageLimits();
        var rows = new List<string>();
        count = 0;
        foreach (var layer in ((IMapFoliageInputs)context).Foliage?.Layers ?? [])
            foreach (var key in context.ChunksFor(layer.Id))
            {
                if (MapFoliageDistribution.KnownOffRaster(layer, MapFoliageDistribution.Rectangle(layer, key))) continue;
                long available = admission.RemainingPreparedBytes;
                var limits = requested with
                {
                    MaxPrepareScopes = Math.Min(declared?.MaxPrepareScopes ?? int.MaxValue, admission.RemainingPatchScopes),
                    MaxFaces = checked((int)Math.Min(declared?.MaxFaces ?? int.MaxValue, Math.Min(admission.RemainingPreparedFaces, available / 2560))),
                    MaxQuerySamples = requested.MaxQuerySamples - count,
                    MaxQueryRetainedBytes = Math.Min(declared?.MaxQueryRetainedBytes ?? long.MaxValue, available),
                    ChargePreparation = bytes => MapFoliageGenerationAdmission.Charge(admission, bytes),
                };
                var batch = readers.Add(cache.Acquire(layer.Id, key, limits, admission, null, requested.MaxQueryRetainedBytes));
                count += batch.Count;
                rows.Add(FormattableString.Invariant($"{layer.Id}/{key.X}/{key.Z}:{batch.Count}:{batch.DependencyDigest[..16]}"));
            }
        cache.Publish(admission, null, requested.MaxQueryRetainedBytes);
        return string.Join(',', rows.DefaultIfEmpty("-"));
    }

    static MapRoofEvaluationBuffer WindowRoofs(MapScopedScene window, MapSceneAdmission admission)
    {
        var prepared = MapRoofEvaluationBuffer.Prepare(window, admission);
        return prepared.Buffer ?? throw new MapSceneSourceException(prepared.Status, prepared.Detail ?? "Roof preparation refused.", prepared.Capacity);
    }

    /// <summary>The ceilings of one row. The two without a value are not declared, as in a game.</summary>
    sealed record WindowCeilings(int Faces = 262_144, int Scopes = 256, long? Chunks = null, long? Samples = null)
    {
        internal string Text => FormattableString.Invariant($"{Faces},{Scopes},{Chunks?.ToString(CultureInfo.InvariantCulture) ?? "-"},{Samples?.ToString(CultureInfo.InvariantCulture) ?? "-"}");
    }

    readonly record struct WindowEnd(int Scopes, long Faces, long Chunks, long Samples);

    sealed record WindowRun(long Faces, IReadOnlyDictionary<string, WindowEnd> Ends, string? Whole);

    static string WindowRoofIndex(string placement, MapRoofEvaluationBuffer? buffer)
    {
        if (buffer is not null)
            for (int i = 0; i < buffer.Roofs.Count; i++)
                if (buffer.Roofs[i].RoofPlacementId == placement)
                    return FormattableString.Invariant($"{i}");
        return "-";
    }

    static string WindowCapacity(MapSceneCapacity? capacity) => capacity is null
        ? "-"
        : FormattableString.Invariant($"{capacity.LimitName},{capacity.Requested},{capacity.Allowance}");
}
