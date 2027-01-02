using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Surfaces;

public sealed class MapPatchMemoryTests
{
    static readonly Dictionary<string, Action<MapSurfacePatch>> Changes = new()
    {
        ["height"] = p => p.Heights[3]++,
        ["cell"] = p => p.Cells[1] = p.Cells[1] with { Rotation = 1 },
        ["presence"] = p => p.Presence[0] = 3,
        ["corner owner"] = p => p.CornerDependencies[0] = p.CornerDependencies[0] with { CornerX = 2 },
        ["edge subdivision"] = p => p.EdgeSubdivisions[0] = p.EdgeSubdivisions[0] with { Segments = 8 },
        ["record added"] = p => p.Records.Add(new MapHorizontalOpening("second", p.Key, [1])),
        ["record removed"] = p => p.Records.RemoveAt(0),
        ["wall strip"] = Record<MapWallStrip>(r => r with { MaterialId = 2 }),
        ["seam pair"] = Record<MapSurfaceSeam>(r => r with { Pairs = [r.Pairs[0], (r.Pairs[1].First, r.Pairs[0].Second)] }),
        ["chain vertex"] = Record<MapBoundaryChain>(r => r with { Vertices = [.. r.Vertices.Skip(1), r.Vertices[0]] }),
        ["portal interval"] = Record<MapCavePortal>(r => r with { Interval = [.. r.Interval.Reverse()] }),
        ["opening cell"] = Record<MapHorizontalOpening>(r => r with { SlotCells = [1] }),
        ["footprint cell"] = Record<MapSpaceFootprint>(r => r with { SlotCells = [0, 1] }),
        ["link opening"] = Record<MapVerticalLink>(r => r with { Openings = [new("other", r.Openings[0].Anchor)] }),
        ["link portal"] = Record<MapVerticalLink>(r => r with { Portals = [new("other", r.Portals[0].Anchor)] }),
        ["link owner"] = Record<MapVerticalLink>(r => r with { GeometryOwners = [new("other", r.GeometryOwners[0].Anchor)] }),
        ["space tag"] = Record<MapSpaceDoc>(r => r with { DomainTags = ["tag"] }),
        ["space wall"] = Record<MapSpaceDoc>(r => r with { Walls = [r.Walls[0] with { Side = MapSide.Back }] }),
        ["space portal"] = Record<MapSpaceDoc>(r => r with { Portals = [r.Portals[0] with { Side = MapSide.Back }] }),
        ["space link"] = Record<MapSpaceDoc>(r => r with { Links = [new("other", r.Links[0].Anchor)] }),
        ["room base from 0 to -0"] = Record<MapPrismDomain>(r => r with { LowerY = -0f }),
        ["room top"] = Record<MapPrismDomain>(r => r with { UpperY = 4 }),
        ["room frame"] = Record<MapPrismDomain>(r => r with { Footprint = r.Footprint with { Frame = r.Footprint.Frame with { RowDirection = MapRowDirection.NegativeZ } } }),
        ["room rectangle"] = Record<MapPrismDomain>(r => r with { Footprint = r.Footprint with { Rects = [new(0, 0, 2, 1)] } }),
        ["room ring"] = Record<MapPrismDomain>(r => r with { Footprint = r.Footprint with { Rings = [new([.. r.Footprint.Rings[0].Vertices.Skip(1), r.Footprint.Rings[0].Vertices[0]])] } }),
    };
    public static TheoryData<string> Names => [.. Changes.Keys];

    [Theory]
    [MemberData(nameof(Names))]
    public void AChangedPatch_IsComputedAgain(string change)
    {
        var memory = new MapPatchMemory();
        MapSurfacePatch patch = Patch();
        MapPatchPrint before = memory.Of(patch);
        Assert.Equal(Fresh(patch), before);
        Changes[change](patch);
        MapPatchPrint after = Fresh(patch);
        Assert.NotEqual(before, after);
        Assert.Equal(after, memory.Of(patch));
    }

