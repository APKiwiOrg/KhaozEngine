using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc;
using KhaozEngine.Tests.MapDoc.Scene;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapMembershipOpeningPreflightTests
{
    [Theory]
    [InlineData(4095, MapSceneStatus.CompleteForScope)]
    [InlineData(63, MapSceneStatus.Invalid)]
    [InlineData(4096, MapSceneStatus.Invalid)]
    public void FullPatchOpeningChecksEachCellOnce(int last, MapSceneStatus expected)
    {
        var surfaces = new MapSurfaceSet();
        var floor = MixedResolutionFixtures.Surface("floor", 1, MapSurfaceRole.SupportFloor);
        var patch = MixedResolutionFixtures.Patch(new(floor.Id, 0, 0), 64, 64, (_, _) => 0);
        Array.Clear(patch.Presence);
        var opening = new MapHorizontalOpening("opening", patch.Key, Enumerable.Range(0, 4096).ToArray());
        patch.Records.Add(opening);
        surfaces.Refs.Add(floor);
        surfaces.Patches.Add(patch.Key, patch);
        var view = MapOccupiedPartitionRefusalTests.View(surfaces);

        using var fixture = NativeSceneFixtures.Create("empty");
        var scope = new MapSceneScope(view.Scope, new(-10, -10, -10, 10, 10, 10), MapSceneChannels.All);
        var original = NativeSceneFixtures.Open(fixture, false).Acquire(scope).Scene!;
        var scene = new MapScopedScene(original.Source, original.Scope, original.Witness, original.Product, view, null);

        Assert.True(view.TryAcquiredPatch(patch.Key, out var acquired, out _));
        var cells = new CountedCells(opening.SlotCells.ToArray());
        cells.ReplaceLast(last);
        acquired!.Records[0] = opening with { SlotCells = cells };

        Assert.Equal(expected, MapMembershipPreflight.Check(scene, default));
        Assert.InRange(cells.Reads, 1, cells.Count);
    }

    sealed class CountedCells(int[] cells) : IReadOnlyList<int>
    {
        internal int Reads { get; private set; }
        internal void ReplaceLast(int last) => cells[^1] = last;
        public int Count => cells.Length;
        public int this[int index]
        {
            get
            {
                Reads++;
                return cells[index];
            }
        }
        public IEnumerator<int> GetEnumerator() => ((IEnumerable<int>)cells).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
