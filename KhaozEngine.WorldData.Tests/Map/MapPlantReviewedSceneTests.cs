using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Support;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>Small chunks built by hand, each for one refusal or rule that seeded chunks do not meet.</summary>
public sealed class MapPlantReviewedSceneTests
{
    private static readonly MapLatticeFrame Frame =
        new(new(1, 1), new(1, 100), MapRowDirection.PositiveZ, MapHeightDatum.WorldY0);

    private static readonly string[] Scenes =
    [
        "plain", "tiny-footprint", "high-pose", "room-without-alias", "bound-after-budget", "bound-alias-after-budget",
        "opening-elsewhere",
        "opening-after-budget", "patch-fault-after-budget", "paint-over-face-limit", "edge-of-fade",
        "world-paint", "posed-paint", "index-level", "far-mask", "tag-ignore-case", "rule-limit", "posed-participant", "posed-floor",
        "band-no-candidates", "band-missing-density", "band-ordinary",
        "height-below-limit", "height-rounds-over-limit",
        "view-incomplete", "view-capacity", "view-not-representable", "cardinal-height-outside", "centre-outside",
    ];

    [Fact]
    public void ReviewedScenesClearAsTheNativeChunk()
    {
        var rows = new List<string> { "scene\tstatus\ttally\tsha256" };
        using var observation = new MapFoliageEvaluationWork { EveryNeighbourForTests = MapPlantCellTrace.EveryClearance }.ObserveForTests();
        foreach (string scene in Scenes) rows.Add(Run(scene));
        MapPlantGroundTraceTests.Fixture("plant-reviewed-cases.tsv", rows);
    }

