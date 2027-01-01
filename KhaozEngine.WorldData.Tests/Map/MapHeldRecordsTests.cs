using System;
using System.Collections.Generic;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>A scene keeps the names of the records that count in a patch which no window has met. They are paid as long as somebody keeps them.</summary>
public sealed class MapHeldRecordsTests
{
    static readonly MapPatchKey Far = new(MapScenesBorders.Floor, 20, 0);

    [Fact]
    public void TheNames_ArePaidUntilAWindowMeetsThePatch()
    {
        var (_, beside, over) = Views();
        var admission = new MapSceneAdmission(new());
        using var entered = admission.Enter();
        using var preparation = admission.BeginPreparation();
        var held = new MapHeldRecords();
        held.Add(beside, Far, false, preparation.WorkspaceOwner);
        Assert.True(held.Holds(Far, "world"));
        Assert.False(held.Holds(Far, MapScenesBorders.Wall));
        Assert.True(held.Bytes > 0);
        Assert.Equal(held.Bytes, preparation.Bytes);
        long listed = held.Bytes;
        held.Add(over, Far, true, preparation.WorkspaceOwner);
        Assert.True(held.Holds(Far, MapScenesBorders.Wall));
        Assert.True(held.Bytes < listed);
        Assert.Equal(held.Bytes, preparation.Bytes);
    }

    [Fact]
    public void ANameWithoutRoom_IsNotTaken()
    {
        var (_, beside, _) = Views();
        var admission = new MapSceneAdmission(new(MaxPreparedBytes: 1));
        using var entered = admission.Enter();
        using var preparation = admission.BeginPreparation();
        var held = new MapHeldRecords();
        Assert.Throws<MapSceneCapacityException>(() => held.Add(beside, Far, false, preparation.WorkspaceOwner));
        Assert.True(held.AllOf(Far));
    }

    [Fact]
    public void AContext_PaysForTheNamesThatItKeeps()
    {
        var (document, beside, _) = Views();
        var admission = new MapSceneAdmission(new());
        using var entered = admission.Enter();
        using var preparation = admission.BeginPreparation();
        var held = new MapHeldRecords();
        held.Add(beside, Far, false, preparation.WorkspaceOwner);
        MapEffectiveContext Context(MapHeldRecords? names) => new(document.Surfaces, new Dictionary<string, MapEffectiveTransform>(), new string('a', 64), held: names);
        Assert.Equal(held.Bytes, Context(held).InventoryBytes - Context(null).InventoryBytes);
    }

    static (MapDocument Document, MapScopedSurfaces Beside, MapScopedSurfaces Over) Views()
    {
        var (_, document, _, window) = MapScenesBorders.Build(BorderCase.WallFarBefore);
        var source = MapDocumentSurfaceSource.Capture(document);
        var scope = window.Surfaces;
        return (document, MapScopedSurfaces.Acquire(source, scope, []),
            MapScopedSurfaces.Acquire(source, scope with { LocalMax = scope.LocalMax + new System.Numerics.Vector2(2, 0) }, []));
    }
}
