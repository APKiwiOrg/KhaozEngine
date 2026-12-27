using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPrefabCapacityTraceTests
{
    public static IEnumerable<object[]> Cases()
    {
        string fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", "prefab-capacity.tsv");
        foreach (string row in File.ReadLines(fixture))
            yield return row.Split('\t');
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Capacity_accepts_its_boundary_and_reports_the_first_excess(
        string name, string maximum, string budget, string path, string exact, string excess)
    {
        int limit = int.Parse(maximum, CultureInfo.InvariantCulture);
        using var at = JsonDocument.Parse(exact);
        using var over = JsonDocument.Parse(excess);
        Check(at.RootElement, name, limit);
        var error = Assert.Throws<MapDocumentException>(() => Check(over.RootElement, name, limit));
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, error.Reason);
        Assert.Equal(budget, error.Budget);
        Assert.Equal(path, error.FieldPath);
        Assert.Equal(limit, error.Limit);
        Assert.Equal(limit + 1, name == "payload" ? error.ActualByteCount : error.ActualCount);
        Assert.Equal("MapPrefabCapacity", error.Operation);
    }

    [Fact]
    public void Copy_capacity_measures_the_written_set()
    {
        using var root = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", "prefab-copy-size.tsv")));
        JsonElement input = root.RootElement;
        MapPrefabSet set = MapPrefabJson.Read<MapPrefabSet>(input);
        byte[] written = MapPrefabJson.Bytes(set);
        Assert.True(written.Length > input.GetRawText().Length);
        MapPrefabCapacity.RequirePayloadBytes(written.Length, "Prefab", maximumPayloadBytes: written.Length);
        var error = Assert.Throws<MapDocumentException>(() =>
            MapPrefabCapacity.RequirePayloadBytes(written.Length, "Prefab", maximumPayloadBytes: written.Length - 1));
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, error.Reason);
        Assert.Equal("PayloadBytes", error.Budget);
        Assert.Equal("ByteLength", error.FieldPath);
        Assert.Equal(written.Length, error.ActualByteCount);
        Assert.Equal(written.Length - 1, error.Limit);
    }

    static void Check(JsonElement value, string name, int limit)
    {
        var defaults = MapPrefabJson.Limits;
        var limits = name switch
        {
            "instances" => defaults with { MaxInstances = limit },
            "children" => defaults with { MaxChildren = limit },
            "references" => defaults with { MaxReferenceEdges = limit },
            "patches" => defaults with { MaxPatches = limit },
            "records" => defaults with { MaxRecords = limit },
            "geometry" => defaults with { MaxGeometryElements = limit },
            "entries" => defaults with { MaxBindings = limit },
            "overrides" => defaults with { MaxOverrides = limit },
            "transfers" => defaults with { MaxTransfers = limit },
            "payload" => defaults,
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
        if (name == "payload") MapPrefabJson.ReadWithPayloadByteLimitForTests<JsonElement>(value, limit);
        else MapPrefabJson.PreflightWithCapacityLimitsForTests(value, limits);
    }
}
