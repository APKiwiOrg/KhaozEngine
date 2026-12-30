using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Support;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapSceneTraceRow
{
    static readonly JsonSerializerOptions Bits = CreateOptions();

    internal static string Capture(MapSceneSourceResult capture) => string.Join('\t',
        capture.Status, capture.Findings.Count, Capacity(capture.Capacity), Work(capture.Work), capture.Work.RetainedBytes);

    internal static string Window(MapScopedSceneResult result, long preparedBytes, bool full)
    {
        var witness = result.Witness;
        return string.Join('\t', result.Status, result.Findings.Count, Capacity(result.Capacity), Work(result.Work),
            preparedBytes, result.Work.RetainedBytes, witness.ClosureHash, witness.SourceGeneration, witness.ScopeDigest,
            witness.CompleteForScope ? 1 : 0, witness.WholeWorldComplete ? 1 : 0, Keys(witness.Required, full),
            Keys(witness.Present, full), Keys(witness.KnownEmpty, full), Keys(witness.Unavailable, full),
            result.Scene is { } scene ? Product(scene, full) + "\t" + Column(Surface(scene.SurfaceView), full) :
                string.Join('\t', Enumerable.Repeat("-", 25)));
    }

    internal static string Capacity(MapSceneCapacity? capacity) => capacity is null ? "-" :
        FormattableString.Invariant($"{capacity.LimitName},{capacity.Requested},{capacity.Allowance}");

    static string Work(MapSceneWork work) => FormattableString.Invariant(
        $"{work.TileReads},{work.MetadataRows},{work.Memberships},{work.ScannedBytes},{work.PreparedFaces},{work.PayloadReads},{work.IndexNodesVisited}");

    static string Keys(IReadOnlyList<MapSceneResourceKey> keys, bool full) =>
        Column(keys.Select(key => (object)new[] { key.Kind, key.Id }), full);

    static string Product(MapScopedScene scene, bool full)
    {
        var product = scene.Product;
        var intent = scene.CapturedBuildingIntent;
        var foliage = scene.CapturedFoliage;
        return string.Join('\t', product.Digest, product.AnnotationDigest,
            Column(product.Transforms.OrderBy(row => row.Key, StringComparer.Ordinal).Select(row => (object)row), full),
            Column(scene.Placements, full), Column(product.PlacementSupports.Select(row => (object)new { row.PlacementId, Seat = Seat(row.Support) }), full),
            Column(product.SupportRequests.OrderBy(row => row.Key, StringComparer.Ordinal).Select(row => (object)row), full),
            Column(scene.Witness.Required.Where(scene.Source.Data.Producing.ContainsKey).Select(key => (object)new
            { Key = key, Owner = scene.Source.Data.Producing[key] }), full),
            Column(product.Attachments, full), Column(intent.Storeys, full),
            Column(product.CapturedWater?.Media, full), Column(product.CapturedWater?.Bodies, full),
            Column(product.WaterCorners.OrderBy(row => row.Key, StringComparer.Ordinal).Select(row => (object)row), full),
            Column(product.EffectiveLights, full), Column(product.EffectiveMarkers, full), Column(product.MarkerSupports.Select(row => (object)new { row.MarkerId, Seat = Seat(row.Support) }), full),
            Column(intent.Roofs, full), Column(intent.RoofLinks, full), Column(intent.RoofGroups, full),
            Column(scene.PaintRegions.OrderBy(row => row.Key, StringComparer.Ordinal).Select(row => (object)row), full),
            Column(scene.SurfacesForTests.Refs, full), Column(Patches(scene), full),
            foliage?.PayloadVersion.ToString(CultureInfo.InvariantCulture) ?? "-",
            Column(foliage?.Layers.Select(Layer), full),
            Column(foliage?.Layers.SelectMany(layer => layer.Chunks.Select(chunk => (object)new
            { Layer = layer.Id, chunk.Key, chunk.Sha256 })), full));
    }

    static IEnumerable<object> Patches(MapScopedScene scene)
    {
        var digests = scene.SurfaceView.Witness.Present.ToDictionary();
        foreach (var row in scene.SurfacesForTests.Patches.OrderBy(row => row.Key))
            yield return new { row.Key, Digest = digests.GetValueOrDefault(row.Key) ?? scene.Product.CapturedContext.PatchDigests.Of(row.Value) };
    }

    static object Seat(MapSupportResult seat) => new
    {
        seat.Status, seat.Face, seat.WorldY, seat.Normal, seat.IsCaptureSupport, seat.Compatibility, seat.SpaceId,
        seat.Via, Capacity = Capacity(seat.Capacity), seat.Witness
    };

    static object Layer(MapFoliageLayer layer) => new
    {
        layer.PayloadVersion, layer.Id, layer.Support, layer.OriginX, layer.OriginZ, layer.CellSize, layer.Width,
        layer.Depth, layer.RowDirection, layer.Seed, layer.Spacing, layer.ScaleMin, layer.ScaleMax, layer.RootOffset,
        layer.Models, layer.AllowedVisibleMaterials, layer.Materials, layer.Policy, layer.ExcludeIndoors,
        layer.ExcludeSolidObjects, layer.DoorClearance, layer.EdgeFade, layer.CompatibilityOrdinals,
        layer.ClearanceRules, layer.ExceptionMasks, layer.OwnerSupports, layer.ChunkDigests
    };

    static object[] Surface(MapScopedSurfaces view) =>
    [
        new { view.Status, view.PagesRead, view.RecordReads, Capacity = Capacity(view.Capacity), view.ReadWitness, view.Scope.Digest },
        view.Surfaces.Select(surface => new { Surface = surface, Pose = Pose(view, "Surface:" + surface.Id) }),
        view.FactsForTests.Reads.Select(read => new { read.Key, read.Status, read.SemanticSha256 }),
        view.Witness.Records.Select(record => new { Record = record, Pose = Pose(view, "Record:" + record.Id) }),
        view.Witness.KnownEmpty, view.Witness.Unavailable
    ];

    static KhaozEngine.MapDoc.Prefabs.MapEffectiveTransform? Pose(MapScopedSurfaces view, string key) =>
        view.EffectiveContext is { } context && context.Transforms.TryGetValue(key, out var pose) ? pose : null;

    internal static string Json<T>(T value) => JsonSerializer.Serialize(value, Bits);

    static string Column(IEnumerable<object>? rows, bool full)
    {
        if (rows is null) return "-";
        string[] lines = rows.Select(row => Json(row)).ToArray();
        string text = lines.Length == 0 ? "" : string.Join('\n', lines) + "\n";
        string digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        return FormattableString.Invariant($"{lines.Length}:{digest}") +
            (full ? ":" + Json(lines) : "");
    }

    static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions { IncludeFields = true };
        options.Converters.Add(new SingleBits());
        options.Converters.Add(new DoubleBits());
        return options;
    }

    sealed class SingleBits : JsonConverter<float>
    {
        public override float Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, float value, JsonSerializerOptions options) =>
            writer.WriteStringValue(BitConverter.SingleToUInt32Bits(value).ToString("x8", CultureInfo.InvariantCulture));
    }

    sealed class DoubleBits : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) =>
            writer.WriteStringValue(BitConverter.DoubleToUInt64Bits(value).ToString("x16", CultureInfo.InvariantCulture));
    }
}
