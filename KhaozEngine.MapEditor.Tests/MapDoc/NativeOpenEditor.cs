using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using KhaozEngine.Game;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapEditor;
using KhaozEngine.Primitives;

namespace KhaozEngine.Tests.MapDoc;

/// <summary>The editor on a stored map of the capture fixtures, in a game that animates nothing.</summary>
internal sealed class NativeOpenEditor : IMapNativeRenderHost, IDisposable
{
    readonly string _folder = Path.Combine(Path.GetTempPath(), "open-editor-" + Guid.NewGuid().ToString("N"));
    readonly SceneManager _manager = new();
    readonly NativeUploadTestScene _device = new();
    internal MapEditorScene Scene { get; }

    internal NativeOpenEditor(Action<MapDocument> prepare, MapEditSessionLimits? limits = null, bool plants = false)
    {
        Directory.CreateDirectory(_folder);
        var document = CaptureDependencyFixtures.Create(_folder, plants).Document;
        prepare(document);
        var options = new MapEditorOptions { DocumentPath = Path.Combine(_folder, "world.map.json"), NativeRenderHost = this, NativeObserver = () => new(WorldFrame.Origin, Vector3.Zero) };
        if (limits is not null) options.SessionLimits = limits;
        MapDocumentFile.Save(document, options.DocumentPath);
        Scene = new MapEditorScene().Init(_device.Scene, null!, null!, options);
        _manager.Push(Scene);
        Scene.Document.BindNativeAssets(Scene.SceneViewport.NativeContext!.Closure);
    }

    /// <summary>Moves the view there and waits until everything that it asks for is loaded.</summary>
    internal void Show(Vector3 focus)
    {
        Scene.SceneViewport.Update(focus, 0);
        Scene.SceneViewport.SettleNativeForTests(1024);
        Scene.SceneViewport.Update(focus, 0);
    }

    public MapNativeRenderContext Resolve(MapDocument document, string documentPath, string styleId)
    {
        var closure = MapAssetClosure.Load(document.NativeAssets, new MapDirectoryAssetSource(_folder));
        using var documents = MapDocumentSource.FromDocument(document);
        var source = MapSceneSource.Capture(documents, closure).Source!;
        var extents = MapRenderExtentValidator.Validate(closure, source.RequiredAssetIds, new(new())).Proofs!;
        var basis = CaptureDependencyFixtures.Policy();
        return new(closure, source.WithRenderExtents(extents).Source!, extents,
            new(basis.Placements, new HashSet<string>(), basis.Foliage, basis.Water, basis.MaterialResourceIds, basis.TerrainMaterials), CaptureDependencyFixtures.Lighting(), styleId);
    }

    public void Dispose()
    {
        _manager.Pop(); _device.Dispose();
        Directory.Delete(_folder, true);
    }
}
