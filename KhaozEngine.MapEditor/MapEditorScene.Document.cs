using System;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.Terrain;

namespace KhaozEngine.MapEditor;

/// <summary>Document load/save, form-aware: a tiled directory and a monolithic file are both first class, and
/// a save always goes back in the form and directory a document was opened from. See
/// <see cref="MapDocumentWindowing"/> for the whole-load-versus-windowed policy this loads through.</summary>
public partial class MapEditorScene
{
    /// <summary>The load window when the current document opened windowed (see
    /// <see cref="MapEditorOptions.WholeWorldTileLimit"/>), null for a whole-loaded or blank document. Exposed
    /// so <see cref="StatusLine"/> can show the window extent and a headless test can assert the dispatch.</summary>
    internal MapTileRect? Window => _window;
    MapTileRect? _window;

    /// <summary>HeadlessPickViewport binds the scene's real document and field with real streamer residency,
    /// so picking tests follow the loaded-world path without the GPU work in BuildCore.</summary>
    internal IDisposable BindPickingViewportForTests(TerrainStreamer streamer, Vector3 focus)
        => _viewport.BindPickingForTests(_document.Doc, _controller.Field, streamer, focus);

    /// <summary>Loads the document at <see cref="MapEditorOptions.DocumentPath"/> or starts a blank one. A path
    /// with no form at all (nothing on disk) starts blank, same as an empty path. A monolithic file or a tiled
    /// directory at or under <see cref="MapEditorOptions.WholeWorldTileLimit"/> occupied tiles loads whole. A
    /// larger tiled directory opens windowed (<see cref="MapDocumentWindowing"/>) at
    /// <see cref="EffectiveWindowRadius"/>, which is the head's configured radius scaled by the operator's
    /// render-distance multiplier so the loaded slice keeps up with the visible horizon. With the caller's marker
    /// options, a windowed native document centres on its player start instead (see
    /// <see cref="MapEditorOptions.MarkerOptions"/>). A seam so a headless test can inject a document without touching
    /// the file system.</summary>
    protected virtual MapDocument CreateDocument(MapDocRegistry registry)
    {
        _window = null;
        _windowAnchor = null;
        if (string.IsNullOrWhiteSpace(_options.DocumentPath) ||
            MapDocumentFile.DetectForm(_options.DocumentPath) == MapDocumentForm.None)
        {
            return new MapDocument
            {
                Id = "untitled",
                Bounds = new MapBounds { MinX = -128f, MinZ = -128f, MaxX = 128f, MaxZ = 128f },
            };
        }

        MapDocument doc = LoadEditorDocument(registry, out MapTileRect? window, out _windowAnchor);
        _window = window;
        return doc;
    }

    /// <summary>Saves the document back to <see cref="MapEditorOptions.DocumentPath"/>, in the form it was
    /// opened in (<see cref="MapDocumentFile.SaveAuto"/>): a tiled directory saves tiled, a monolithic file
    /// saves monolithic, never converting implicitly. A path with nothing on it yet (a brand new document that
    /// has never been saved) writes monolithic, matching what the path held before this document ever existed.
    /// Surfaces a <see cref="MapDocumentException"/> (invalid content, or content that moved into a tile a
    /// windowed load never loaded, see <see cref="MapEditorOptions.WholeWorldTileLimit"/>) or a missing path
    /// into the status strip instead of throwing. Returns true only when the save actually wrote and the
    /// document was marked clean. The exit dialog relies on that so a failure never quits or dismisses.
    /// Internal so the Ctrl+S handler, the toolbar button, and the tests share one path.</summary>
    internal bool SaveDocument()
    {
        if (string.IsNullOrWhiteSpace(_options.DocumentPath))
        {
            _statusText = "No document path set";
            return false;
        }
        try
        {
            if (MapDocumentFile.DetectForm(_options.DocumentPath) == MapDocumentForm.None)
                MapDocumentFile.Save(_document.Doc, _options.DocumentPath, _document.Registry);
            else
                MapDocumentFile.SaveAuto(_document.Doc, _options.DocumentPath, _document.Registry);
            _document.MarkSaved();
            _statusText = "Saved " + _options.DocumentPath + RoofWarning();
            return true;
        }
        catch (MapDocumentException ex)
        {
            _statusText = "Save failed: " + ex.Message;
            return false;
        }
    }

    /// <summary>The render policy belongs to the game and can change without the map, so a bad roof never refuses the save.</summary>
    string RoofWarning()
    {
        if (_options.NativeRenderHost is not { } host || _document.Doc.ResolverIdentity is null) return "";
        var findings = MapRoofReport.Of(_document.Doc, _options.DocumentPath!, host, _options.NativeStyleId).Findings;
        return findings.Count == 0 ? "" : $". {findings.Count} bad roof name(s). {findings[0].Message}";
    }
}
