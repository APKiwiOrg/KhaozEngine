using System;
using System.Collections.Generic;
using KhaozEngine.Dungeon;
using KhaozEngine.Game;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Markers;
using KhaozEngine.Render3D;
using KhaozEngine.Terrain;

namespace KhaozEngine.MapEditor;

/// <summary>Turn-key startup for <see cref="MapEditorScene"/>: which document to open (and save back to on
/// Ctrl+S), the asset manifests the palette + picking read, the feature registry, and the game-supplied spawn
/// archetype list. A per-game editor head fills this and pushes the scene onto its <see cref="SceneManager"/>.
/// </summary>
public sealed class MapEditorOptions
{
    /// <summary>The map document file or tiled directory to load on enter and save back to on Ctrl+S. Empty
    /// starts a blank document.</summary>
    public string DocumentPath = "";

    /// <summary>How the editor leaves when it is the bottom scene on the stack (nothing to pop back to). The head
    /// wires this to its own quit path (a <c>GameApp3D</c> subclass calling the protected <c>GameApp.Quit()</c>),
    /// since a scene never touches window APIs directly. Null (the default) means the editor only ever pops: with
    /// no <see cref="RequestQuit"/> and no scene beneath, the exit dialog's Close leaves an empty stack (a blank
    /// screen), so a head that pushes the editor as its only scene should set this.</summary>
    public Action? RequestQuit;

    /// <summary>Asset manifests parsed into the kit palette and the picking heights.</summary>
    public List<string> ManifestPaths = new();

    /// <summary>Optional explicit classification of a kit identity for editor draw and pick filtering. When null,
    /// the editor uses explicit manifest categories named trees or rocks and treats every other kit as
    /// <see cref="EditorPropCategory.OtherProps"/>. Asset file names are never classification metadata.</summary>
    public Func<string, EditorPropCategory>? ResolvePropCategory;

    /// <summary>The feature registry used to load / save / build the document. Null defaults to
    /// <see cref="MapDocRegistry.CreateDefault"/>.</summary>
    public MapDocRegistry? Registry;

    /// <summary>Spawn archetype ids the game offers in the spawn tool (dropdown content).</summary>
    public List<string> SpawnArchetypes = new();

    /// <summary>Game-owned dungeon piece ids for the editor's Generate dungeon action. Null hides the action,
    /// since the editor cannot assume the game's kit contains the greybox ids.</summary>
    public DungeonKitMap? DungeonKit;

    /// <summary>Advanced generator settings copied when the Generate dungeon panel opens. Null uses
    /// <see cref="DungeonConfig"/>'s defaults. The panel edits only the common layout controls.</summary>
    public DungeonConfig? DungeonPreset;

    /// <summary>Points of extra clearance reserved at the bottom of the window for a host-drawn overlay (for
    /// example the Showcase's F7-F10 display readout line): the status strip and the editor body above it shift
    /// up by this much, so the editor chrome never stacks on the same pixels as the host readout. Default 0 keeps
    /// the status strip flush with the window bottom.</summary>
    public float StatusBottomOffset;

    /// <summary>When true (the default) the viewport draws translucent ground overlays for exclusions (red),
    /// regions (blue), and terrain-feature centers (amber), with the selected element brightened, so those
    /// otherwise-invisible authoring shapes are findable while editing. Set false to hide them.</summary>
    public bool ShowOverlays = true;

    /// <summary>When true (the default, matching gameplay) a manifest entry flagged <see cref="AssetEntry.Textured"/>
    /// loads its textured multi-part form in the viewport, same as the game. Set false to render every prop in its
    /// flattened, load-time-averaged colour instead, regardless of the manifest flag, for editing clarity (a dense
    /// textured forest can be harder to read while placing props than its flat silhouette). Session-level state
    /// only, read at load time via <see cref="ViewportWorld.TexturedPropsEnabled"/>, so flipping it rebuilds the
    /// streamed world (see the Layers-panel "Textured props" row).</summary>
    public bool TexturedProps = true;

    /// <summary>Minimum seconds between FULL viewport rebuilds while a drag or draw gesture is live
    /// (<see cref="EditorToolController.IsDragging"/> / <see cref="EditorToolController.IsDrawing"/>), so a fast
    /// mid-gesture edit stream (dragging a lake's radius, say) does not re-mesh the whole streamed world every
    /// frame. The default 0.25 keeps the viewport visibly live during a drag without paying for a rebuild on
    /// every frame. 0 disables the throttle (rebuilds every frame, the pre-throttle behaviour). Only the FULL
    /// rebuild path is throttled: a bounded-region <see cref="MapEditorScene.RefreshWorldProps"/> or
    /// <see cref="MapEditorScene.PartialRebuildWorld"/> is cheap by construction and always runs immediately, and
    /// once the gesture ends the very next check performs the final full rebuild regardless of this
    /// interval.</summary>
    public float GestureRebuildInterval = 0.25f;

