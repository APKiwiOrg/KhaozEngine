using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapEffectiveWindowRecordTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CountsAllServedPatchesInTheSameWindow(bool throughReference)
    {
        var set = MapOccupiedPartitionRefusalTests.Scene(0);
        var first = set.Patches.Values.Single();
        var second = AddPatch(set, throughReference);
        MapRecordRef? parent = throughReference ? new("other-0", second.Key) : null;
        for (int i = first.Records.Count; i < 768; i++)
            first.Records.Add(Space($"home-{i}", parent));
        for (int i = 0; i < 768; i++)
            second.Records.Add(Space($"other-{i}"));

        var accepted = MapScopedSurfaces.Acquire(Source(set), Scope(new()), []);
        Assert.Equal(MapAcquireStatus.Complete, accepted.Status);
        Assert.Contains(accepted.Witness.Present, row => row.Key == second.Key);
        // The limit counts every record that is read. The window holds one of the patch that a record alone brings.
        Assert.Equal(throughReference ? 769 : 1536, accepted.Witness.Records.Count);
        Assert.Equal(throughReference ? 1 : 0, accepted.RecordReads);

        second.Records.Add(Space("one-over"));
        var refused = MapScopedSurfaces.Acquire(Source(set), Scope(new()), []);
        Assert.Equal(MapAcquireStatus.CapacityExceeded, refused.Status);
        Assert.Equal(new MapSceneCapacity("MaxWindowRecords", 1537, 1536), refused.Capacity);
    }

    [Fact]
    public void MetadataDiscoveryRefusalOmitsWindowRecordCapacity()
    {
        var set = MapOccupiedPartitionRefusalTests.Scene(0);
        AddPatch(set, away: false);
        var result = Source(set).FindPatches(Scope(new(MaxPageReads: 0)));
        Assert.Equal(MapFindStatus.CapacityExceeded, result.Status);
        Assert.Empty(result.Patches);
        Assert.Null(result.Capacity);
    }

    static MapSurfacePatch AddPatch(MapSurfaceSet set, bool away)
    {
        var surface = set.Refs.Single();
        if (!away)
        {
            surface = surface with { Id = "other-floor" };
            set.Refs.Add(surface);
        }
        var patch = MixedResolutionFixtures.Patch(new(surface.Id, away ? 3 : 0, 0), 1, 1, (_, _) => 0);
        set.Patches.Add(patch.Key, patch);
        return patch;
    }

    static MapSpaceDoc Space(string id, MapRecordRef? parent = null) =>
        new(id, MapSpaceKind.Cave, parent, null, [], [], [], []);

    static MapEffectiveSurfaceSource Source(MapSurfaceSet set) =>
        new(new MapEffectiveContext(set, new Dictionary<string, MapEffectiveTransform>(), new string('a', 64)));

    static MapSurfaceScope Scope(MapQueryLimits limits) =>
        new(WorldFrame.Origin, new(-.75f, -.75f), new(.75f, .75f), null, null, [MapSurfaceRole.SupportFloor], null, limits);
}
