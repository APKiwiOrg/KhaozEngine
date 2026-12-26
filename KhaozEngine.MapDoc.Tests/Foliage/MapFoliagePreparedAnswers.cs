using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using KhaozEngine.MapDoc.Foliage;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Foliage;

internal static class MapFoliagePreparedAnswers
{
    static readonly JsonSerializerOptions Options = new() { IncludeFields = true, Converters = { new FloatBits() } };

    internal static void Compare(PlantCase plants, MapFoliageLimits exact, MapFoliageLimits? prepared = null)
    {
        var context = plants.Capture();
        byte[] before = Answer(exact);
        Assert.Equal(before, Answer(prepared));

        byte[] Answer(MapFoliageLimits? limits)
        {
            var rows = new List<(MapFoliageDecision Decision, MapFoliageSurfacePoint? Surface)>();
            var result = MapFoliageDistribution.Query(context, plants.Layer, plants.Area, limits,
                row => rows.Add((row, row.Surface)));
            return JsonSerializer.SerializeToUtf8Bytes(new { Result = result, Rows = rows.ToArray() }, Options);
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
