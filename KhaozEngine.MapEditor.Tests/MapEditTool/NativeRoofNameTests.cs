using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.Game;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapEdit;
using KhaozEngine.MapEditor;
using KhaozEngine.Tests.MapDoc;
using Xunit;

namespace KhaozEngine.Tests.MapEditTool;

public sealed class NativeRoofNameTests
{
    [Fact]
    public void AnimatedRoof_FailsTheValidationAndOnlyWarnsOnSave()
    {
        using var f = new SavedMap();
        f.Name("sun-caster");
        f.Session.NativeRenderHost = new PolicyHost(f.Folder);
        ValidateResult result = f.Session.Validate();
        Assert.True(result.ClosureValid);
        Assert.False(result.Valid);
        Assert.Null(result.RoofsUnchecked);
        string error = Assert.Single(result.RoofErrors);
        Assert.Contains("sun-caster", error, StringComparison.Ordinal);
        Assert.Contains("sun", error, StringComparison.Ordinal);

        SaveResult saved = f.Session.Save();
        Assert.True(saved.Saved);
        Assert.Equal(result.RoofErrors, saved.Warnings);
        Assert.Equal("sun-caster", Assert.Single(MapDocumentFile.Load(f.Path).BuildingIntent!.Roofs).Id);
    }

    [Fact]
    public void WithoutAPolicy_TheResultSaysThatAnimatedObjectsWereNotChecked()
    {
        using var f = new SavedMap();
        f.Name("sun-caster");
        ValidateResult result = f.Session.Validate();
        Assert.True(result.Valid);
        Assert.Empty(result.RoofErrors);
        Assert.Equal("Animated objects were not checked, because no render policy is set.", result.RoofsUnchecked);
        Assert.Equal(result.RoofsUnchecked, Assert.Single(f.Session.Save().Warnings));
    }

    [Fact]
    public void RoofNamesWithoutAnObject_AreAllReportedAndRefuseTheSave()
    {
        using var f = new SavedMap();
        byte[] before = File.ReadAllBytes(f.Path);
        f.Name("attic", "cellar");
        ValidateResult result = f.Session.Validate();
        Assert.False(result.Valid);
        Assert.Collection(result.RoofErrors, e => Assert.Contains("attic", e, StringComparison.Ordinal), e => Assert.Contains("cellar", e, StringComparison.Ordinal));
        var refused = Assert.Throws<MapDocumentException>(() => f.Session.Save());
        Assert.Equal((MapDocumentRefusal.ReferenceMissing, "attic"), (refused.Reason, refused.EntityId));
        Assert.Equal(before, File.ReadAllBytes(f.Path));
    }

    [Fact]
    public void Editor_SavesAMapWithAnAnimatedRoofAndNamesIt()
    {
        using var f = new SavedMap();
        var scene = new SavingScene();
        scene.Init(null!, null!, null!, new MapEditorOptions { DocumentPath = f.Path, NativeRenderHost = new PolicyHost(f.Folder) });
        new SceneManager().Push(scene);
        SavedMap.Name(scene.Document.Doc, "sun-caster");
        Assert.True(scene.SaveDocument());
        Assert.Contains("'sun-caster'", scene.StatusText, StringComparison.Ordinal);
        Assert.NotNull(MapDocumentFile.Load(f.Path).BuildingIntent);
    }

    sealed class SavedMap : IDisposable
    {
        internal string Folder { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "roof-names-" + Guid.NewGuid().ToString("N"));
        internal string Path => System.IO.Path.Combine(Folder, "world.map.json");
        internal MapEditSession Session { get; } = new();

        internal SavedMap()
        {
            Directory.CreateDirectory(Folder);
            MapDocumentFile.Save(CaptureDependencyFixtures.Create(Folder).Document, Path);
            Session.Open(Path);
        }

        internal void Name(params string[] roofs) => Session.WithDocument((document, _) => { Name(document, roofs); return true; });

        internal static void Name(MapDocument document, params string[] roofs) => document.BuildingIntent = new(1, [], [], [], [])
        { Roofs = Array.ConvertAll(roofs, id => new MapPrefabReference(MapPrefabReferenceScope.World, MapPrefabChildKind.Placement, id)) };

        public void Dispose() => Directory.Delete(Folder, true);
    }

    sealed class SavingScene : MapEditorScene
    {
        protected override void BuildWorld() { }
        protected override void TeardownWorld() { }
    }

    /// <summary>A game that animates the asset "sun".</summary>
    sealed class PolicyHost(string resources) : IMapNativeRenderHost
    {
        public MapNativeRenderContext Resolve(MapDocument document, string documentPath, string styleId)
        {
            var closure = MapAssetClosure.Load(document.NativeAssets, new MapDirectoryAssetSource(resources));
            using var documents = MapDocumentSource.FromDocument(document);
            var basis = CaptureDependencyFixtures.Policy();
            var policy = new MapRenderPolicy(basis.Placements, new HashSet<string> { "sun" }, basis.Foliage, basis.Water, [], new Dictionary<ushort, string>());
            return new(closure, MapSceneSource.Capture(documents, closure).Source!, null!, policy, CaptureDependencyFixtures.Lighting(), styleId);
        }
    }
}
