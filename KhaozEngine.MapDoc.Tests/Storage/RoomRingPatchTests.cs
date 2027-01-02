using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc.Markers;
using Xunit;
using static KhaozEngine.Tests.MapDoc.Storage.WindowGroundFixtures;

namespace KhaozEngine.Tests.MapDoc.Storage;

/// <summary>A room and its ring are stored in one patch. Each patch answers for itself, so nobody reads a second one to find out.</summary>
public sealed class RoomRingPatchTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWindow_RefusesOnlyWhereItReadsOneOfThePair(bool placed)
    {
        MapSurfaceSet set = Parted();
        Assert.Equal(MapAcquireStatus.Complete, Acquire(set, placed, over: 0).Status);
        Assert.Equal([(OfRoom, "hall", null, null)], Parts(() => Acquire(set, placed, over: 4)));
        Assert.Equal([(OfRing, "hall", "hall-ring", OfRoom)], Parts(() => Acquire(set, placed, over: 8)));
        MapTopologyRecord ring = set.Patches[OfRing].Records.Single(r => r.Id == "hall-ring");
        set.Patches[OfRing].Records.Remove(ring);
        set.Patches[OfRoom].Records.Add(ring);
        Assert.Equal(MapAcquireStatus.Complete, Acquire(set, placed, over: 4).Status);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void ARefusedWindow_AsksForNoFurtherPatch(int over)
    {
        var source = new CountingSurfaceSource(MapDocumentSurfaceSource.Capture(new MapDocument { Id = "ground", Surfaces = Parted() }));
        Assert.Throws<MapDocumentException>(() => MapScopedSurfaces.Acquire(source, At(over), []));
        Assert.Equal(0, source.ReadPatchCalls);
    }

    [Fact]
    public void TheWholeMap_IsRefusedAsItsWindowsAre()
    {
        MapSurfaceSet set = Parted();
        (MapPatchKey, string?, string?, MapPatchKey?)[] both = [(OfRoom, "hall", null, null), (OfRing, "hall", "hall-ring", OfRoom)];
        Assert.Equal(both, MapTopologyReferenceValidator.ValidateFindings(set.Refs, set.Patches.Values).Select(Part));
        Assert.Equal(both, Parts(() => MapDocumentFile.SaveText(Document(set))));
        Assert.Equal(both[..1], Parts(() => MapScopedSurfaces.CompleteView(set)));
    }

    /// <summary>An alias has no ring of its own, and a ring may lie over the ground of another patch than the one that stores it.</summary>
    [Fact]
    public void AnAliasAndARingOverOtherGround_AreNotRefused()
    {
        MapSurfaceSet set = Row(2);
        Named(set, [.. Room("here", 0), (MapSpaceDoc)Room("twin", 0)[0] with { AliasOf = new("here", Far) }]);
        Assert.Empty(MapTopologyReferenceValidator.ValidateFindings(set.Refs, set.Patches.Values));
        Assert.Contains("here-ring", Acquire(set, false, over: 0).Witness.Records.Select(r => r.Id));
    }

    static readonly MapSurfaceScope West = ScopeFixtures.Around(WorldFrame.Origin, 1, 0.5f, 0.25f);
    static MapSurfaceScope At(int patch) => West with { LocalMin = West.LocalMin + new Vector2(64 * patch, 0), LocalMax = West.LocalMax + new Vector2(64 * patch, 0) };

    static MapScopedSurfaces Acquire(MapSurfaceSet set, bool placed, int over) => MapScopedSurfaces.Acquire(placed
        ? new MapEffectiveSurfaceSource(new MapEffectiveContext(set, new Dictionary<string, MapEffectiveTransform>(), new string('a', 64)))
        : MapDocumentSurfaceSource.Capture(new MapDocument { Id = "ground", Surfaces = set }), At(over), []);

    static IEnumerable<(MapPatchKey, string?, string?, MapPatchKey?)> Parts(Func<object> read)
    {
        var error = Assert.Throws<MapDocumentException>(read);
        return (error.Findings is { Count: > 0 } all ? all : [MapDocumentFinding.FromException(error)!]).Select(Part);
    }

    static (MapPatchKey, string?, string?, MapPatchKey?) Part(MapDocumentFinding finding)
    {
        Assert.Equal(MapDocumentRefusal.SpacePrismPatchMismatch, finding.Reason);
        return (finding.Patch!.Value, finding.SpaceId, finding.RecordId, finding.ExpectedPatch);
    }
}
