using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapEditor;
using KhaozEngine.Tests.MapDoc.Prefabs;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed class NativeEditEncodingTests
{
    /// <summary>The ground that an edit leaves alone is not encoded, so the size of the map does not count.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEdit_EncodesAsMuchOnALargeMapAsOnASmallOne(bool plants)
    {
        var small = Encodings(1, plants);
        Assert.Equal(small, Encodings(5, plants));
        if (!plants) Assert.Equal([0, 0, 0], [small["object"], small["undo"], small["redo"]]);
    }

    /// <summary>No view has asked for the ground before the first edit.</summary>
    [Theory]
    [InlineData("object")]
    [InlineData("prefab")]
    [InlineData("object in the tool")]
    public void AnEditWithoutAView_LeavesTheGroundAloneToo(string edit)
    {
        Assert.Equal(Encoded(1), Encoded(5));

        int Encoded(int patches)
        {
            PrefabFixture map = edit == "prefab" ? PrefabEditorFixtures.Create("roomless") : Plain();
            NativeSessionLimitsTests.Fill(map.Document, patches, side: 8);
            if (edit == "object in the tool")
            {
                var session = PrefabEditorFixtures.Session(map);
                try { return Encodings(() => session.ExecuteNativeCommand(Object("added"))); }
                finally { FoliageEditorFixtures.Delete(session); }
            }
            var document = new EditorDocument(map.Document);
            document.BindNativeAssets(map.Assets);
            return Encodings(() => document.Execute(edit == "prefab" ? new PrefabEditCommand(new MapMovePrefab("a", new(new(0, 1.5f, 0), 0, 1))) : Object("added")));
        }
    }

    [Fact]
    public void ARefusedEdit_LeavesTheGroundKnown()
    {
        PrefabFixture map = Plain();
        NativeSessionLimitsTests.Fill(map.Document, 3, side: 8);
        var document = new EditorDocument(map.Document);
        document.BindNativeAssets(map.Assets);
        for (int i = 0; i < 3; i++)
            Assert.Equal(MapDocumentRefusal.IdentityDuplicate, Assert.Throws<MapDocumentException>(() => document.Execute(Object(map.Document.Placements[0].Id))).Reason);
        Assert.Equal(0, Encodings(() => document.Execute(Object("added"))));
    }

    /// <summary>A session that refuses one import after the other keeps its own ground and not the ground of the imports.</summary>
    [Fact]
    public void TheGroundOfRefusedImports_IsForgotten()
    {
        PrefabFixture map = Plain();
        NativeSessionLimitsTests.Fill(map.Document, 1, side: 8);
        MapSurfacePatch ground = map.Document.Surfaces.Patches[new("ground", First, 0)];
        var session = PrefabEditorFixtures.Session(map);
        try
        {
            for (int i = 1; i <= 5; i++)
            {
                MapSurfacePatch import = Import(i);
                Assert.Equal(MapDocumentRefusal.IdentityDuplicate, Assert.Throws<MapDocumentException>(() => session.Mutate((document, _) =>
                {
                    document.Surfaces.Patches.Add(import.Key, import);
                    return 0;
                }, worldChanged: true)).Reason);
            }
            Assert.Equal((1, 0), session.WithDocument((document, _) =>
                (Encodings(() => document.Surfaces.PatchDigest(Import(1))), Encodings(() => document.Surfaces.PatchDigest(ground.Clone())))));
        }
        finally { FoliageEditorFixtures.Delete(session); }

        MapSurfacePatch Import(int i)
        {
            MapSurfacePatch patch = ground.Clone();
            patch.Key = ground.Key with { SlotX = First + i };
            return patch;
        }
    }

    /// <summary>The end of the last column has no address. The refusal of the ground is the exact one and no plain overflow.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEditBesideGroundAtTheLastColumn_IsRefusedAsNotExact(bool opening)
    {
        PrefabFixture map = Plain();
        var surfaces = map.Document.Surfaces;
        MapSurfacePatch patch = surfaces.Patches.Values.First(p => p.Width == 8 && p.Depth == 8).Clone();
        patch.Key = new("far", long.MaxValue / 64, 0);
        patch.CellMinX = 56;
        patch.Records.Clear();
        if (opening)
        {
            Array.Clear(patch.Presence);
            patch.Records.Add(new MapHorizontalOpening("hole", patch.Key, [63]));
        }
        surfaces.Patches.Add(patch.Key, patch);
        var surface = new MapSurfaceRef("far", MapLatticeFrame.ImportedMetreCentimetre, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, "");
        surfaces.Refs.Add(surface with { SemanticSha256 = MapSurfaceSemantics.SurfaceDigest(surface, [KeyValuePair.Create(patch.Key, MapSurfaceSemantics.PatchDigest(patch))]) });
        var document = new EditorDocument(map.Document);
        document.BindNativeAssets(map.Assets);
        Assert.Throws<MapExactOverflowException>(() => document.Execute(Object("added")));
    }

    /// <summary>Only an edit needs the digests, so a patch that cannot be encoded does not keep the map from opening.</summary>
    [Fact]
    public void AMapWithAPatchThatCannotBeEncoded_CanStillBeBound()
    {
        PrefabFixture map = Plain();
        var surfaces = map.Document.Surfaces;
        string id = new('x', MapSurfacePatchCodec.MaxEncodedBytes + 1);
        surfaces.Refs.Add(surfaces.Refs[0] with { Id = id });
        MapSurfacePatch patch = surfaces.Patches.Values.First().Clone();
        patch.Key = new(id, 2, 0);
        patch.Records.Clear();
        surfaces.Patches.Add(patch.Key, patch);
        var document = new EditorDocument(map.Document);
        document.BindNativeAssets(map.Assets);
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, Assert.Throws<MapDocumentException>(() => document.Execute(Object("added"))).Reason);
    }

    static PrefabFixture Plain()
    {
        var (document, assets) = CaptureDependencyFixtures.Create();
        return new(document, assets);
    }

    static AddPlacementCommand Object(string id) => new(new MapPlacement { Id = id, Kind = "cosmetic", AssetId = "sun", X = First * 64 + 4, Y = 3, Z = 4 });

    static int Encodings(Action run)
    {
        var work = new MapPatchDigestWork();
        using (work.ObserveForTests()) run();
        return work.Encodings;
    }

    const int First = 8;

    static Dictionary<string, int> Encodings(int patches, bool plants)
    {
        using var editor = new NativeOpenEditor(document => NativeSessionLimitsTests.Fill(document, patches, side: 8), plants: plants);
        EditorDocument document = editor.Scene.Document;
        var encodings = new Dictionary<string, int>();
        Count("object", () => document.Execute(Object("added")));
        Count("undo", () => Assert.True(document.Undo()));
        Count("redo", () => Assert.True(document.Redo()));
        Count("ground", () => document.Execute(new TerrainEditCommand(new MapSetCornerHeights(new("ground", First, 0), 4, 4, 1, 1, [60]))));
        return encodings;

        void Count(string edit, Action run) => encodings.Add(edit, Encodings(run));
    }
}