    private static string Run(string scene)
    {
        bool band = scene.StartsWith("band-", StringComparison.Ordinal);
        var set = new MapSurfaceSet();
        set.Refs.Add(new("floor", Frame, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, ""));
        var floor = Patch("floor", 16, 1);
        set.Patches.Add(floor.Key, floor);
        if (scene.StartsWith("height-", StringComparison.Ordinal)) Array.Fill(floor.Heights, 99_999_006);
        if (scene == "centre-outside") Array.Fill(floor.Heights, -10_000);
        if (scene == "cardinal-height-outside")
            for (int i = 0; i < floor.Heights.Length; i++)
                floor.Heights[i] = i % 17 >= 5 ? 99_999_006 : 99_998_900;
        if (scene is "opening-after-budget" or "patch-fault-after-budget")
        {
            set.Refs.Add(new("second-floor", Frame, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, ""));
            var second = Patch("second-floor", 16, 1);
            set.Patches.Add(second.Key, second);
        }
        if (scene == "patch-fault-after-budget")
        {
            set.Refs.Add(new("z-floor", Frame, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, ""));
            var faulty = Patch("z-floor", 16, 1);
            faulty.Cells[0] = faulty.Cells[0] with { Flags = MapCellFlags.NoDraw };
            set.Patches.Add(faulty.Key, faulty);
        }
        if (scene is "bound-after-budget" or "bound-alias-after-budget" or "posed-participant")
        {
            var span = new MapIndoorSpan("inside", new("room", floor.Key), 1, 2, []);
            set.Refs.Add(new("roof", Frame, MapSurfaceRole.Ceiling, MapPresencePolicy.Native, null, span, ""));
            var roof = Patch("roof", 16, 1);
            set.Patches.Add(roof.Key, roof);
        }
        if (scene is "room-without-alias" or "bound-after-budget" or "bound-alias-after-budget")
            floor.Records.Add(new MapSpaceDoc("room", scene == "bound-after-budget" ? MapSpaceKind.Cave : MapSpaceKind.Room, null,
                scene == "bound-after-budget" ? null : new MapRecordRef("gone", floor.Key), [], [], [], []));
        if (band) floor.Records.Add(new MapSpaceDoc("room", MapSpaceKind.Exterior, null, null, [], [], [], []));
        if (scene is "opening-elsewhere" or "opening-after-budget")
            floor.Records.Add(new MapHorizontalOpening("opening", new("gone", 0, 0), [5 * 64 + 5]));
        if (scene == "paint-over-face-limit") AddPaint(set, 24, checkered: true);
        if (scene is "world-paint" or "posed-paint") AddPaint(set, 16, checkered: false);

        const float origin = 4f;
        var density = Enumerable.Repeat((byte)255, MapFoliageChunk.ByteLength).ToArray();
        var chunks = new List<MapFoliageChunk>();
        for (int z = 0; z < 2; z++)
            for (int x = 0; x < 2; x++) chunks.Add(new(new(x, z), density));
        var footprint = scene switch
        {
            "tiny-footprint" => new MapFoliageRect(1.2246468e-16f, -1f, 2f, 1f),
            "index-level" => new MapFoliageRect(-300f, -300f, 300f, 300f),
            _ => new MapFoliageRect(-1f, -1f, 1f, 1f),
        };
        MapFoliageMask[] masks = scene switch
        {
            "index-level" => [new("mask", MapFoliageOwners.World(MapPrefabChildKind.Placement, "p"),
                new(MapSupportBindingKind.Space, null, "gone", 1f, 2f, 1f), MapFoliageClearanceKind.Solid,
                new(-1f, -1f, 1f, 1f))],
            "far-mask" => [new("mask", MapFoliageOwners.World(MapPrefabChildKind.Placement, "q"),
                new(MapSupportBindingKind.Surface, "floor", null, null, null, null), MapFoliageClearanceKind.Solid,
                new(-1f, -1f, 1f, 1f))],
            _ => [],
        };
        var binding = scene is "bound-after-budget" or "bound-alias-after-budget"
            ? new MapSupportBinding(MapSupportBindingKind.Space, null, "room", 1f, 2f, 1f)
            : new MapSupportBinding(MapSupportBindingKind.Surface, "floor", null, null, null, null);
        if (band) binding = new(MapSupportBindingKind.Space, null, "room", 1e-9f, 4096f, 1f);
        var rule = new MapFoliageClearanceRule("r", "house", scene == "tag-ignore-case" ? "café" : null,
            MapFoliageClearanceKind.Solid, footprint);
        MapFoliageClearanceRule[] rules = scene == "rule-limit" ? [rule, rule with { Id = "second" }] : [rule];
        var layer = new MapFoliageLayer(1, "grass", binding, origin, origin, 0.125f, 33, 33, MapRowDirection.PositiveZ, 7,
            scene == "band-no-candidates" ? 100f : 1f,
            1f, 1f, 0f, [new("tuft", 1f)], [],
            [new(1, "g", MapFoliageMaterialKind.Ordinary), new(3, "g", MapFoliageMaterialKind.Water)],
            new("legacy-tile", 1, 0f), false, true, 0f, scene is "edge-of-fade" or "cardinal-height-outside" ? 0.5f : 0f, [],
            rules, masks, [], chunks);
        if (scene == "band-missing-density")
            layer = MapFoliageLayer.FromStorage(layer, layer.ChunkDigests, []);
        var limits = scene == "rule-limit" ? new MapFoliageLimits(MaxRuleCandidates: 1) : new MapFoliageLimits();
        // The floor grid takes 128 faces. The shared context also counts the second surface.
        if (scene.EndsWith("-after-budget", StringComparison.Ordinal))
            limits = limits with { MaxFaces = 150 };
        var inputs = new Inputs(set, layer, new(origin + 2, scene == "high-pose" ? 2e6 : 0, origin + 2, 0, 1), scene);
        if (band)
        {
            var batch = MapFoliageDistribution.GenerateInstances(inputs, layer.Id, new(0, 0), limits, null, null);
            var batchWords = new MapGroundWords();
            batchWords.Add(batch.Count);
            return FormattableString.Invariant($"{scene}\t{(int)batch.Status}\t-\t{batchWords.Digest()}");
        }
        var made = MapFoliageClearance.Prepare(inputs, layer, new(0, 0), limits);

        if (scene == "cardinal-height-outside")
        {
            var root = made.Support.Sample(4.25f, 4.25f);
            Assert.Equal(MapFoliageReason.Accepted, root.Reason);
            Assert.Equal(MapFoliageStatus.Unavailable, made.Evaluate(root, 4.25f, 4.25f).Status);
        }
        if (scene is "cardinal-height-outside" or "height-rounds-over-limit" or "centre-outside")
        {
            var batch = MapFoliageDistribution.GenerateInstances(inputs, layer.Id, new(0, 0), limits);
            Assert.Equal(MapFoliageStatus.Unavailable, batch.Status);
            Assert.Equal(0, batch.Count);
        }

        var tally = new SortedDictionary<(int Status, int Reason, int Material), int>();
        var words = new MapGroundWords();
        words.Add((int)made.Status);
        if (made.Status == MapFoliageStatus.Complete)
        {
            var one = new MapGroundWords();
            var points = new List<(float X, float Z)>();
            for (int j = 0; j < 8; j++)
                for (int i = 0; i < 8; i++) points.Add((origin + 0.3f + i * 0.45f, origin + 0.3f + j * 0.45f));
            if (scene == "edge-of-fade") points.Add((7f, 6.3f));
            foreach (var (x, z) in points)
            {
                var answer = made.Evaluate(MapPlantGroundTraceTests.Sample(made.Support, x, z), x, z);
                one.Clear();
                MapPlantGroundTraceTests.Write(one, answer);
                words.Add(one.Digest());
                var key = ((int)answer.Status, (int)answer.Reason, (int)answer.VisibleMaterial);
                tally[key] = tally.GetValueOrDefault(key) + 1;
            }
        }
        string counts = tally.Count == 0 ? "-" : string.Join(' ', tally.Select(t =>
            FormattableString.Invariant($"{t.Key.Status}/{t.Key.Reason}/{t.Key.Material}={t.Value}")));
        return FormattableString.Invariant($"{scene}\t{(int)made.Status}\t{counts}\t{words.Digest()}");
    }

