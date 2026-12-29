using System;
using System.Collections.Generic;
using System.IO;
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
using KhaozEngine.Terrain;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPlantClearanceTraceTests
{
    private const int Cases = 120;
    private static readonly (string Name, MapPlantGroundTheme Ground, bool Posed)[] Themes =
        [("plain", MapPlantGroundTheme.Plain, false), ("layered", MapPlantGroundTheme.Layered, false),
         ("spaces", MapPlantGroundTheme.Spaces, false), ("posed-plain", MapPlantGroundTheme.Plain, true),
         ("posed-layered", MapPlantGroundTheme.Layered, true), ("posed-spaces", MapPlantGroundTheme.Spaces, true)];

    [Fact]
    public void ClearingOfAChunkMatchesTheNativeClearing()
    {
        var scopes = new List<string> { "theme\tcase\tframe-x\tframe-z\tx0\tz0\tx1\tz1" };
        var rows = new List<string> { "theme\tcase\tstatus\tpoints\tsha256" };
        var groups = new List<string> { "group\tcount\titems\tkinds\tsha256" };
        string? dump = Environment.GetEnvironmentVariable("KE_MAP_PLANTS_DUMP");
        var details = new List<string>();
        var words = new MapGroundWords();
        var one = new MapGroundWords();
        var cellRows = new List<string> { MapPlantCellTrace.Header };
        for (int theme = 0; theme < Themes.Length; theme++)
        {
            var cellWork = new MapFoliageEvaluationWork
            { EveryCellForTests = !MapPlantCellTrace.Enabled, EveryNeighbourForTests = MapPlantCellTrace.EveryClearance };
            using var cells = cellWork.ObserveForTests();
            var group = new MapGroundGroup();
            long points = 0;
            for (int index = 0; index < (Themes[theme].Posed ? 32 : Cases); index++)
            {
                var made = MapPlantGroundCase.Make(Themes[theme].Ground, index, Themes[theme].Posed);
                var scope = made.View.Scope;
                scopes.Add(FormattableString.Invariant(
                    $"{Themes[theme].Name}\t{index}\t{scope.Frame.X}\t{scope.Frame.Z}\t{BitConverter.SingleToUInt32Bits(scope.LocalMin.X)}\t{BitConverter.SingleToUInt32Bits(scope.LocalMin.Y)}\t{BitConverter.SingleToUInt32Bits(scope.LocalMax.X)}\t{BitConverter.SingleToUInt32Bits(scope.LocalMax.Y)}"));
                var scene = new Scene(made, theme % 3, index);
                var chunk = new MapFoliageChunkKey(0, 0);
                var cleared = MapFoliageClearance.Prepare(scene, made.Layer, chunk, scene.Limits);
                words.Clear();
                words.Add((int)cleared.Status);
                long asked = 0;
                if (cleared.Status != MapFoliageStatus.Complete) group.Tally(100 + (int)cleared.Status);
                else
                {
                    var clip = MapFoliageDistribution.Rectangle(made.Layer, chunk);
                    var range = MapFoliageLatticeRange.Of(clip.MinX, clip.MinZ, clip.MaxX, clip.MaxZ, made.Layer.Spacing);
                    var evaluator = MapPlantScanCase.Evaluator(made.Layer);
                    for (long z = range.MinZ; z <= range.MaxZ; z++)
                        for (long x = range.MinX; x <= range.MaxX; x++)
                        {
                            var c = evaluator.Candidate((int)x, (int)z);
                            if (!MapPlantGroundTraceTests.OnRaster(made.Layer, clip, c)) continue;
                            var sampled = MapPlantGroundTraceTests.Sample(cleared.Support, c.WorldX, c.WorldZ);
                            var answer = cleared.Evaluate(sampled, c.WorldX, c.WorldZ);
                            group.Tally(answer.Status == MapFoliageStatus.Complete ? (int)answer.Reason : 100 + (int)answer.Status);
                            one.Clear();
                            one.Add(c.WorldX);
                            one.Add(c.WorldZ);
                            MapPlantGroundTraceTests.Write(one, answer);
                            words.Add(one.Digest());
                            asked++;
                            if (dump is not null)
                                details.Add(FormattableString.Invariant(
                                    $"{Themes[theme].Name}\t{index}\t{BitConverter.SingleToUInt32Bits(c.WorldX)}\t{BitConverter.SingleToUInt32Bits(c.WorldZ)}\t{(int)answer.Status}\t{(int)answer.Reason}\t{BitConverter.SingleToUInt32Bits(answer.Density)}"));
                        }
                }
                string digest = words.Digest();
                group.Add(digest);
                points += asked;
                rows.Add(FormattableString.Invariant($"{Themes[theme].Name}\t{index}\t{(int)cleared.Status}\t{asked}\t{digest}"));
                cellWork.Neighbours.Clear();
            }
            cellRows.Add(MapPlantCellTrace.Row(Themes[theme].Name, cellWork));
            groups.Add(group.Row(Themes[theme].Name, points));
        }
        if (dump is not null) File.WriteAllLines(Path.Combine(dump, "clearance.managed.tsv"), details);
        MapPlantGroundTraceTests.Fixture("plant-clearance-scopes.tsv", scopes);
        MapPlantGroundTraceTests.Fixture("plant-clearance-cases.tsv", rows);
        MapPlantGroundTraceTests.Fixture("plant-clearance-groups.tsv", groups);
        if (MapPlantCellTrace.Enabled && !MapPlantCellTrace.EveryClearance)
            MapPlantGroundTraceTests.Fixture("plant-cell-clearance.tsv", cellRows);
    }

    /// <summary>The captured inputs of one chunk, as the clearing asks for them, with the scene's own placements.</summary>
    internal sealed class Scene : IMapFoliageInputs
    {
        private static readonly string[] Assets3 = ["house", "tree", "door", "rock"];
        private static readonly string[] Seats = ["floor", "floor", "a-floor", "z-floor", "other"];
        private static readonly string[] Floors = ["floor", "a-floor", "z-floor", "other"];
        private static readonly string[] RuleIds = ["r-b", "r-a", "r-d", "r-c"];
        private static readonly string[] MaskIds = ["m-b", "m-a"];
        private static readonly float[] DoorReaches = [0f, 0.25f, 0.5f, 1f];
        private static readonly float[] Fades = [0f, 0.5f, 1.5f];
        private static readonly double[] Scales = [1.0, 0.5, 1.5];

        private readonly MapPlantGroundCase _made;
        private readonly List<MapResolvedPlacement> _placements = [];
        private readonly long _inspected;
        private MapGroundRandom _dice;

        internal MapFoliageLimits Limits { get; set; }
        internal MapAssetClosure? Models { get; init; }
        internal bool Captured { get; set; } = true;

        internal Scene(MapPlantGroundCase made, int theme, int index, Func<MapFoliageLayer, MapFoliageLayer>? dress = null)
        {
            _made = made;
            _dice = new(0x636c656172UL + (ulong)theme * 0x100000001b3UL, index);
            var chunk = new MapFoliageChunkKey(0, 0);
            var (minX, minZ, maxX, _) = MapFoliageSupport.Rect(made.Layer, chunk);
            double side = maxX - minX;
            bool indoors = !_dice.Chance(3);
            bool solid = !_dice.Chance(6);
            float door = DoorReaches[_dice.Below(4)];
            float fade = Fades[_dice.Below(3)];
            // The scope of the space scenes ends close to their patches, so a fade mostly refuses the whole chunk.
            if (Themes[theme].Ground == MapPlantGroundTheme.Spaces) fade = _dice.Chance(6) ? 0.5f : 0f;
            var ordinals = new List<MapFoliageCompatibilityOrdinal>();
            foreach (string floor in Floors)
                if (!_dice.Chance(4)) ordinals.Add(new(floor, _dice.Below(3)));
            var rules = new List<MapFoliageClearanceRule>();
            int ruleCount = 1 + _dice.Below(4);
            for (int i = 0; i < ruleCount; i++)
            {
                string asset = Assets3[_dice.Below(3)];
                string? tag = _dice.Chance(3) ? (_dice.Below(3) switch { 0 => "big", 1 => "Big", _ => "BIG" }) : null;
                var kind = (MapFoliageClearanceKind)_dice.Below(3);
                rules.Add(new(RuleIds[i], asset, tag, kind, Footprint()));
            }
            var poses = new Dictionary<string, MapEffectiveTransform>(StringComparer.Ordinal);
            var seats = new List<MapPlacementSupport>();
            int count = 2 + _dice.Below(7);
            for (int i = 0; i < count; i++)
            {
                string id = "p" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string asset = Assets3[_dice.Below(4)];
                string[] tags = _dice.Chance(3) ? ["BiG"] : _dice.Chance(4) ? ["small", "big"] : [];
                double x = minX + _dice.Below(64) / 64.0 * side;
                double z = minZ + _dice.Below(64) / 64.0 * side;
                double yaw = _dice.Chance(2) ? 0 : _dice.Chance(2) ? _dice.Below(4) * (Math.PI / 2) : _dice.Below(628) / 100.0;
                double scale = Scales[_dice.Below(3)];
                var pose = new MapEffectiveTransform(x, 0, z, yaw, scale);
                poses.Add(MapEffectiveContext.Key(MapPrefabChildKind.Placement, id), pose);
                _placements.Add(new(id, "prop", asset, null, new(Vector3.Zero, 0, 1), tags));
                if (_dice.Chance(12))
                    seats.Add(new(id, Seat(_dice.Chance(2) ? MapSupportStatus.NoSupport : MapSupportStatus.MissingGeometry, null)));
                else seats.Add(new(id, Seat(MapSupportStatus.Supported, Seats[_dice.Below(5)])));
            }
            // Owners of masks alone, so that two masks can refuse their seats in different ways.
            for (int i = 0; i < 2; i++)
            {
                string id = "q" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                double x = minX + _dice.Below(64) / 64.0 * side;
                double z = minZ + _dice.Below(64) / 64.0 * side;
                poses.Add(MapEffectiveContext.Key(MapPrefabChildKind.Placement, id), new MapEffectiveTransform(x, 0, z, 0, 1));
                if (_dice.Chance(2))
                    seats.Add(new(id, Seat(_dice.Chance(2) ? MapSupportStatus.NoSupport : MapSupportStatus.MissingGeometry, null)));
                else seats.Add(new(id, Seat(MapSupportStatus.Supported, Seats[_dice.Below(5)])));
            }
            var masks = new List<MapFoliageMask>();
            int maskCount = _dice.Below(3);
            for (int i = 0; i < maskCount; i++)
            {
                bool invited = _dice.Chance(2);
                var owner = new MapPrefabReference(MapPrefabReferenceScope.World, MapPrefabChildKind.Placement,
                    (invited ? "q" : "p") + _dice.Below(invited ? 2 : count).ToString(System.Globalization.CultureInfo.InvariantCulture));
                var kind = (MapFoliageClearanceKind)_dice.Below(3);
                var footprint = Footprint();
                MapSupportBinding target = _dice.Chance(3)
                    ? new(MapSupportBindingKind.Space, null, _dice.Chance(2) ? "a-cave" : "c-outside", 0.5f, 2f, 1f)
                    : new(MapSupportBindingKind.Surface, Floors[_dice.Below(3)], null, null, null, null);
                masks.Add(new(MaskIds[i], owner, target, kind, footprint));
            }
            var limits = made.Limits;
            var unbounded = limits;
            if (_dice.Chance(6)) limits = limits with { MaxRuleCandidates = _dice.Below(12) };
            bool emptyMasks = _dice.Chance(12);
            // Two masks whose seats refuse in different ways, so that their order shows. Random scenes hardly meet this.
            bool staged = index % 10 == 7;
            if (emptyMasks && !staged) limits = limits with { MaxMaskCandidates = 0 };
            if (staged)
            {
                rules.Clear();
                masks.Clear();
                solid = true;
                for (int i = 0; i < 2; i++)
                {
                    string id = "q" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    masks.Add(new(MaskIds[i], new(MapPrefabReferenceScope.World, MapPrefabChildKind.Placement, id),
                        new(MapSupportBindingKind.Surface, "floor", null, null, null, null), MapFoliageClearanceKind.Solid,
                        new(-8f, -8f, 8f, 8f)));
                    poses[MapEffectiveContext.Key(MapPrefabChildKind.Placement, id)] = new(minX, 0, minZ, 0, 1);
                    seats.RemoveAll(s => s.PlacementId == id);
                    seats.Add(new(id, Seat(i == 0 ? MapSupportStatus.NoSupport : MapSupportStatus.MissingGeometry, null)));
                }
            }
            // A door one metre east of a candidate has that candidate exactly on its radius.
            if (index % 10 == 3)
            {
                limits = unbounded;
                rules.Clear();
                rules.Add(new(RuleIds[0], "door", null, MapFoliageClearanceKind.Door, new(-2f, -2f, 2f, 2f)));
                masks.Clear();
                ordinals.Clear();
                (indoors, solid, door, fade) = (false, false, 1f, 0f);
                _placements.Clear();
                var exact = Exact(made.Layer, chunk);
                for (int quarter = 1; quarter < 4 && exact.Count != 0; quarter++)
                {
                    var (x, z) = exact[exact.Count * quarter / 4];
                    string id = "d" + quarter.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    poses.Add(MapEffectiveContext.Key(MapPrefabChildKind.Placement, id),
                        new MapEffectiveTransform((double)x + 1.0, 0, z, 0, 1));
                    _placements.Add(new(id, "prop", "door", null, new(Vector3.Zero, 0, 1), []));
                    seats.Add(new(id, Seat(MapSupportStatus.Supported, "floor")));
                }
            }
            Limits = limits;
            _inspected = _placements.Count + _dice.Below(3);
            long maskInspected = _dice.Below(3);
            made.Clearing(indoors, solid, door, fade, ordinals, rules, masks);
            Foliage = new(1, [dress is null ? made.Layer : dress(made.Layer)]);
            var context = new MapEffectiveContext(new MapSurfaceSet(), poses, new string('0', 64), []);
            var product = new MapEffectiveResolutionProduct(context, new MapEffectiveSurfaceSource(context), _placements, seats, null,
                new MapBuildingIntent(1, [], [], [], []), new Dictionary<string, MapExactPoint>(),
                new Dictionary<string, IReadOnlyList<MapExactPoint>>(), [], [], [], new MapQueryLimits());
            Transforms = product.Transforms;
            ClearanceOwners = new(Foliage, product, _ => made.View, false, (_, _) => maskInspected);
        }

        public MapFoliageSet? Foliage { get; private set; }
        public MapAssetClosure Assets => Models!;
        internal void Replace(MapFoliageLayer layer) => Foliage = new(1, [layer]);
        public IReadOnlyList<MapSurfaceRef> DeclaredSurfaces => _made.Declared;
        public IReadOnlyDictionary<string, MapEffectiveTransform> Transforms { get; }
        public MapFoliageOwners ClearanceOwners { get; }
        public MapScopedSurfaces Acquire(MapSurfaceScope scope) => _made.View;
        public IReadOnlyDictionary<string, MapPaintRegionSet> PaintFor(MapSurfaceScope scope) => _made.Paint;
        public IReadOnlyDictionary<MapFoliageChunkKey, string> DensityDigests(MapFoliageLayer layer) =>
            new Dictionary<MapFoliageChunkKey, string>();
        public IReadOnlyList<MapSurfaceRef> SupportFloorsFor(MapFoliageLayer layer, MapFoliageChunkKey chunk) =>
            _made.Declared.Where(s => s.Role == MapSurfaceRole.SupportFloor).ToArray();
        public IReadOnlyList<MapResolvedPlacement> PlacementsIn(MapFoliageRect bounds, out long candidates)
        {
            candidates = _inspected;
            return _placements;
        }
        public MapEffectiveTransform Pose(MapPrefabReference owner) =>
            Transforms.GetValueOrDefault(MapEffectiveContext.Key(owner.Kind, owner.Id), new(0, 0, 0, 0, 1));
        public void RequireChunk(MapFoliageLayer layer, MapFoliageChunkKey chunk)
        {
            if (!Captured) throw MapFoliageDistribution.Refuse(MapFoliageStatus.Unavailable, "window");
        }

        // The candidates on the raster whose X plus one metre is exact in binary32.
        private static List<(float X, float Z)> Exact(MapFoliageLayer layer, MapFoliageChunkKey chunk)
        {
            var exact = new List<(float, float)>();
            var clip = MapFoliageDistribution.Rectangle(layer, chunk);
            var range = MapFoliageLatticeRange.Of(clip.MinX, clip.MinZ, clip.MaxX, clip.MaxZ, layer.Spacing);
            var evaluator = MapPlantScanCase.Evaluator(layer);
            for (long z = range.MinZ; z <= range.MaxZ; z++)
                for (long x = range.MinX; x <= range.MaxX; x++)
                {
                    var c = evaluator.Candidate((int)x, (int)z);
                    if (MapPlantGroundTraceTests.OnRaster(layer, clip, c) &&
                        (float)((double)c.WorldX + 1.0) - c.WorldX == 1f)
                        exact.Add((c.WorldX, c.WorldZ));
                }
            return exact;
        }

        private MapFoliageRect Footprint()
        {
            float width = (1 + _dice.Below(12)) * 0.5f, depth = (1 + _dice.Below(12)) * 0.5f;
            float x = -width * 0.5f + (_dice.Below(5) - 2) * 0.25f, z = -depth * 0.5f + (_dice.Below(5) - 2) * 0.25f;
            return new(x, z, x + width, z + depth);
        }

        private MapSupportResult Seat(MapSupportStatus status, string? surface) => new(status,
            surface is null ? null : new MapFaceKey(surface, new MapPatchKey(surface, 0, 0), 0, 0, 0, MapSide.Front),
            0, null, null, null, null, null, _made.View.ReadWitness);
    }
}
