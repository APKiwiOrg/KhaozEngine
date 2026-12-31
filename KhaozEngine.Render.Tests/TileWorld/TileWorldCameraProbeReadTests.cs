using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Render3D;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>One call of the camera probe reads the world once, whatever the functions of the game do meanwhile.</summary>
public class TileWorldCameraProbeReadTests
{
    const float Radius = 0.25f;
    const float Length = 10f;
    // The wall at tile 14 seen from the middle of tile 10, with a post of one metre and the radius of the boom.
    const float WallReach = 4f - 0.5f - Radius;
    static readonly Vector3 Pivot = new(10.5f, 1f, -10.5f);

    static bool Post(TileObjectArchetype archetype, out Vector3 min, out Vector3 max)
    {
        (min, max) = (new Vector3(-0.5f, 0f, -0.5f), new Vector3(0.5f, 2f, 0.5f));
        return true;
    }

    static TileWorldView View(TileWorldDocument doc, RecordingTileWorldScene scene, TileWorldViewOptions? options = null)
    {
        var view = new TileWorldView(scene, doc, TileRenderTestData.Catalogs,
            new GreyboxMeshResolver(doc.TileSize, doc.PlaneHeight), options);
        view.LoadRegion(TileRenderTestData.Region);
        return view;
    }

    static void RemoveAll(TileWorldDocument doc)
    {
        foreach (TileObject item in doc.AllObjects().ToArray()) doc.RemoveObject(item.Id);
    }

    [Fact]
    public void A_scene_that_edits_when_it_is_asked_again_cannot_split_one_call()
    {
        TileWorldDocument doc = TileRenderTestData.HouseWorld();
        RemoveAll(doc);
        doc.AddObject("wall", 24, 10, 0, 0);
        var scene = new RecordingTileWorldScene();
        using TileWorldView view = View(doc, scene);
        var probe = new TileWorldCameraProbe(view, Post, _ => true);
        int asked = 0;
        scene.CutFrameAsked = () =>
        {
            if (++asked == 2) RemoveAll(doc);
        };
        // The pivot touches the ground, so the call needs a second look at the ground before the objects.
        float Reach() => probe.Reach(new Vector3(20.5f, 0f, -10.5f), Vector3.Normalize(new Vector3(1f, 0.1f, 0f)), Length, Radius);

        Assert.InRange(Reach(), WallReach, WallReach + 0.1f);
        Assert.Equal(Length, Reach());
    }

    [Fact]
    public void The_warning_about_a_large_interior_waits_until_the_call_is_over()
    {
        var doc = new TileWorldDocument();
        int length = TileWorldView.MaxInteriorTiles + 1;
        for (int rx = 0; rx <= length / TileRegion.Size; rx++) doc.GetOrCreateRegion(new RegionCoord(rx, 0));
        for (int x = 0; x < length; x++) doc.SetSettings(x, 10, 0, TileSettings.Indoors);
        doc.AddObject("wall", 14, 10, 0, 0);
        doc.AddObject("roof_flat", 12, 10, 1, 0);
        doc.AddObject("roof_flat", 13, 10, 1, 0);
        int warned = 0;
        using TileWorldView view = View(doc, new RecordingTileWorldScene(), new TileWorldViewOptions
        {
            Log = _ =>
            {
                warned++;
                RemoveAll(doc);
            },
        });
        view.Observer = new TileCoord(0, 10, 0);
        var probe = new TileWorldCameraProbe(view, Post, _ => true);

        Assert.Equal(WallReach, probe.Reach(Pivot, Vector3.UnitX, Length, Radius), 1e-4f);
        Assert.Equal(0, warned);
        // Outdoors before anybody asks about the interior.
        view.Observer = new TileCoord(0, 9, 0);
        Assert.False(view.InteriorTruncated);
        Assert.Equal(1, warned);
        Assert.Equal(Length, probe.Reach(Pivot, Vector3.UnitX, Length, Radius));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_call_from_inside_a_call_leaves_the_outer_one_alone(bool inBounds)
    {
        var doc = new TileWorldDocument();
        doc.GetOrCreateRegion(TileRenderTestData.Region);
        doc.AddObject("tree", 12, 10, 0, 0);
        doc.AddObject("wall", 14, 10, 0, 0);
        using TileWorldView view = View(doc, new RecordingTileWorldScene());
        TileWorldCameraProbe? probe = null;
        bool inside = false;
        void AskAgain()
        {
            if (inside) return;
            inside = true;
            Assert.Equal(1.5f - 1f, probe!.Reach(Pivot, Vector3.UnitX, Length, 1f), 1e-4f);
            inside = false;
        }
        bool Box(TileObjectArchetype archetype, out Vector3 min, out Vector3 max)
        {
            if (inBounds) AskAgain();
            return Post(archetype, out min, out max);
        }
        probe = new TileWorldCameraProbe(view, Box, archetype =>
        {
            bool nested = inside;
            if (!inBounds) AskAgain();
            return nested || archetype.Id == "wall";
        });

        Assert.Equal(WallReach, probe.Reach(Pivot, Vector3.UnitX, Length, Radius), 1e-4f);
        Assert.Equal(WallReach, probe.Reach(Pivot, Vector3.UnitX, Length, Radius), 1e-4f);
    }
}