    private static MapSurfacePatch Patch(string id, int across, ushort underlay)
    {
        var presence = new ulong[(across * across + 63) / 64];
        for (int i = 0; i < across * across; i++) presence[i / 64] |= 1UL << (i % 64);
        return new()
        {
            Key = new(id, 0, 0), CellMinX = 0, CellMinZ = 0, Width = across, Depth = across,
            Heights = Enumerable.Repeat(100, (across + 1) * (across + 1)).ToArray(),
            Cells = Enumerable.Repeat(new MapSurfaceCell(underlay, 0, default, 0, default, MapCellTopology.Auto),
                across * across).ToArray(),
            Presence = presence,
        };
    }

    // World water paint over the floor. Checkered, its alternate cells split every edge into 64 segments.
    private static void AddPaint(MapSurfaceSet set, int across, bool checkered)
    {
        set.Refs.Add(new("paint", Frame, MapSurfaceRole.PaintOverride, MapPresencePolicy.Native, "floor", null, ""));
        var paint = Patch("paint", across, 3);
        if (checkered)
        {
            for (int i = 0; i < across * across; i++)
                if ((i / across + i % across) % 2 != 0) paint.Presence[i / 64] &= ~(1UL << (i % 64));
            for (int z = 0; z < across; z++)
                for (int x = 0; x < across; x++)
                    for (int edge = 0; edge < 4 && (x + z) % 2 == 0; edge++)
                        paint.EdgeSubdivisions.Add(new(x, z, (MapCellEdge)edge, 64));
        }
        set.Patches.Add(paint.Key, paint);
    }

    private sealed class Inputs : IMapFoliageInputs
    {
        private readonly MapScopedSurfaces _view;
        private readonly MapSurfaceSet _set;
        private readonly List<MapResolvedPlacement> _placements;

