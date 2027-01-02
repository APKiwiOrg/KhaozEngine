using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapEditor;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed class NativeRoofLinkEditTests
{
    const string Roof = "unrelated-far";
    static readonly Vector3 AtTheRoof = new(80, 0, 80);

    /// <summary>A window that holds the roof shows the edit at once. One that did not hold it shows the edit when it comes there.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEditOfARoofLinkOrOfItsGroup_IsInEveryWindowThatHoldsTheRoof(bool group)
    {
        using var editor = new NativeOpenEditor(Link);
        editor.Show(AtTheRoof);
        Assert.Equal((3f, "hall-14 hall-17"), Held(editor));
        MapInteriorEdit edit = group ? new MapSetRoofGroup(new("halls", [FarRoomFixtures.Room(17)])) : new MapSetRoofLink(new("hall-roof", FarRoomFixtures.World(MapPrefabChildKind.Placement, Roof), [],
            [FarRoomFixtures.World(MapPrefabChildKind.RoofGroup, "halls")], 5));
        editor.Scene.Document.Execute(new InteriorEditCommand(edit));
        (float, string)? edited = group ? (3f, "hall-17") : (5f, "hall-14 hall-17");
        Refresh(editor, AtTheRoof);
        Assert.Equal(edited, Held(editor));
        editor.Show(Vector3.Zero);
        Assert.Null(Held(editor));
        Assert.True(editor.Scene.Document.Undo());
        Refresh(editor, Vector3.Zero);
        Assert.Null(Held(editor));
        editor.Show(AtTheRoof);
        Assert.Equal((3f, "hall-14 hall-17"), Held(editor));
    }

    static void Refresh(NativeOpenEditor editor, Vector3 focus)
    {
        Assert.True(editor.Scene.SceneViewport.RefreshNative(editor.Scene.Document.Doc, editor.Scene.Document.LastNativeEffects));
        editor.Show(focus);
    }

    /// <summary>The height of the link and the rooms of its group in the window that the editor shows.</summary>
    static (float AboveY, string Rooms)? Held(NativeOpenEditor editor)
    {
        var intent = Assert.Single(editor.Scene.SceneViewport.NativeScenesForTests).BuildingIntent;
        return intent.RoofLinks.SingleOrDefault() is { } link ? (link.AboveY, string.Join(' ', intent.RoofGroups.Single().Rooms.Select(room => room.Id))) : null;
    }

    static void Link(MapDocument document) => document.BuildingIntent = FarRoomFixtures.Add(document, Roof, 14, 17);
}
