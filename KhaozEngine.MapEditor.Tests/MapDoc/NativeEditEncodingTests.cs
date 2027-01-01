using System;
using System.Collections.Generic;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapEditor;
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

    /// <summary>A tool edits without a view, which would ask for all ground before the first edit.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEditWithoutAView_LeavesTheGroundAloneToo(bool prefab)
    {
        Assert.Equal(Encoded(1), Encoded(5));

        int Encoded(int patches)
        {
            var fixture = prefab ? PrefabEditorFixtures.Create("roomless") : null;
            var (map, assets) = fixture is null ? CaptureDependencyFixtures.Create() : (fixture.Document, fixture.Assets);
            NativeSessionLimitsTests.Fill(map, patches, side: 8);
            var document = new EditorDocument(map);
            document.BindNativeAssets(assets);
            var work = new MapPatchDigestWork();
            using (work.ObserveForTests())
                document.Execute(prefab ? new PrefabEditCommand(new MapMovePrefab("a", new(new(0, 1.5f, 0), 0, 1)))
                    : new AddPlacementCommand(new MapPlacement { Id = "added", Kind = "cosmetic", AssetId = "sun", X = First * 64 + 4, Y = 3, Z = 4 }));
            return work.Encodings;
        }
    }

    const int First = 8;

    static Dictionary<string, int> Encodings(int patches, bool plants)
    {
        using var editor = new NativeOpenEditor(document => NativeSessionLimitsTests.Fill(document, patches, side: 8), plants: plants);
        EditorDocument document = editor.Scene.Document;
        var encodings = new Dictionary<string, int>();
        Count("object", () => document.Execute(new AddPlacementCommand(new MapPlacement { Id = "added", Kind = "cosmetic", AssetId = "sun", X = First * 64 + 4, Y = 3, Z = 4 })));
        Count("undo", () => Assert.True(document.Undo()));
        Count("redo", () => Assert.True(document.Redo()));
        Count("ground", () => document.Execute(new TerrainEditCommand(new MapSetCornerHeights(new("ground", First, 0), 4, 4, 1, 1, [60]))));
        return encodings;

        void Count(string edit, Action run)
        {
            var work = new MapPatchDigestWork();
            using (work.ObserveForTests()) run();
            encodings.Add(edit, work.Encodings);
        }
    }
}
