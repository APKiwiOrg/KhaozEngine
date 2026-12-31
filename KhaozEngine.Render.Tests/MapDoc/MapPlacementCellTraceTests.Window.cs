using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Terrain;
using KhaozEngine.Tests.MapDoc.Scene;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed partial class MapPlacementCellTraceTests
{
    [Fact]
    public void PlacementWindowInventoryMatchesManagedCellsAndMemberOrder()
    {
        var rows = new List<string> { "map\twindow\tpolicy\tlimits\tpeak\tscopes\tfaces\tresources\tstep\tstatus\tcapacity\tcells\tplacements\troofs\tdomains\troof-indexes\trefusal-ids\tplants\tlayers\twelds\tcell-bounds\troutes" };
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
                    Add(name, border, "cluster-welded", Open(documents, assets), Policy("tree", 30, [], .5f));
                }
            }
            if (name == "shore")
            {
                Joined(documents, assets);
                Painted(MapDocumentSource.FromDocument(ShoreUnderPaint(folder)), assets);
            }
        }
        string root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");
        var unionDoc = MapDocumentFile.Load(Path.Combine(root, "placement-cell-roof-union.json"));
        var unionAssets = MapAssetClosure.Load(unionDoc.NativeAssets, new PlacementUnionAssets(root));
        using var unionSource = MapDocumentSource.FromDocument(unionDoc);
        var unionScene = Open(unionSource, unionAssets);
        Add("shore-union", true, "cluster", unionScene, Policy("tree", 30, []));
        Add("shore-union", true, "ordinary", unionScene, new([], 256));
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
                if (variant == "shore-two-layers")
                {
                    Add(variant, false, "cluster-welded", Open(documents, unionAssets), Policy("tree", 30, [], .5f));
                    Add(variant, false, "ordinary-layered", Open(documents, unionAssets), new([
                        new("landscape", new HashSet<string> { "ordinary-tree" }, [], 0, 256, 0, 0, 0, false),
                        new("props", new HashSet<string> { "tree" }, [], 0, 256, 0, 0, 0, false)
                    ], 256));
                    Add(variant, false, "cluster-placed", Open(documents, unionAssets), Policy("tree", 30, []), animated: "ordinary-tree");
                }
            }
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
            Refuse(new(Chunks: ends["scene"].Chunks), animated: "tree");
            Refuse(new(), animated: "tree");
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

            void Refuse(WindowCeilings ceilings, string? animated = null) =>
                Assert.Null(Add("shore", false, animated is null ? "cluster" : "cluster-animated", Open(documents, assets, ceilings),
                    Policy("tree", 30, []), animated: animated, plants: true).Whole);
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
            bool saturate = false, string? animated = null, bool plants = false)
        {
            var source = opened.Source;
            var admission = new MapSceneAdmission(source.Data.Limits);
            var scope = border ? MapScenesWindow.Border(name) : MapScenesWindow.Full;
            var ends = new Dictionary<string, WindowEnd>(StringComparer.Ordinal);
            string step = "scene", ids = "-";
            long samples = 0;
            void End(string next)
            {
                ends.Add(step, new(admission.PatchScopes, admission.PreparedFaces, admission.FoliageChunks, samples));
                step = next;
            }
            WindowRun Row(string status, string capacity, string answer, string rowsOfPlants, string details)
            {
                rows.Add(FormattableString.Invariant(
                    $"{name}\t{(border ? "border" : "full")}\t{label}{(plants ? "+plants" : "")}\t{opened.Ceilings.Text}\t{admission.PeakBytes}\t{admission.PatchScopes}\t{admission.PreparedFaces}\t{admission.AdmittedResources.Count}\t{step}\t{status}\t{capacity}\t{answer}\t{ids}\t{rowsOfPlants}\t{details}"));
                return new(admission.PreparedFaces, ends, status == "CompleteForScope" ? answer : null);
            }
            WindowRun Refused(object status, MapSceneCapacity? capacity) =>
                Row($"{status}", WindowCapacity(capacity), "-\t-\t-\t-\t-", "-", "-\t-\t-\t-");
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
                if (MapPlacementRouting.Create(window, policy, animated is null ? [] : new HashSet<string> { animated }).Routing is not { } routing)
                {
                    ids = "props,tree";
                    throw new MapRenderAssetRefusal(MapRenderAssetStatus.Invalid, "The animated asset has a cluster layer.");
                }
                using var cells = MapPlacementCellInventory.Capture(window, routing);
                End("placements");
                var ordinary = window.Placements.Where(p => routing.Entries[p.PlacementId] == MapPlacementRoute.Ordinary);
                if (name == "shore-union" && label == "cluster")
                {
                    Assert.DoesNotContain(window.CapturedBuildingIntent.Roofs, r => r.Id == "door");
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
                if (label == "cluster-two")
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
                string layers = string.Join(',', selected.Select(p => policy.For(p.Placement.AssetId) is { } layer
                    ? FormattableString.Invariant($"{policy.Layers.TakeWhile(l => l != layer).Count()}") : "-").DefaultIfEmpty("-"));
                string welds = string.Join(';', cells.Cells.Select(c => policy.Layers.Single(l => l.Id == c.Key.LayerId).HlodWeldCell > 0
                    ? string.Join('/', c.Members.Select(p => Weld(MapRenderTransform.ToWeldPlacement(p.AssetId, NativeMapPlacements.Pose(c.Scene, p))))) : "-").DefaultIfEmpty("-"));
                string bounds = string.Join(';', cells.Cells.Select(c => Box(c.Members.Select(p =>
                    NativeMapPlacements.Bounds(window.Source.Data.Assets.GetAsset(p.AssetId), NativeMapPlacements.Pose(c.Scene, p))).Aggregate((a, b) => a.Union(b)))).DefaultIfEmpty("-"));
                string routes = string.Join(',', window.Placements.Select(p => $"{routing.Entries[p.PlacementId]}").DefaultIfEmpty("-"));
                return Row("CompleteForScope", "-", $"{summaries}\t{placements}\t{roofIds}\t{domains}\t{indices}", rowsOfPlants,
                    $"{layers}\t{welds}\t{bounds}\t{routes}");
            }
            catch (MapSceneSourceException error) { return Refused(error.Status, error.Capacity); }
            catch (MapSceneCapacityException error) { return Refused(MapSceneStatus.CapacityExceeded, error.Capacity); }
            catch (MapRenderAssetRefusal error) { return Refused(error.Status, null); }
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

    static string Weld(PropPlacement p) => FormattableString.Invariant($"{Bits(p.X)},{Bits(p.Y)},{Bits(p.Z)},{Bits(p.Scale)},{Bits(p.Yaw)}");

    static string Box(MapBox3 b) => Numbers(Bits(b.MinX), Bits(b.MinY), Bits(b.MinZ), Bits(b.MaxX), Bits(b.MaxY), Bits(b.MaxZ));

    static string WindowCapacity(MapSceneCapacity? capacity) => capacity is null
        ? "-"
        : FormattableString.Invariant($"{capacity.LimitName},{capacity.Requested},{capacity.Allowance}");

    sealed class PlacementUnionAssets(string root) : IMapAssetSource
    {
        readonly MapDirectoryAssetSource _shore = new(Path.Combine(root, "maps", "shore"));
        readonly MapDirectoryAssetSource _union = new(Path.Combine(root, "placement-cell-union"));

        public ReadOnlyMemory<byte> Read(MapAssetRef reference) =>
            (reference.Id.StartsWith("placement-union-", StringComparison.Ordinal) ? _union : _shore).Read(reference);
    }
}
