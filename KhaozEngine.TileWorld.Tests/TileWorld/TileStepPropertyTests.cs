using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed class TileStepPropertyTests
{
    private readonly record struct Replacement(Type Owner, string Name, Func<Fixture, object?> Value);

    private static readonly Replacement[] Replacements =
    [
        new(typeof(TileWorldDocument), nameof(TileWorldDocument.Id), static _ => "replaced"),
        new(typeof(TileWorldDocument), nameof(TileWorldDocument.DisplayName), static _ => "changed"),
        new(typeof(TileWorldDocument), nameof(TileWorldDocument.TileSize), static _ => 2f),
        new(typeof(TileWorldDocument), nameof(TileWorldDocument.PlaneCount), static _ => 3),
        new(typeof(TileWorldDocument), nameof(TileWorldDocument.PlaneHeight), static _ => 4f),
        new(typeof(TileWorldDocument), nameof(TileWorldDocument.NextObjectId), static f => f.World.NextObjectId + 10),
        new(typeof(TileRegion), nameof(TileRegion.Dirty), static f => !f.Region.Dirty),
        new(typeof(TilePlaneData), nameof(TilePlaneData.Heights), static _ => null),
        new(typeof(TilePlaneData), nameof(TilePlaneData.Underlay), static _ => null),
        new(typeof(TilePlaneData), nameof(TilePlaneData.Overlay), static _ => null),
        new(typeof(TilePlaneData), nameof(TilePlaneData.OverlayShape), static _ => null),
        new(typeof(TilePlaneData), nameof(TilePlaneData.OverlayRotation), static _ => null),
        new(typeof(TilePlaneData), nameof(TilePlaneData.Settings), static _ => null),
        new(typeof(TileObject), nameof(TileObject.Id), static _ => 20L),
        new(typeof(TileObject), nameof(TileObject.ArchetypeId), static _ => "bush"),
        new(typeof(TileObject), nameof(TileObject.X), static _ => 2),
        new(typeof(TileObject), nameof(TileObject.Z), static _ => 2),
        new(typeof(TileObject), nameof(TileObject.Plane), static _ => 1),
        new(typeof(TileObject), nameof(TileObject.Rotation), static _ => 1),
        new(typeof(TileObject), nameof(TileObject.Tags), static _ => null),
        new(typeof(TileMarker), nameof(TileMarker.Name), static _ => "replaced"),
        new(typeof(TileMarker), nameof(TileMarker.X), static _ => 3),
        new(typeof(TileMarker), nameof(TileMarker.Z), static _ => 3),
        new(typeof(TileMarker), nameof(TileMarker.Plane), static _ => 1),
        new(typeof(TileMarker), nameof(TileMarker.Tags), static _ => null),
    ];

    public static IEnumerable<object[]> Cases => Replacements.Select(row => new object[] { row.Owner, row.Name });
    public static IEnumerable<object[]> ReplayCases =>
        Replacements.Where(row => row.Name is not nameof(TileWorldDocument.NextObjectId) and not nameof(TileRegion.Dirty))
            .Select(row => new object[] { row.Owner, row.Name });

    [Fact]
    public void EveryPublicSetterHasACase()
    {
        Type[] types = [typeof(TileWorldDocument), typeof(TileRegion), typeof(TilePlaneData), typeof(TileObject), typeof(TileMarker)];
        var expected = types.SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(property => property.SetMethod?.IsPublic == true)
            .Select(property => (type.Name, property.Name))).Order();
        Assert.Equal(expected, Replacements.Select(row => (row.Owner.Name, row.Name)).Order());
    }

    [NativeTheory]
    [MemberData(nameof(Cases))]
    public void RollbackRestoresPublicPropertiesExceptTheAllocator(Type type, string property)
    {
        var row = Replacements.Single(row => row.Owner == type && row.Name == property);
        var fixture = new Fixture();
        object owner = fixture.Owner(type);
        var accessor = type.GetProperty(property)!;
        object? before = accessor.GetValue(owner);
        object? after = row.Value(fixture);
        using (TileWorldStep.Begin(fixture.World))
        {
            accessor.SetValue(owner, after);
            Assert.NotEqual(before, accessor.GetValue(owner));
        }
        if (type == typeof(TileWorldDocument) && property == nameof(TileWorldDocument.NextObjectId))
            Assert.Equal(after, accessor.GetValue(owner));
        else Assert.Equal(before, accessor.GetValue(owner));
    }

    [NativeTheory]
    [MemberData(nameof(ReplayCases))]
    public void ReplayRestoresPublicValuesAndDetectsAnInterveningWrite(Type type, string property)
    {
        var row = Replacements.Single(row => row.Owner == type && row.Name == property);
        var fixture = new Fixture();
        if (type == typeof(TileWorldDocument) && property == nameof(TileWorldDocument.PlaneCount))
            fixture.World.DeleteRegion(default);
        var accessor = type.GetProperty(property)!;
        object? Before() => accessor.GetValue(fixture.Owner(type));
        void Set(object? value) => accessor.SetValue(fixture.Owner(type), value);
        object? before = Before();
        object? originalValues = FileValue(before);
        object? after = row.Value(fixture);
        var change = TileWorldChangeTests.Record(fixture.World, () => Set(after));
        object? changedValues = FileValue(Before());
        Assert.True(change.HasChanges);

        Set(before);
        var refusal = Assert.Throws<TileWorldException>(() => change.Undo(fixture.World));
        Assert.Equal(TileWorldRefusal.EditConflict, refusal.Reason);
        Assert.Equal(originalValues, FileValue(Before()));
        Set(after);
        change.Undo(fixture.World);
        Assert.Equal(originalValues, FileValue(Before()));
        change.Redo(fixture.World);
        Assert.Equal(changedValues, FileValue(Before()));
    }

    private static object? FileValue(object? value) => value switch
    {
        TileLayer<short> layer => Nonzero(layer.ToArray()),
        TileLayer<ushort> layer => Nonzero(layer.ToArray()),
        TileLayer<byte> layer => Nonzero(layer.ToArray()),
        TileList<string> list => list.Count == 0 ? null : list.ToArray(),
        _ => value,
    };

    private static T[]? Nonzero<T>(T[] values) where T : unmanaged, IEquatable<T> =>
        values.AsSpan().ContainsAnyExcept(default(T)) ? values : null;

    private sealed class Fixture
    {
        internal readonly TileWorldDocument World = TileWorldTestData.FlatWorld(planeCount: 2);
        internal readonly TileRegion Region;

        internal Fixture()
        {
            Region = World.GetRegion(default)!;
            World.SetCornerHeightCm(1, 1, 0, 7);
            World.SetOverlay(1, 1, 0, 2);
            World.SetOverlayShape(1, 1, 0, TileOverlayShape.DiagonalHalf);
            World.SetOverlayRotation(1, 1, 0, 2);
            World.SetSettings(1, 1, 0, TileSettings.Indoors);
            World.AddObject("tree", 1, 1, 0, 0, ["old"]);
            World.SetMarker("gate", 1, 1, 0, ["old"]);
        }

        internal object Owner(Type type)
        {
            if (type == typeof(TileWorldDocument)) return World;
            if (type == typeof(TileRegion)) return Region;
            if (type == typeof(TilePlaneData)) return Region.Plane(0);
            if (type == typeof(TileObject)) return Assert.Single(Region.Objects);
            if (type == typeof(TileMarker)) return Assert.Single(Region.Markers);
            throw new ArgumentOutOfRangeException(nameof(type));
        }
    }
}