    /// <summary>The viewport's render distance, as one coherent set: the streamed terrain far field, the streamed
    /// prop cull radius, the camera far clip and the ocean plane extent all come from this profile, so the horizon
    /// reads as one piece instead of terrain ending in a void inside the frustum. Default
    /// <see cref="RenderDistanceProfile.Default"/> (the Far tier). A head on a weak machine can dial it down with
    /// <see cref="RenderDistanceProfile.For"/>, e.g. <c>RenderDistanceProfile.For(RenderDistanceTier.Near)</c>, which
    /// trims the streamed ring as well as the visible distance. A hand-rolled profile is checked with
    /// <see cref="RenderDistanceProfile.Validate"/> when the scene builds its world, so an incoherent set throws at
    /// editor start rather than rendering wrong.
    /// <para>Coupled to <see cref="EditorWindowRadius"/> on a windowed tiled document, which is how much of the world
    /// is actually resident to stream FROM. Reaching past that window is neither clamped nor an error: the streamer
    /// keeps the whole ring this profile asks for and meshes the far field from the composed terrain field, which
    /// outside the window is the pure analytic base, because the authored sculpt tiles that would have modified it
    /// live in document tiles the window never read. So over-reaching costs authored fidelity in the far ring and
    /// nothing worse, no void and no throw. Verified headless in <c>MapEditorWindowReachTests</c> (#363).</para></summary>
    public RenderDistanceProfile RenderDistance = RenderDistanceProfile.Default;

    /// <summary>Occupied-tile ceiling below which opening a tiled document loads it whole, exactly like a
    /// monolithic one. Above it, the editor opens a window instead (see <see cref="EditorWindowRadius"/>) rather
    /// than paying the whole-load cost the tiled format exists to remove. Default 512,
    /// <see cref="MapDocumentWindowing.DefaultWholeWorldTileLimit"/>.</summary>
    public int WholeWorldTileLimit = MapDocumentWindowing.DefaultWholeWorldTileLimit;

    /// <summary>Tile radius either side of the window center when a tiled document opens windowed (see
    /// <see cref="WholeWorldTileLimit"/>). Default 2, <see cref="MapDocumentWindowing.DefaultEditorWindowRadius"/>.
    /// The operator's render-distance multiplier scales this at open time (see the editor settings menu), so a
    /// wider horizon also loads a wider slice of a tiled world rather than reaching past it.
    /// <para>The base radius and the base <see cref="RenderDistance"/> profile stay independently chosen, so a
    /// narrower window here (or a further tier there) can still put the streamed ring outside the loaded slice. That
    /// is degradation rather than breakage: the streamer does not clamp its ring to the window and does not throw at
    /// its edge, it simply meshes the unauthored analytic base out there. See the note on
    /// <see cref="RenderDistance"/> for the verified behaviour and the test that pins it (#363).</para></summary>
    public int EditorWindowRadius = MapDocumentWindowing.DefaultEditorWindowRadius;

    /// <summary>Maximum occupied tiles searched for an enabled player spawn before opening a tiled window.
    /// Default 32. Zero skips the search and anchors at the document bounds center. The final window's tile
    /// reads are separate from this search budget.</summary>
    public int PlayerSpawnSearchTileLimit = MapDocumentWindowing.DefaultPlayerSpawnSearchTileLimit;

    /// <summary>Caller-owned marker consumer configuration for native documents, or null for none. Its player start role
    /// anchors a windowed native open and starts the camera of a whole-loaded one, and its
    /// <see cref="MapMarkerConsumerOptions.LegacySpawnSurfaceId"/> is the one Surface unadopted legacy spawns stand on.
    /// The engine defines no role and no Surface owner.</summary>
    public MapMarkerConsumerOptions? MarkerOptions;

    /// <summary>Returns the verified asset closure of a native document (or of its manifest, for a windowed open). Native
    /// marker and legacy spawn readouts need it together with <see cref="MarkerOptions"/>. Without both they are
    /// unavailable with a developer diagnostic and never fall back to the analytic terrain. Null supplies none. Any
    /// exception it throws, or a null closure, is reported as a <see cref="MapDocumentException"/>: readouts show
    /// unavailable with that diagnostic, and a windowed open or reload refuses as a load failure.</summary>
    public Func<MapDocument, MapAssetClosure>? MarkerAssets;
    public KhaozEngine.MapDoc.Render3D.IMapNativeRenderHost? NativeRenderHost;

    /// <summary>What the native view of this session may read and prepare. The limits of the game stay as they are.</summary>
    public MapEditSessionLimits SessionLimits = new();
    public string NativeStyleId = "";
    public Func<MapFramePoint>? NativeObserver;
    public Func<string?>? NativeObserverSpaceId;

    /// <summary>When true (the default) the editor OWNS the host <c>Scene3D</c>'s look: it applies its own sky,
    /// lighting, and water settings to that scene's post-process block from the settings menu (preset plus slider
    /// overrides), re-applying only when a setting actually changed. This is what gives a freshly opened editor a
    /// day sky instead of the engine's default starfield background behind the terrain.
    /// <para>Set false when the embedding host wants to keep ownership of the look (its own sky, its own day/night
    /// cycle, its own water tuning): the editor then never writes to <c>Post</c> at all, and the settings menu's
    /// sky, lighting, and ocean rows have no effect. Render distance is unaffected either way, it is the
    /// viewport's own concern rather than the host's.</para></summary>
    public bool DriveEnvironment = true;

    /// <summary>The persisted editor preferences (render distance, sky, lighting, ocean) the settings menu reads
    /// and writes. Null (the default) runs the menu over a session-only <see cref="EditorSettings"/> instead, so an
    /// embedder that wants no files on disk still gets a working menu, it just forgets the choices on exit. A head
    /// wires <see cref="EditorSettingsStore"/> here, the same way the landing menu is handed an
    /// <see cref="IRecentFilesStore"/>.</summary>
    public IEditorSettingsStore? Settings;
}
