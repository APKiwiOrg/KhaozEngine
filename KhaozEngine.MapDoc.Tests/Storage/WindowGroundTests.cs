using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using Xunit;
using static KhaozEngine.Tests.MapDoc.Storage.WindowGroundFixtures;

namespace KhaozEngine.Tests.MapDoc.Storage;

/// <summary>A window brings the ground that it meets. A patch read for a record, for heights or for a bound brings only what the window needs.</summary>
public sealed class WindowGroundTests
{
    [Theory]
    [InlineData(12, false)]
    [InlineData(100, false)]
    [InlineData(1000, false)]
    [InlineData(12, true)]
    [InlineData(100, true)]
    [InlineData(1000, true)]
    public void ARowOfGround_IsReadNoFurtherThanTheNeighbour(int patches, bool placed)
    {
        MapScopedSurfaces view = Acquire(Row(patches), placed);
        Assert.Equal(MapAcquireStatus.Complete, view.Status);
        Assert.Equal([Near, Next], view.Witness.Present.Select(p => p.Key));
        Assert.Equal(["cells-0", "cells-1", "outside"], Ids(view));
        Assert.Equal(1, view.RecordReads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APatchReadForARecord_KeepsItsOtherRecordsToItself(bool placed)
    {
        MapScopedSurfaces view = Acquire(Named(Row(2), Space("beside")), placed);
        Assert.Equal([Near, Next, Far], view.Witness.Present.Select(p => p.Key));
        Assert.Contains("named", Ids(view));
        Assert.DoesNotContain("beside", Ids(view));
        Assert.False(view.TryRecord(new("beside", Far), out _, out MapPatchStatus status));
        Assert.Equal(MapPatchStatus.Unloaded, status);
        Assert.Equal((MapPatchStatus.Present, true), (view.Patch(Far).Status, view.Patch(Far).Patch!.Records.Any(r => r.Id == "beside")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARoomOverTheWindowOrNamedInIt_ComesWithItsRing(bool placed)
    {
        IReadOnlyList<string> ids = Ids(Acquire(All(), placed));
        Assert.All(["here", "here-ring", "called", "called-ring"], id => Assert.Contains(id, ids));
        Assert.All(["there", "there-ring"], id => Assert.DoesNotContain(id, ids));
    }

    /// <summary>A chain that only a name has brought does not bring the wall that hangs on it, or a row of walls would bring itself.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStripAndALink_ComeWhereTheirOwnShapeTouchesTheGround(bool placed)
    {
        IReadOnlyList<string> ids = Ids(Acquire(All(), placed));
        Assert.All(["wall", "stairs", "gate-stairs", "eave"], id => Assert.Contains(id, ids));
        Assert.All(["hung", "hung-low", "far-wall", "far-stairs", "far-low", "far-high", "far-hole"], id => Assert.DoesNotContain(id, ids));
    }

    /// <summary>A patch that is read tells its walls by the box around their lines, which holds more and never less. The format does not say where stairs run that name no wall. So
    /// only the list of a building has them between their gates, by the box around all of them.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWallOrStairsThatCrossTheWindow_ComeThoughBothEndsLieOutside(bool placed)
    {
        MapScopedSurfaces view = Acquire(Leaning(), placed);
        Assert.Equal(MapAcquireStatus.Complete, view.Status);
        Assert.All(["across", "over-the-corner", "past-the-corner", "slope", "stairs-along-a-wall", "west-gate", "east-gate"], id => Assert.Contains(id, Ids(view)));
        Assert.Equal(placed, Ids(view).Contains("stairs-without-a-wall"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnAlias_BringsTheSpaceThatItNames(bool placed) => Assert.Contains("first-twin", Ids(Acquire(All(), placed)));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AChainAndAnOpening_BringTheGroundOfTheirHeights(bool placed)
    {
        MapScopedSurfaces view = Acquire(All(), placed);
        Assert.Equal(MapAcquireStatus.Complete, view.Status);
        Assert.Equal([Near, Next, Far, Roof, Upper], view.Witness.Present.Select(p => p.Key));
        Assert.All(["of-roof", "of-upper"], id => Assert.DoesNotContain(id, Ids(view)));
    }

    /// <summary>A wall that lacks a line stands where the other one lies, and stairs along it do too. A window there says what is missing, and no other window does. Neither the index of
    /// a map nor the list of a building has such a wall. Only the index still finds stairs by the gate that is left.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWallThatLacksALine_IsRefusedOverTheOtherLineAlone(bool placed)
    {
        MapScopedSurfaces near = Acquire(Torn(), placed), far = Acquire(Torn(), placed, ScopeFixtures.Around(WorldFrame.Origin, 1281, 0.5f, 0.25f));
        Assert.DoesNotContain("stairs-without-a-wall", Ids(near));
        foreach (var (over, gate) in new[] { (near, !placed), (far, true) })
        {
            Assert.Equal(MapAcquireStatus.Incomplete, over.Status);
            Assert.All(["across", "across-low", "stairs-along-a-wall"], id => Assert.Contains(id, Ids(over)));
            Assert.Equal(gate, Ids(over).Contains("gate-stairs"));
            Assert.Equal(gate ? ["across-high", "gate-hole", "west-gate"] : ["across-high", "west-gate"],
                over.Witness.Unavailable.Where(u => u.Status == MapPatchStatus.Missing).Select(u => u.What).Order());
        }
        MapScopedSurfaces beside = Acquire(Torn("far-high", "far-hole"), placed);
        Assert.Equal(MapAcquireStatus.Complete, beside.Status);
        Assert.All(["far-wall", "far-stairs"], id => Assert.DoesNotContain(id, Ids(beside)));
    }

    /// <summary>The window is over it, so it gives all its records also when its heights came first, and their bounds are read.</summary>
    [Fact]
    public void AFilteredPatchUnderTheWindow_ComesWholeWithARecordThatNamesIt()
    {
        var scope = new MapSurfaceScope(WorldFrame.Origin, new(2560.25f, 0.25f), new(2562.75f, 0.75f), null, null, [MapSurfaceRole.SupportFloor], null, new());
        MapScopedSurfaces view = MapScopedSurfaces.Acquire(MapDocumentSurfaceSource.Capture(Document()), scope, []);
        Assert.Equal(["attic", "attic-ring", "far-edge", "of-vault", "over-edge", "parent", "sibling", "under-vault"], Ids(view));
        Assert.Equal([new("ground", 40, 0), new("roof", 40, 0), new("roof", 45, 0), new MapPatchKey("vault", 40, 0)], view.Witness.Present.Select(p => p.Key));
    }

    /// <summary>A view of some surfaces does not know the others, so an empty slot of them proves nothing.</summary>
    [Theory]
    [InlineData("ground", true)]
    [InlineData("other", false)]
    public void AViewOfSomeSurfaces_KnowsOnlyTheirSlots(string searched, bool known)
    {
        var scope = Scope with { DiscoverySurfaces = new HashSet<string> { searched } };
        MapScopedSurfaces view = MapScopedSurfaces.Acquire(Placed(Row(2)), scope, []);
        Assert.Equal(known, view.HasNoPatchInWindow(new("ground", 0, 3), MapSurfaceRole.SupportFloor));
    }

    static readonly MapSurfaceScope Scope = ScopeFixtures.Around(WorldFrame.Origin, 1, 0.5f, 0.25f);
    static MapEffectiveSurfaceSource Placed(MapSurfaceSet set) => new(new MapEffectiveContext(set, new Dictionary<string, MapEffectiveTransform>(), new string('a', 64)));
    static MapScopedSurfaces Acquire(MapSurfaceSet set, bool placed, MapSurfaceScope? scope = null) => MapScopedSurfaces.Acquire(placed ? Placed(set)
        : MapDocumentSurfaceSource.Capture(new MapDocument { Id = "ground", Surfaces = set }), scope ?? Scope, []);
    static IReadOnlyList<string> Ids(MapScopedSurfaces view) => [.. view.Witness.Records.Select(r => r.Id).Order(StringComparer.Ordinal)];
}