        internal Inputs(MapSurfaceSet set, MapFoliageLayer layer, MapEffectiveTransform pose, string scene)
        {
            _set = set;
            Foliage = new(1, [layer]);
            var poses = new Dictionary<string, MapEffectiveTransform>
            { [MapEffectiveContext.Key(MapPrefabChildKind.Placement, "p")] = pose };
            if (scene == "far-mask")
                poses.Add(MapEffectiveContext.Key(MapPrefabChildKind.Placement, "q"), new(1000, 0, 1000, 0, 1));
            if (scene == "posed-paint")
                poses.Add(MapEffectiveContext.Key(MapPrefabChildKind.Surface, "paint"), new(0, 0, 0, 0, 1));
            if (scene == "posed-participant")
                poses.Add(MapEffectiveContext.Key(MapPrefabChildKind.Surface, "roof"), new(0, 0, 0, 0, 1));
            if (scene == "posed-floor")
                poses.Add(MapEffectiveContext.Key(MapPrefabChildKind.Surface, "floor"), new(0, .5, 0, .0625, 1.125));
            bool sampleHeight = scene.StartsWith("height-", StringComparison.Ordinal) || scene == "cardinal-height-outside";
            if (sampleHeight)
                poses.Add(MapEffectiveContext.Key(MapPrefabChildKind.Surface, "floor"),
                    new(0, scene == "height-below-limit" ? 9 : 9.94, 0, 0, 1));
            // The ground lies below the limit, the centre of a tile at local height zero above it.
            if (scene == "centre-outside")
                poses.Add(MapEffectiveContext.Key(MapPrefabChildKind.Surface, "floor"), new(0, 1_000_050, 0, 0, 1));
            bool effective = sampleHeight || scene is "posed-paint" or "posed-participant" or "posed-floor" or "centre-outside";
            _placements = [new("p", "prop", "house", null, new(Vector3.Zero, 0, 1), scene == "tag-ignore-case" ? ["CAFÉ"] : [])];
            var context = new MapEffectiveContext(effective ? set : new(), poses, new string('0', 64), []);
            _view = effective ? MapScopedSurfaces.CompleteEffective(context) : MapScopedSurfaces.CompleteView(set);
            if (scene.StartsWith("view-", StringComparison.Ordinal))
            {
                var stop = scene == "view-capacity" ? MapAcquireStatus.CapacityExceeded
                    : scene == "view-not-representable" ? MapAcquireStatus.NotRepresentable : MapAcquireStatus.Complete;
                var state = scene == "view-incomplete" ? MapPatchStatus.Missing : MapPatchStatus.Present;
                var source = new MapSpacePatchStateSource(_view, state, surface: "floor", stop: stop);
                _view = MapScopedSurfaces.Acquire(source, _view.Scope, []);
            }
            var face = new MapFaceKey("floor", new MapPatchKey("floor", 0, 0), 0, 0, 0, MapSide.Front);
            var seat = new MapPlacementSupport("p",
                new MapSupportResult(MapSupportStatus.Supported, face, 0, null, null, null, null, null, _view.ReadWitness));
            var product = new MapEffectiveResolutionProduct(context, new MapEffectiveSurfaceSource(context), _placements,
                [seat], null, new MapBuildingIntent(1, [], [], [], []), new Dictionary<string, MapExactPoint>(),
                new Dictionary<string, IReadOnlyList<MapExactPoint>>(), [], [], [], new MapQueryLimits());
            Transforms = product.Transforms;
            ClearanceOwners = new(Foliage, product, _ => _view);
        }

        public MapFoliageSet? Foliage { get; }
        public MapAssetClosure Assets => null!;
        public IReadOnlyList<MapSurfaceRef> DeclaredSurfaces => _set.Refs;
        public IReadOnlyDictionary<string, MapEffectiveTransform> Transforms { get; }
        public MapFoliageOwners ClearanceOwners { get; }
        public MapScopedSurfaces Acquire(MapSurfaceScope scope) => _view;
        public IReadOnlyDictionary<string, MapPaintRegionSet> PaintFor(MapSurfaceScope scope) =>
            new Dictionary<string, MapPaintRegionSet>();
        public IReadOnlyDictionary<MapFoliageChunkKey, string> DensityDigests(MapFoliageLayer layer) =>
            new Dictionary<MapFoliageChunkKey, string>();
        public IReadOnlyList<MapSurfaceRef> SupportFloorsFor(MapFoliageLayer layer, MapFoliageChunkKey chunk) =>
            _set.Refs.Where(r => r.Role == MapSurfaceRole.SupportFloor).ToArray();
        public IReadOnlyList<MapResolvedPlacement> PlacementsIn(MapFoliageRect bounds, out long candidates)
        {
            candidates = 1;
            return _placements;
        }
        public MapEffectiveTransform Pose(MapPrefabReference owner) =>
            Transforms.GetValueOrDefault(MapEffectiveContext.Key(owner.Kind, owner.Id), new(0, 0, 0, 0, 1));
        public void RequireChunk(MapFoliageLayer layer, MapFoliageChunkKey chunk) { }
    }
}
