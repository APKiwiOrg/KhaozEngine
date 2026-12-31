using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using KhaozEngine.Game;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapEditor;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed class NativeRefusedViewTests
{
    static readonly Vector3 Far = new(80, 0, 80);

    [Fact]
    public void ARefusedFirstView_IsNamedUntilAViewIsAccepted()
    {
        using var editor = new OpenEditor("sun-caster");
        editor.Show(Vector3.Zero);
        Assert.Equal(new[] { Refused("sun-caster") }, editor.Scene.NoticeLines());
        // What the save finds has its own line, so no refusal pushes it out.
        Assert.True(editor.Scene.SaveDocument());
        Assert.Equal(new[] { Refused("sun-caster"), MapEditorStrings.Resolve(MapEditorStrings.RoofsAnimated, 1, "sun-caster", "sun") }, editor.Scene.NoticeLines());
        editor.Repair();
        editor.Show(Vector3.Zero);
        Assert.Single(editor.Scene.NoticeLines());
        Assert.True(editor.Scene.SaveDocument());
        Assert.Empty(editor.Scene.NoticeLines());
    }

    /// <summary>The author moves an animated roof into the view, looks elsewhere and comes back.</summary>
    [Fact]
    public void ARefusedEdit_IsNeverReplacedByTheMapBeforeIt()
    {
        using var editor = new OpenEditor("unrelated-far");
        editor.Show(Vector3.Zero);
        Assert.Equal(80, editor.AcceptedRoof.X);
        var roof = editor.Scene.Document.Doc.Placements.Single(placement => placement.Id == "unrelated-far");
        (roof.X, roof.Z) = (-8, 0);
        Assert.True(editor.Scene.SceneViewport.RefreshNative(editor.Scene.Document.Doc));
        editor.Show(Vector3.Zero);
        Assert.Equal(new[] { Refused("unrelated-far") }, editor.Scene.NoticeLines());
        editor.Show(new(-90, 0, -90));
        Assert.Empty(editor.Scene.NoticeLines());
        Assert.Equal(-8, editor.AcceptedRoof.X);
        editor.Show(Vector3.Zero);
        Assert.Equal(new[] { Refused("unrelated-far") }, editor.Scene.NoticeLines());
        Assert.Equal(-8, editor.AcceptedRoof.X);
    }

    [Fact]
    public void AViewRefusedWhileTheWindowMoves_IsNamedUntilAViewIsAccepted()
    {
        using var editor = new OpenEditor("unrelated-far");
        editor.Show(Vector3.Zero);
        Assert.Empty(editor.Scene.NoticeLines());
        editor.Show(Far);
        Assert.Equal(new[] { Refused("unrelated-far") }, editor.Scene.NoticeLines());
        editor.Repair();
        // The next view is still being prepared.
        Assert.Equal(new[] { Refused("unrelated-far") }, editor.Scene.NoticeLines());
        editor.Show(Far);
        Assert.Empty(editor.Scene.NoticeLines());
    }

    const string Reason = "The game has no such style.";
    static Exception RefusalOfAGame(Type type) =>
        type == typeof(MapRenderAssetRefusal) ? new MapRenderAssetRefusal(MapRenderAssetStatus.Invalid, Reason)
        : type == typeof(MapDocumentException) ? new MapDocumentException(MapDocumentRefusal.AssetClosureRequired, Reason)
        : new ArgumentException(Reason);

    /// <summary>A file of the map can change on disk while the editor is open. The next draw asks the game again.</summary>
    [Theory]
    [InlineData(typeof(MapRenderAssetRefusal))]
    [InlineData(typeof(ArgumentException))]
    [InlineData(typeof(MapDocumentException))]
    public void AGameThatRefusesTheMapWhileItIsDrawn_LeavesTheEditorRunningAndIsNamed(Type refusal)
    {
        using var editor = new OpenEditor("unrelated-far");
        editor.Show(Vector3.Zero);
        editor.Refusal = RefusalOfAGame(refusal);
        editor.Scene.OnDraw3D(editor.Device.Scene);
        string line = MapEditorStrings.Resolve(MapEditorStrings.ViewRefused, Reason);
        Assert.Equal(new[] { line }, editor.Scene.NoticeLines());
        // The view of the older map stays accepted.
        editor.Show(Vector3.Zero);
        Assert.Equal(new[] { line }, editor.Scene.NoticeLines());
        editor.Refusal = null;
        editor.Repair();
        editor.Show(Vector3.Zero);
        Assert.Empty(editor.Scene.NoticeLines());
    }

    [Theory]
    [InlineData(typeof(MapRenderAssetRefusal))]
    [InlineData(typeof(ArgumentException))]
    [InlineData(typeof(MapDocumentException))]
    public void AGameThatRefusesTheReloadedMap_KeepsTheOldView(Type refusal)
    {
        using var editor = new OpenEditor("unrelated-far");
        editor.Show(Vector3.Zero);
        var view = editor.Scene.SceneViewport;
        editor.Refusal = RefusalOfAGame(refusal);
        Assert.False(editor.Scene.ReloadDocument());
        Assert.Same(view, editor.Scene.SceneViewport);
        Assert.Equal(MapEditorStrings.Resolve(MapEditorStrings.ReloadFailed, Reason), editor.Scene.StatusText);
    }

    static string Refused(string roof) => MapEditorStrings.Resolve(MapEditorStrings.ViewRefusedRoof, roof, "sun");

    /// <summary>The editor on a stored map whose roof is one object, in a game that animates the asset "sun".</summary>
    sealed class OpenEditor : IMapNativeRenderHost, IDisposable
    {
        readonly string _folder = Path.Combine(Path.GetTempPath(), "refused-view-" + Guid.NewGuid().ToString("N"));
        readonly SceneManager _manager = new();
        HashSet<string> _animated = ["sun"];
        internal Exception? Refusal { get; set; }
        internal NativeUploadTestScene Device { get; } = new();
        internal MapEditorOptions Options { get; }
        internal MapEditorScene Scene { get; }

        internal OpenEditor(string roof)
        {
            Directory.CreateDirectory(_folder);
            var document = CaptureDependencyFixtures.Create(_folder).Document;
            // An animated object that is no roof needs an extent, which this game has not measured.
            document.Placements.RemoveAll(placement => placement.AssetId == "sun" && placement.Id != roof);
            document.BuildingIntent = new(1, [], [], [], []) { Roofs = [new(MapPrefabReferenceScope.World, MapPrefabChildKind.Placement, roof)] };
            Options = new() { DocumentPath = Path.Combine(_folder, "world.map.json"), NativeRenderHost = this, NativeObserver = () => new(WorldFrame.Origin, Vector3.Zero) };
            MapDocumentFile.Save(document, Options.DocumentPath);
            Scene = new MapEditorScene().Init(Device.Scene, null!, null!, Options);
            _manager.Push(Scene);
        }

        /// <summary>The far object in the map that the accepted view shows.</summary>
        internal MapPlacement AcceptedRoof => Assert.Single(Scene.SceneViewport.NativeContext!.Source.Data.Owners["Placement:unrelated-far"].Input.Placements);

        internal void Show(Vector3 focus)
        {
            Scene.SceneViewport.Update(focus, 0);
            Scene.SceneViewport.SettleNativeForTests(1024);
            Scene.SceneViewport.Update(focus, 0);
        }

        internal void Repair()
        {
            _animated = [];
            Assert.True(Scene.SceneViewport.RefreshNative(Scene.Document.Doc));
        }

        public MapNativeRenderContext Resolve(MapDocument document, string documentPath, string styleId)
        {
            if (Refusal is not null) throw Refusal;
            var closure = MapAssetClosure.Load(document.NativeAssets, new MapDirectoryAssetSource(_folder));
            using var documents = MapDocumentSource.FromDocument(document);
            var source = MapSceneSource.Capture(documents, closure).Source!;
            var extents = MapRenderExtentValidator.Validate(closure, source.RequiredAssetIds, new(new())).Proofs!;
            var basis = CaptureDependencyFixtures.Policy();
            return new(closure, source.WithRenderExtents(extents).Source!, extents,
                new(basis.Placements, _animated, basis.Foliage, basis.Water, basis.MaterialResourceIds, basis.TerrainMaterials), CaptureDependencyFixtures.Lighting(), styleId);
        }

        public void Dispose()
        {
            _manager.Pop(); Device.Dispose();
            Directory.Delete(_folder, true);
        }
    }
}
