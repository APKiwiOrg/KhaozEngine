using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Foliage;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPlantInstanceTraceTests
{
    private const int Cases = 120;
    private static readonly (string Name, MapPlantGroundTheme Ground, bool Posed)[] Themes =
        [("plain", MapPlantGroundTheme.Plain, false), ("layered", MapPlantGroundTheme.Layered, false),
         ("spaces", MapPlantGroundTheme.Spaces, false), ("posed-plain", MapPlantGroundTheme.Plain, true),
         ("posed-layered", MapPlantGroundTheme.Layered, true), ("posed-spaces", MapPlantGroundTheme.Spaces, true)];
    private static readonly string[] Names = ["tuft", "fern", "reed", "moss"];

    [Fact]
    public void PlantsOfAChunkMatchTheNativeInstances()
    {
        var assets = Assets();
        var rows = new List<string> { "theme\tcase\tstatus\ttied\tdecisions\tinstances\tsha256" };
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
            long decisions = 0;
            for (int index = 0; index < (Themes[theme].Posed ? 32 : Cases); index++)
            {
                var made = MapPlantGroundCase.Make(Themes[theme].Ground, index, Themes[theme].Posed);
                var dress = new Dress(theme % 3, index);
                MapFoliageLayer layer = null!;
                var scene = new MapPlantClearanceTraceTests.Scene(made, theme % 3, index, drawn => layer = dress.Apply(drawn))
                { Models = assets };
                scene.Captured = dress.Captured;
                scene.Limits = dress.Apply(scene.Limits);
                (int X, int Z)? accepted = null;
                if (dress.Tied)
                {
                    Generate(scene, layer, dress.Chunk, decision =>
                    {
                        if (accepted is null && decision.Distribution.Instance is not null)
                            accepted = (decision.Address.X, decision.Address.Z);
                    });
                    if (accepted is { } at)
                    {
                        layer = dress.Tie(layer, at.X, at.Z);
                        scene.Replace(layer);
                    }
                }
                words.Clear();
                long asked = 0;
                var batch = Generate(scene, layer, dress.Chunk, decision =>
                {
                    one.Clear();
                    Write(one, decision);
                    words.Add(one.Digest());
                    group.Tally((int)decision.Reason);
                    asked++;
                    if (dump is not null)
                        details.Add(FormattableString.Invariant(
                            $"{Themes[theme].Name}\t{index}\t{decision.Address.X}\t{decision.Address.Z}\t{(int)decision.Reason}\t{(int)decision.Distribution.Kind}"));
                });
                Write(words, batch);
                if (batch.Status != MapFoliageStatus.Complete) group.Tally(100 + (int)batch.Status);
                string digest = words.Digest();
                group.Add(digest);
                decisions += asked;
                rows.Add(FormattableString.Invariant(
                    $"{Themes[theme].Name}\t{index}\t{(int)batch.Status}\t{(accepted is null ? 0 : 1)}\t{asked}\t{batch.Count}\t{digest}"));
                cellWork.Neighbours.Clear();
            }
            cellRows.Add(MapPlantCellTrace.Row(Themes[theme].Name, cellWork));
            groups.Add(group.Row(Themes[theme].Name, decisions));
        }
        if (dump is not null) File.WriteAllLines(Path.Combine(dump, "instances.managed.tsv"), details);
        WriteScaleCases(rows, assets);
        WriteDecompositionCases(rows);
        MapPlantGroundTraceTests.Fixture("plant-instance-cases.tsv", rows);
        MapPlantGroundTraceTests.Fixture("plant-instance-groups.tsv", groups);
        if (MapPlantCellTrace.Enabled && !MapPlantCellTrace.EveryClearance)
            MapPlantGroundTraceTests.Fixture("plant-cell-instance.tsv", cellRows);
    }

    private static void WriteScaleCases(List<string> rows, MapAssetClosure assets)
    {
        float overflow = MathF.ScaleB(1f, 64);
        (string Name, float Scale, bool Posed, int? MaxSamples)[] cases =
        [
            ("overflow", overflow, false, null),
            ("below-overflow", MathF.BitDecrement(overflow), false, null),
            ("small-posed", 0.00005f, true, null),
            ("full-before-overflow", overflow, false, 0),
        ];
        rows.Add("scale\tstatus\tdecisions\tsamples\tinstances\ttilted");
        foreach (var (name, scale, posed, maxSamples) in cases)
        {
            const int seed = 6;
            var made = MapPlantGroundCase.Make(MapPlantGroundTheme.Plain, seed, posed);
            var dress = new Dress(0, seed, scale);
            MapFoliageLayer layer = null!;
            var scene = new MapPlantClearanceTraceTests.Scene(made, 0, seed, drawn => layer = dress.Apply(drawn))
            { Models = assets };
            scene.Captured = dress.Captured;
            scene.Limits = dress.Apply(scene.Limits);
            if (maxSamples is int limit) scene.Limits = scene.Limits with { MaxSamples = limit };
            int decisions = 0;
            bool tilted = false;
            var batch = Generate(scene, layer, dress.Chunk, decision =>
            {
                decisions++;
                if (decision.Distribution.Instance is not null && decision.Surface is { } surface)
                    tilted |= surface.Normal.X != 0f || surface.Normal.Z != 0f;
            });
            rows.Add(FormattableString.Invariant(
                $"{name}\t{(int)batch.Status}\t{decisions}\t{batch.Work.Samples}\t{batch.Count}\t{(tilted ? 1 : 0)}"));
        }
    }

    private static void WriteDecompositionCases(List<string> rows)
    {
        float overflow = MathF.ScaleB(1f, 64);
        float[] scales =
        [
            0f, 0.00005f, MathF.BitDecrement(0.0001f), 0.0001f, MathF.BitIncrement(0.0001f),
            0.01f, 1f, -1f, 32f, MathF.BitDecrement(overflow), overflow,
        ];
        float[] shears = [0f, 0.1f, 0.1422f, 0.1428f, 0.2f, 1f];
        rows.Add("basis\tm11\tm12\tm13\tm21\tm22\tm23\tm31\tm32\tm33\tdecomposable");
        for (int i = 0; i < 192; i++)
        {
            var dice = new MapGroundRandom(0x6261736973UL, i);
            float x = scales[dice.Below(scales.Length)];
            float y = scales[dice.Below(scales.Length)];
            float z = scales[dice.Below(scales.Length)];
            float shear = shears[i % shears.Length];
            float skew = y * shear;
            Vector3 a, b, c;
            if ((i & 1) == 0)
            {
                a = new(x, 0, 0);
                b = new(skew, y, 0);
                c = new(0, 0, z);
            }
            else
            {
                float alongX = skew * 0.8f, alongZ = skew * -0.6f;
                a = new(x * 0.8f, 0, x * -0.6f);
                b = new(alongX + y * 0.36f, y * 0.8f, alongZ + y * 0.48f);
                c = new(z * 0.48f, z * -0.6f, z * 0.64f);
            }
            (a, b, c) = (i % 3) switch { 0 => (a, b, c), 1 => (b, c, a), _ => (c, a, b) };
            var value = new Matrix4x4(a.X, a.Y, a.Z, 0, b.X, b.Y, b.Z, 0, c.X, c.Y, c.Z, 0, 0, 0, 0, 1);
            var row = new string[11];
            row[0] = "basis";
            for (int axis = 0; axis < 3; axis++)
                for (int cell = 0; cell < 3; cell++)
                    row[axis * 3 + cell + 1] = BitConverter.SingleToUInt32Bits(value[axis, cell]).ToString("x8");
            row[^1] = Matrix4x4.Decompose(value, out _, out _, out _) ? "1" : "0";
            rows.Add(string.Join('\t', row));
        }
    }

    private static MapFoliageInstanceBatch Generate(MapPlantClearanceTraceTests.Scene scene, MapFoliageLayer layer,
        MapFoliageChunkKey chunk, Action<MapFoliageDecision> observe) =>
        MapFoliageDistribution.GenerateInstances((IMapFoliageInputs)scene, layer.Id, chunk, scene.Limits, null, observe);

    private static void Write(MapGroundWords words, MapFoliageDecision decision)
    {
        words.Add(decision.Address.X);
        words.Add(decision.Address.Z);
        words.Add((int)decision.Reason);
        words.Add((int)decision.Distribution.Kind);
        words.Add(decision.Surface is null ? 0 : 1);
        if (decision.Surface is { } point) MapPlantGroundTraceTests.Write(words, point);
        if (decision.Distribution.Instance is not { } instance) return;
        MapPlantGroundTraceTests.Text(words, instance.ModelId);
        words.Add(decision.Distribution.Scale);
        words.Add(decision.Distribution.YawRadians);
        words.Add(instance.Position);
        Write(words, instance.Transform);
        words.Add(instance.ThinningRank);
    }

    // A refused batch has no columns, and reads as an empty one.
    internal static void Write(MapGroundWords words, MapFoliageInstanceBatch batch)
    {
        words.Add((int)batch.Status);
        words.Add(batch.Count);
        var columns = batch.Status == MapFoliageStatus.Complete ? batch.Columns : null;
        var models = columns?.ModelIds ?? [];
        words.Add(models.Count);
        foreach (string model in models) MapPlantGroundTraceTests.Text(words, model);
        words.Add(batch.SupportIds.Length);
        foreach (string? support in batch.SupportIds) MapPlantGroundTraceTests.Text(words, support!);
        if (columns is null) return;
        var positions = columns.Positions.Span;
        var transforms = columns.Transforms.Span;
        var ranks = columns.Ranks.Span;
        for (int i = 0; i < batch.Count; i++)
        {
            var address = batch.Key(i).Address;
            words.Add(address.X);
            words.Add(address.Z);
            MapPlantGroundTraceTests.Text(words, address.SupportOwnerId!);
            words.Add(columns.ModelIndex(i));
            words.Add(positions[i]);
            Write(words, transforms[i]);
            words.Add(ranks[i]);
        }
    }

    private static void Write(MapGroundWords words, in Matrix4x4 value)
    {
        for (int row = 0; row < 4; row++)
            for (int column = 0; column < 4; column++)
                words.Add(value[row, column]);
    }

    private static MapAssetClosure Assets()
    {
        var bytes = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["mesh"] = "mesh"u8.ToArray(), ["ground"] = "ground"u8.ToArray() };
        string[] none = [];
        MapAssetRef Reference(string id) =>
            new(id, "assets/" + id, Convert.ToHexStringLower(SHA256.HashData(bytes[id])), 1);
        object Resource(string id, string kind)
        {
            var reference = Reference(id);
            return new
            {
                reference = new { id, path = reference.Path, sha256 = reference.Sha256, payloadVersion = 1 },
                kind,
                dependencies = none,
            };
        }
        bytes["models"] = JsonSerializer.SerializeToUtf8Bytes(new
        {
            payloadVersion = 1,
            assets = Names.Select(id => new
            {
                id,
                meshResourceId = "mesh",
                supportResourceIds = none,
                materialResourceIds = none,
                lodResourceIds = none,
                lightResourceIds = none,
                sourceUnitsToMetres = 1f,
                renderBounds = new { min = new { x = -1, y = 0, z = -1 }, max = new { x = 1, y = 1, z = 1 } },
                source = "invented",
                license = "CC0",
                textured = false,
            }).ToArray(),
            // The mesh of every model and the material every layer of these scenes names, for the managed digest.
            resources = new[] { Resource("mesh", "Mesh"), Resource("ground", "Material") },
        });
        return MapAssetClosure.Load([Reference("models")], new Source(bytes));
    }

    private sealed class Source(Dictionary<string, byte[]> bytes) : IMapAssetSource
    {
        public ReadOnlyMemory<byte> Read(MapAssetRef reference) => bytes[reference.Id];
    }

    /// <summary>The draws that dress one clearance scene, in the order of the native driver.</summary>
    private sealed class Dress
    {
        private static readonly float[] Weights = [1f, 1f, 2f, 0.5f, 0.25f, 3f];
        private static readonly float[] ScaleFloors = [0.5f, 0.8f, 1f];
        private static readonly float[] ScaleSpans = [0f, 0.25f, 0.6f];
        private static readonly float[] RootOffsets = [0f, -0.01f, 0.25f, -0.5f];

        private readonly List<MapFoliageModel> _models = [];
        private readonly int _first;
        private readonly float _scaleMin, _scaleMax, _rootOffset;
        private readonly bool _narrow, _open, _full;
        private readonly int? _samples, _querySamples, _candidates;

        internal MapFoliageChunkKey Chunk { get; }
        internal bool Captured { get; }
        internal bool Tied { get; }

        internal Dress(int theme, int index, float? fixedScale = null)
        {
            var dice = new MapGroundRandom(0x696e7374UL + (ulong)theme * 0x100000001b3UL, index);
            int count = 1 + dice.Below(4);
            _first = dice.Below(4);
            for (int i = 0; i < count; i++) _models.Add(new(Names[(_first + i) % 4], Weights[dice.Below(6)]));
            _scaleMin = ScaleFloors[dice.Below(3)];
            _scaleMax = _scaleMin + ScaleSpans[dice.Below(3)];
            if (fixedScale is float scale) _scaleMin = _scaleMax = scale;
            _rootOffset = RootOffsets[dice.Below(4)];
            // One sample leaves almost every candidate off the raster, so only the digest prepares the chunk.
            _narrow = dice.Chance(8);
            Chunk = dice.Chance(8) ? new(-1, 0) : dice.Chance(8) ? new(1, 0) : new(0, 0);
            Captured = !dice.Chance(20);
            if (dice.Chance(8)) _samples = dice.Below(12);
            if (dice.Chance(8)) _querySamples = dice.Below(12);
            if (dice.Chance(16)) _candidates = dice.Below(200);
            Tied = dice.Chance(3);
            // Half of the cases clear nothing and half have a full raster, or few candidates grow.
            _open = dice.Chance(2);
            _full = dice.Chance(2);
        }

        internal MapFoliageLimits Apply(MapFoliageLimits limits) => limits with
        {
            MaxSamples = _samples ?? limits.MaxSamples,
            MaxQuerySamples = _querySamples ?? limits.MaxQuerySamples,
            MaxCandidates = _candidates ?? limits.MaxCandidates,
        };

        internal MapFoliageLayer Apply(MapFoliageLayer layer) =>
            With(layer, _narrow ? 1 : layer.Width, _narrow ? 1 : layer.Depth, _models);

        // Two models whose weights split exactly on the model channel of one address.
        internal MapFoliageLayer Tie(MapFoliageLayer layer, int x, int z)
        {
            float pick = MapPlantScanCase.Evaluator(layer).Candidate(x, z).ModelPick;
            return With(layer, layer.Width, layer.Depth,
                [new(Names[_first], pick), new(Names[(_first + 1) % 4], 1f - pick)]);
        }

        private MapFoliageLayer With(MapFoliageLayer layer, int width, int depth, IReadOnlyList<MapFoliageModel> models) =>
            new(1, layer.Id, layer.Support, layer.OriginX, layer.OriginZ, layer.CellSize, width, depth, layer.RowDirection,
                layer.Seed, layer.Spacing, _scaleMin, _scaleMax, _rootOffset, models, layer.AllowedVisibleMaterials,
                layer.Materials, layer.Policy, !_open && layer.ExcludeIndoors, !_open && layer.ExcludeSolidObjects,
                _open ? 0f : layer.DoorClearance, layer.EdgeFade, layer.CompatibilityOrdinals,
                _open ? [] : layer.ClearanceRules, _open ? [] : layer.ExceptionMasks, layer.OwnerSupports,
                _full ? layer.Chunks.Select(Full).ToArray() : layer.Chunks);

        private static MapFoliageChunk Full(MapFoliageChunk chunk)
        {
            var bytes = new byte[MapFoliageChunk.ByteLength];
            Array.Fill(bytes, byte.MaxValue);
            return new(chunk.Key, bytes);
        }
    }
}
