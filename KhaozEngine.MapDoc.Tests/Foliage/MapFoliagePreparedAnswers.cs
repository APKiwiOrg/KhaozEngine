using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.Terrain;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Foliage;

internal static class MapFoliagePreparedAnswers
{
    static readonly JsonSerializerOptions Options = new() { IncludeFields = true, Converters = { new FloatBits() } };

    internal static void Compare(PlantCase plants, MapFoliageEvaluationWork exact)
    {
        var context = plants.Capture();
        byte[] before;
        using (exact.ObserveForTests()) before = Answer();
        Assert.Equal(before, Answer());

        byte[] Answer()
        {
            var rows = new List<(MapFoliageDecision Decision, MapFoliageSurfacePoint? Surface)>();
            var result = MapFoliageDistribution.Query(context, plants.Layer, plants.Area,
                observe: row => rows.Add((row, row.Surface)));
            return JsonSerializer.SerializeToUtf8Bytes(new { Result = result, Rows = rows.ToArray() }, Options);
        }
    }

    internal static (int PolygonsSaved, bool Evicted) CompareAdmitted(PlantCase plants)
    {
        using var stored = plants.Unloaded.Length == 0 ? null : new FoliageStorageFixtures.DirectoryScope();
        if (stored is not null)
        {
            MapDocumentFile.SaveTiled(plants.World.Document, stored.Root);
            foreach (var key in plants.Unloaded) SurfaceStorageFixtures.DeletePayload(stored.Root, key);
        }
        MapFoliageGenerationContext Capture() => plants.Capture(stored is null ? null : MapStoredSurfaceSource.Open(stored.Root));
        var context = Capture();
        var layer = MapFoliageDistribution.Layer(context, plants.Layer);
        var area = plants.Area;
        int firstX = MapFoliageDistribution.ChunkIndex(layer, area.MinX, true);
        int lastX = MapFoliageDistribution.ChunkIndex(layer, MathF.BitDecrement(area.MaxX), true);
        int firstZ = MapFoliageDistribution.ChunkIndex(layer, area.MinZ, false);
        int lastZ = MapFoliageDistribution.ChunkIndex(layer, MathF.BitDecrement(area.MaxZ), false);
        int chunks = 0;
        int polygonsSaved = 0;
        bool evicted = false;
        for (int z = firstZ; z <= lastZ; z++)
            for (int x = firstX; x <= lastX; x++)
            {
                var key = new MapFoliageChunkKey(x, z);
                var rect = MapFoliageDistribution.Rectangle(layer, key);
                var clip = new RectArea(MathF.Max(rect.MinX, area.MinX), MathF.Max(rect.MinZ, area.MinZ),
                    MathF.Min(rect.MaxX, area.MaxX), MathF.Min(rect.MaxZ, area.MaxZ));
                if (clip.MinX >= clip.MaxX || clip.MinZ >= clip.MaxZ) continue;
                chunks++;
                var exact = Run(key, clip, new MapSceneLimits().MaxPreparedBytes, exact: true);
                var cached = Run(key, clip, new MapSceneLimits().MaxPreparedBytes, exact: false);
                Assert.Equal(exact.Answer, cached.Answer);
                long allowance = exact.Peak + cached.RoomBytes;
                var tightExact = Run(key, clip, allowance, exact: true, cached.WarmRow);
                var tightCached = Run(key, clip, allowance, exact: false, cached.WarmRow);
                Assert.Equal(exact.Answer, tightExact.Answer);
                Assert.Equal(tightExact.Answer, tightCached.Answer);
                polygonsSaved += exact.PolygonCompiles - cached.PolygonCompiles;
                evicted |= tightCached.Evicted;
            }
        Assert.True(chunks > 0);
        return (polygonsSaved, evicted);

        (byte[] Answer, long Peak, int PolygonCompiles, int WarmRow, long RoomBytes, bool Evicted) Run(
            MapFoliageChunkKey key, RectArea clip, long allowance, bool exact, int pressureAfter = -1)
        {
            var inputs = stored is null ? context : Capture();
            var work = new MapFoliageEvaluationWork
            {
                EveryPrismForTests = exact, EveryNeighbourForTests = exact, EveryCellForTests = exact,
                EveryPaintPatchForTests = exact,
            };
            using var observation = work.ObserveForTests();
            var admission = new MapSceneAdmission(new(MaxPreparedBytes: allowance));
            using var active = admission.Enter();
            using var preparation = admission.BeginPreparation();
            var limits = new MapFoliageLimits
            {
                ChargePreparation = admission.ReserveBytes,
                AllocateInstances = admission.ReserveBytes,
                ReleaseInstances = admission.ReleaseUnusedBytes,
            };
            var rows = new List<(MapFoliageDecision Decision, MapFoliageSurfacePoint? Surface)>();
            int warmRow = -1, askedAtEviction = int.MaxValue;
            long roomBytes = 0;
            var batch = MapFoliageDistribution.GenerateInstances(inputs, plants.Layer, key, limits, clip, Observe);
            var instances = Enumerable.Range(0, batch.Count).Select(i => new { Key = batch.Key(i), Instance = batch.Columns[i] }).ToArray();
            byte[] answer = JsonSerializer.SerializeToUtf8Bytes(new { batch.Status, batch.DependencyDigest, Instances = instances, Rows = rows.ToArray() }, Options);
            return (answer, admission.PeakBytes, work.PolygonCompiles, warmRow, roomBytes, work.AskedPoints > askedAtEviction);

            void Observe(MapFoliageDecision row)
            {
                long OptionalBytes() => admission.RemainingPreparedBytes + admission.WorkspaceBytes + admission.RetainedBytes - allowance;
                long optional = OptionalBytes();
                if (warmRow < 0 && optional > 0 && work.PolygonCompiles > 0)
                {
                    warmRow = rows.Count;
                    roomBytes = optional;
                }
                if (rows.Count == pressureAfter)
                {
                    using var required = admission.Workspace();
                    required.Reserve(admission.RemainingPreparedBytes);
                    if (optional > 0 && OptionalBytes() == 0) askedAtEviction = work.AskedPoints;
                }
                rows.Add((row, row.Surface));
            }
        }
    }

    sealed class FloatBits : JsonConverter<float>
    {
        public override float Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            BitConverter.Int32BitsToSingle(reader.GetInt32());

        public override void Write(Utf8JsonWriter writer, float value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(BitConverter.SingleToInt32Bits(value));
    }
}
