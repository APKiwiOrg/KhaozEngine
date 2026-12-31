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
        Assert.Equal(MapRoofCheckState.Checked, result.RoofCheck);
        Assert.Null(result.RoofsUnchecked);
        string error = Assert.Single(result.RoofErrors);
        Assert.Contains("sun-caster", error, StringComparison.Ordinal);
        Assert.Contains("sun", error, StringComparison.Ordinal);

        SaveResult saved = f.Session.Save();
        Assert.True(saved.Saved);
        Assert.Equal(MapRoofCheckState.Checked, saved.RoofCheck);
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
        Assert.Equal(MapRoofCheckState.NoRenderPolicy, result.RoofCheck);
        Assert.Equal(MapRoofReport.NoPolicy, result.RoofsUnchecked);
        SaveResult saved = f.Session.Save();
        Assert.Equal(MapRoofCheckState.NoRenderPolicy, saved.RoofCheck);
        Assert.Equal(result.RoofsUnchecked, Assert.Single(saved.Warnings));
        f.Session.NativeRenderHost = new RuledHost(() => null);
        Assert.Equal(MapRoofCheckState.NoRenderPolicy, f.Session.Validate().RoofCheck);
    }

    [Fact]
    public void WithoutARoofName_ThereIsNothingLeftUnchecked()
    {
        using var f = new SavedMap();
        ValidateResult result = f.Session.Validate();
        Assert.True(result.Valid);
        Assert.Equal((MapRoofCheckState.Checked, null), (result.RoofCheck, result.RoofsUnchecked));
        Assert.Empty(f.Session.Save().Warnings);
    }

    /// <summary>The names of the animated assets stand in the settings, so no window has to be prepared for them.</summary>
    [Fact]
    public void AHostThatCannotPrepareTheMap_StillAnswersWithItsSettings()
    {
        using var f = new SavedMap();
        f.Name("sun-caster");
        f.Session.NativeRenderHost = new RuledHost(() => Animating("sun"));
        ValidateResult result = f.Session.Validate();
        Assert.Equal((false, MapRoofCheckState.Checked), (result.Valid, result.RoofCheck));
        Assert.Contains("sun-caster", Assert.Single(result.RoofErrors), StringComparison.Ordinal);
        f.Session.NativeRenderHost = new RuledHost(() => Animating("point"));
        result = f.Session.Validate();
        Assert.Equal((true, MapRoofCheckState.Checked), (result.Valid, result.RoofCheck));
    }

    [Fact]
    public void AHostThatRefuses_FailsTheValidationAndNeverTheSave()
    {
        using var f = new SavedMap();
        f.Name("sun-caster");
        f.Session.NativeRenderHost = new RuledHost(() => throw new MapRenderAssetRefusal(MapRenderAssetStatus.Invalid, "no such style"));
        ValidateResult result = f.Session.Validate();
        Assert.Equal((false, true, MapRoofCheckState.Failed), (result.Valid, result.ClosureValid, result.RoofCheck));
        Assert.Contains("no such style", result.RoofsUnchecked, StringComparison.Ordinal);
        SaveResult saved = f.Session.Save();
        Assert.Equal((true, MapRoofCheckState.Failed), (saved.Saved, saved.RoofCheck));
        Assert.Equal(result.RoofsUnchecked, Assert.Single(saved.Warnings));
        Assert.Equal("sun-caster", Assert.Single(MapDocumentFile.Load(f.Path).BuildingIntent!.Roofs).Id);
    }

    [Fact]
    public void TheHostOfTheTool_GivesItsPolicyWithoutReadingTheMap()
    {
        string path = Path.Combine(Path.GetTempPath(), "roof-policy-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, NativeRenderMaterialSchemaTests.PolicyJson());
        try
        {
            IMapNativeRenderHost host = new FileNativeRenderHost(path);
            Assert.NotNull(host.ResolvePolicy(new MapDocument(), "nowhere.map.json", ""));
            Assert.Throws<ArgumentException>(() => host.ResolvePolicy(new MapDocument(), "nowhere.map.json", "no-style"));
        }
        finally { File.Delete(path); }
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
        Assert.Equal(new[] { MapEditorStrings.Resolve(MapEditorStrings.RoofsAnimated, 1, "sun-caster", "sun") }, scene.NoticeLines());
        Assert.NotNull(MapDocumentFile.Load(f.Path).BuildingIntent);
    }

    [Fact]
    public void Editor_ThatOpensTheMapAgain_ForgetsWhatTheLastSaveFound()
    {
        using var f = new SavedMap();
        var scene = new SavingScene();
        scene.Init(null!, null!, null!, new MapEditorOptions { DocumentPath = f.Path, NativeRenderHost = new PolicyHost(f.Folder) });
        var manager = new SceneManager();
        manager.Push(scene);
        SavedMap.Name(scene.Document.Doc, "sun-caster");
        Assert.True(scene.SaveDocument());
        Assert.Single(scene.NoticeLines());
        manager.Pop();
        manager.Push(scene);
        Assert.Empty(scene.NoticeLines());
    }

    [Fact]
    public void Editor_SavesAMapThatItCannotCheckAndSaysWhy()
    {
        using var f = new SavedMap();
        Func<MapRenderPolicy?> answer = () => throw new MapRenderAssetRefusal(MapRenderAssetStatus.Invalid, "no such style");
        var scene = new SavingScene();
        scene.Init(null!, null!, null!, new MapEditorOptions { DocumentPath = f.Path, NativeRenderHost = new RuledHost(() => answer()) });
        new SceneManager().Push(scene);
        SavedMap.Name(scene.Document.Doc, "sun-caster");
        Assert.True(scene.SaveDocument());
        Assert.Equal(new[] { MapEditorStrings.Resolve(MapEditorStrings.RoofsUnchecked, "no such style") }, scene.NoticeLines());
        answer = () => null;
        Assert.True(scene.SaveDocument());
        Assert.Equal(new[] { MapEditorStrings.Resolve(MapEditorStrings.RoofsNoPolicy) }, scene.NoticeLines());
        answer = () => Animating("point");
        Assert.True(scene.SaveDocument());
        Assert.Empty(scene.NoticeLines());
        Assert.Equal("sun-caster", Assert.Single(MapDocumentFile.Load(f.Path).BuildingIntent!.Roofs).Id);
    }

    static MapRenderPolicy Animating(string asset)
    {
        var basis = CaptureDependencyFixtures.Policy();
        return new(basis.Placements, new HashSet<string> { asset }, basis.Foliage, basis.Water, [], new Dictionary<ushort, string>());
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
            return new(closure, MapSceneSource.Capture(documents, closure).Source!, null!, Animating("sun"), CaptureDependencyFixtures.Lighting(), styleId);
        }
    }

    /// <summary>A game that knows its settings and cannot prepare any map.</summary>
    sealed class RuledHost(Func<MapRenderPolicy?> policy) : IMapNativeRenderHost
    {
        public MapNativeRenderContext Resolve(MapDocument document, string documentPath, string styleId) => throw new InvalidOperationException("The map was prepared.");
        public MapRenderPolicy? ResolvePolicy(MapDocument document, string documentPath, string styleId) => policy();
    }
}