    /// <summary>An edit asks for the patch before it and after it, and an undo asks for both again.</summary>
    [Fact]
    public void ACopyOfEitherSideOfAnEdit_IsNotEncodedAgain()
    {
        var memory = new MapPatchMemory();
        MapSurfacePatch before = Patch(), after = Patch();
        after.Heights[0]++;
        MapPatchPrint[] asked = [memory.Of(before), memory.Of(after)];
        var work = new MapPatchDigestWork();
        using (work.ObserveForTests())
            for (int i = 0; i < 2; i++)
                Assert.Equal(asked, new[] { memory.Of(before.Clone()), memory.Of(after.Clone()) });
        Assert.Equal(0, work.Encodings);
    }

    static MapPatchPrint Fresh(MapSurfacePatch patch) => new(MapSurfaceSemantics.PatchDigest(patch), MapSurfaceStorageLayout.Digest(MapSurfacePatchCodec.Encode(patch)));

    /// <summary>A long session does not collect the patches that it removed. What is in the map stays, even when no edit asks for it.</summary>
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public void ARemovedPatch_IsForgottenAfterTwoMoreEdits(bool inTheMap, int encodings)
    {
        var memory = new MapPatchMemory();
        MapSurfacePatch patch = Patch();
        memory.Of(patch);
        var map = new MapSurfaceSet();
        if (inTheMap) map.Patches.Add(patch.Key, patch);
        var work = new MapPatchDigestWork();
        using (work.ObserveForTests())
        {
            memory.EditStarts(map);
            memory.EditStarts(map);
            memory.Of(patch);
            Assert.Equal(0, work.Encodings);
            for (int i = 0; i < 3; i++) memory.EditStarts(map);
            memory.Of(patch);
            Assert.Equal(encodings, work.Encodings);
        }
    }

    [Theory]
    [InlineData("heights")]
    [InlineData("cells")]
    [InlineData("presence")]
    public void AnInvalidPatch_IsRefusedAsWithoutTheMemory(string broken)
    {
        var memory = new MapPatchMemory();
        MapSurfacePatch patch = Patch();
        memory.Of(patch);
        switch (broken)
        {
            case "heights": patch.Heights = null!; break;
            case "cells": patch.Cells = null!; break;
            default: patch.Presence = null!; break;
        }
        var expected = Assert.Throws<MapDocumentException>(() => MapSurfaceSemantics.PatchDigest(patch));
        var actual = Assert.Throws<MapDocumentException>(() => memory.Of(patch));
        Assert.Equal((expected.Reason, expected.FieldPath, expected.Patch, expected.RecordId), (actual.Reason, actual.FieldPath, actual.Patch, actual.RecordId));
    }

    /// <summary>A window that fits its budget today must fit it tomorrow, and the other way round.</summary>
    [Fact]
    public void AnIndexEntryUnderABudget_IsChargedForBothEncodings()
    {
        MapSurfacePatch patch = Patch();
        var expected = new MapSceneAdmission(new());
        using (expected.Enter())
        {
            MapSurfacePatchCodec.Encode(patch, out var held);
            using (held) MapSurfaceSemantics.PatchDigest(patch);
        }
        var actual = new MapSceneAdmission(new());
        using (actual.Enter()) MapSurfaceTiledStore.Entry(patch, [], [], new());
        Assert.Equal(expected.PeakBytes, actual.PeakBytes);
    }

    static Action<MapSurfacePatch> Record<T>(Func<T, T> change) where T : MapTopologyRecord => patch =>
    {
        int index = patch.Records.FindIndex(r => r is T);
        patch.Records[index] = change((T)patch.Records[index]);
    };

    static MapSurfacePatch Patch()
    {
        MapSurfacePatch patch = TopologyRecordFixtures.WithEveryRecordKind().Patches[0];
        var owner = new MapPatchKey("floor", 1, 0);
        patch.CornerDependencies.Add(new(1, 1, new(owner, MapLatticeAddress.Corner(64, 1))));
        patch.EdgeSubdivisions.Add(new(1, 0, MapCellEdge.East, 4));
        patch.Records.Add(new MapPrismDomain("room-cells", 1, new("a", patch.Key), new("b", patch.Key), "house", "ground-floor",
            new(new(new(1, 1), new(1, 100), MapRowDirection.PositiveZ, MapHeightDatum.WorldY0), [new(0, 0, 1, 1)],
                [new([MapLatticeAddress.Corner(0, 0), MapLatticeAddress.Corner(1, 0), MapLatticeAddress.Corner(1, 1)])]), 0, 3));
        return patch;
    }
}
