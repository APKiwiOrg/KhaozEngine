using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileHandoverFieldTests
{
    public static IEnumerable<object[]> RowFields()
    {
        foreach (Type type in new[] { typeof(TileObject), typeof(TileMarker) })
            foreach (PropertyInfo property in Settable(type))
                yield return [type.Name, property.Name];
    }

    [NativeTheory]
    [MemberData(nameof(RowFields))]
    public void EveryWritableFieldMovesTheClockAndReachesTheNativeRow(string kind, string field)
    {
        var doc = new TileWorldDocument();
        var region = doc.GetOrCreateRegion(default);
        var item = new TileObject { Id = 134L << 32, X = 2, Z = 3, Plane = 4, Rotation = 1, ArchetypeId = "tree", Tags = ["large"] };
        var marker = new TileMarker { X = 5, Z = 6, Plane = 7, Name = "spawn", Tags = ["entry"] };
        region.Objects.Add(item);
        region.Markers.Add(marker);
        var writer = new TileRowWriter();

        var initial = doc.Collect(null, null, writer);
        var baseline = new TileVersion(initial.At);
        bool isObject = kind == nameof(TileObject);
        object live = isObject ? item : marker;
        PropertyInfo property = live.GetType().GetProperty(field)!;
        object next = property.GetValue(live) switch
        {
            long value => value + (1L << 40),
            int value => value + 43,
            string value => value + " revised",
            TileList<string> => TileList<string>.Of(["half\uD800", null!, ""]),
            _ => throw new InvalidOperationException($"No second value for {kind}.{field}."),
        };
        property.SetValue(live, next);

        Assert.True(region.ChangedAt > baseline.At);
        var after = Assert.Single(doc.Collect(baseline, baseline, writer).Loaded);
        var before = Assert.Single(initial.Loaded);
        TileNativeBlock oldBlock = (isObject ? before.Objects : before.Markers)!;
        TileNativeBlock newBlock = (isObject ? after.Objects : after.Markers)!;
        Assert.False(TilePackedRowReader.Bytes(oldBlock).AsSpan().SequenceEqual(TilePackedRowReader.Bytes(newBlock)));

        object decoded = isObject ? TilePackedRowReader.Object(newBlock, 0) : TilePackedRowReader.Marker(newBlock, 0);
        PropertyInfo[] all = Settable(live.GetType());
        Assert.Contains(property, all);
        foreach (PropertyInfo member in all)
        {
            object? expected = member.GetValue(live);
            object? actual = member.GetValue(decoded);
            if (expected is TileList<string> tags) Assert.Equal(tags.ToArray(), Assert.IsType<TileList<string>>(actual).ToArray());
            else Assert.Equal(expected, actual);
        }
    }

    private static PropertyInfo[] Settable(Type type) =>
        [.. type.GetProperties(BindingFlags.Instance | BindingFlags.Public).Where(property => property.SetMethod?.IsPublic == true)];
}
