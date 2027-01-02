using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapEditor;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

/// <summary>Full ground fits the limits of an editing session and not the defaults of a game.</summary>
public sealed class NativeSessionLimitsTests
{
    const int First = 8;

    /// <summary>The focus is the middle of the map. That is a corner of four patches when their number is even, and the middle of a patch otherwise.</summary>
    [Theory]
    [InlineData(6, 4)]
    [InlineData(3, 9)]
    public void FullGround_OpensInTheEditorAndNotWithTheLimitsOfAGame(int patches, int drawn)
    {
        using (var editor = new NativeOpenEditor(document => Fill(document, patches)))
        {
            editor.Show(Middle(patches));
            Assert.Null(editor.Scene.SceneViewport.NativeRefusal);
            Assert.Empty(editor.Scene.NoticeLines());
            var view = Assert.Single(editor.Scene.SceneViewport.NativeScenesForTests).SurfaceView;
            Assert.Equal(drawn, view.Witness.Present.Count(p => p.Key.SurfaceId == "ground" && view.Meets(p.Key)));
        }
        AssertRefused(patches, new() { Query = new(), Render = new(), MaxPreparedFaces = new MapSceneLimits().MaxPreparedFaces }, nameof(MapRenderBudgets.MaxPlanBytes));
    }

    /// <summary>One limit at a time is too low for full ground and high enough for the empty place where the editor opens.</summary>
    [Theory]
    [InlineData(6, nameof(MapQueryLimits.MaxPageReads))]
    [InlineData(1, nameof(MapSceneLimits.MaxPreparedFaces))]
    [InlineData(1, nameof(MapRenderBudgets.MaxPlanBytes))]
    [InlineData(1, nameof(MapRenderBudgets.MaxResidentCpuBytes))]
    public void EachLimitOfTheSession_StopsTheView(int patches, string limit)
    {
        var session = new MapEditSessionLimits();
        AssertRefused(patches, limit switch
        {
            nameof(MapQueryLimits.MaxPageReads) => session with { Query = new(MaxPageReads: 16) },
            nameof(MapSceneLimits.MaxPreparedFaces) => session with { MaxPreparedFaces = 1000 },
            nameof(MapRenderBudgets.MaxPlanBytes) => session with { Render = session.Render with { MaxPlanBytes = 8 << 20 } },
            _ => session with { Render = session.Render with { MaxResidentCpuBytes = 8 << 20 } },
        }, limit);
    }

    static Vector3 Middle(int patches) => new((First + patches / 2f) * 64, 0, patches / 2f * 64);

    static void AssertRefused(int patches, MapEditSessionLimits limits, string limit)
    {
        using var editor = new NativeOpenEditor(document => Fill(document, patches), limits);
        editor.Show(Vector3.Zero);
        Assert.Empty(editor.Scene.NoticeLines());
        var place = Middle(patches);
        editor.Show(place);
        var capacity = editor.Scene.SceneViewport.NativeRefusal!.Capacity!;
        Assert.Equal(limit, capacity.LimitName);
        string[] notice = [MapEditorStrings.Resolve(MapEditorStrings.ViewRefusedLimit, place.X, place.Z, limit, capacity.Requested, capacity.Allowance)];
        Assert.Equal(notice, editor.Scene.NoticeLines());
        // Back at the accepted view the notice still names the place that was refused.
        editor.Scene.SceneViewport.Update(Vector3.Zero, 0);
        Assert.Equal(notice, editor.Scene.NoticeLines());
    }

    /// <summary>Square ground of square patches, each with so many cells on a side.</summary>
    internal static void Fill(MapDocument document, int patches, int side = 64)
    {
        document.Bounds = document.PlayableBounds = new() { MinX = -128, MinZ = -128, MaxX = (First + patches + 1) * 64, MaxZ = (patches + 2) * 64 };
        var surface = new MapSurfaceRef("ground", MapLatticeFrame.ImportedMetreCentimetre with { RowDirection = MapRowDirection.PositiveZ }, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, "");
        var home = new MapPatchKey("ground", First, 0);
        int[] all = Enumerable.Range(0, side * side).Select(c => c / side * 64 + c % side).ToArray();
        foreach (int i in Enumerable.Range(0, patches * patches))
        {
            var key = new MapPatchKey("ground", First + i % patches, i / patches);
            var patch = new MapSurfacePatch
            {
                Key = key, Width = side, Depth = side, Heights = new int[(side + 1) * (side + 1)],
                Cells = Enumerable.Repeat(new MapSurfaceCell(10, 0, MapOverlayCut.Full, 0, MapCellFlags.None, MapCellTopology.ForceSwNe), side * side).ToArray(),
                Presence = Enumerable.Repeat(ulong.MaxValue, side * side / 64).ToArray(),
            };
            patch.Records.Add(new MapSpaceFootprint($"ground-{i}", new("outdoors", home), key, all, new(MapBoundKind.SupportFloor, "ground", null), new(MapBoundKind.OpenTop, null, null)));
            document.Surfaces.Patches.Add(key, patch);
        }
        document.Surfaces.Patches[home].Records.Add(new MapSpaceDoc("outdoors", MapSpaceKind.Exterior, null, null, [], [], [], []));
        document.Surfaces.Refs.Add(surface with { SemanticSha256 = MapSurfaceSemantics.SurfaceDigest(surface,
            document.Surfaces.Patches.Where(p => p.Key.SurfaceId == "ground").Select(p => KeyValuePair.Create(p.Key, MapSurfaceSemantics.PatchDigest(p.Value)))) });
    }
}
