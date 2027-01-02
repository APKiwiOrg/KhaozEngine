# KhaozEngine.MapEditor

Opt-in in-engine map editor runtime. A document-driven viewport over `KhaozEngine.MapDoc`, tool modes,
selection with gizmos, and an undo/redo command stack, wrapped in a turn-key scene a per-game head pushes.

This package is **not** bundled in any umbrella (the `KhaozEngine.Server.Admin` precedent): add it
explicitly to a game head that wants to edit its zone documents, so a shipping game never pulls the editor.

`KhaozEngine.MapEdit.Tool` (the `ke-mapedit` MCP server) is also a consumer of this package, via
`InternalsVisibleTo` rather than a game head: it reuses `MapEditorScene.ComputeOverlayDrawList`/
`OverlayDraw` so its `render_topdown` PNGs paint the same exclusion, region, and feature overlays the
GUI viewport does. See [`docs/design/MAP-EDITOR-DESIGN.md`](../docs/design/MAP-EDITOR-DESIGN.md).

## Quickstart

Fill `MapEditorOptions` and push a `MapEditorScene` directly onto your `SceneManager`, the same way every
other scene in the game gets pushed:

```csharp
var options = new MapEditorOptions
{
    DocumentPath = Path.Combine(AppContext.BaseDirectory, "assets", "maps", "valley.map.json"),
    ManifestPaths = new List<string>
    {
        Path.Combine(AppContext.BaseDirectory, "assets", "props", "props.manifest.json"),
        Path.Combine(AppContext.BaseDirectory, "assets", "buildings", "buildings.manifest.json"),
    },
    SpawnArchetypes = new List<string> { "wolf", "boar" },   // fills the spawn-tool dropdown
};
sceneManager.Push(new MapEditorScene().Init(scene, whiteTexture, dpiFont, options));
```

- `DocumentPath` is loaded on enter (a `.map.json` file or a tiled document DIRECTORY, dispatched by
  `MapDocumentFile.DetectForm`. Nothing at the path starts a blank untitled document, see
  `MapEditorScene.CreateDocument`) and saved back to on Ctrl+S, in the same form it was opened in
  (`MapDocumentFile.SaveAuto`, never converting implicitly).
- `WholeWorldTileLimit` (default 512 occupied tiles) and `EditorWindowRadius` (default 2 tiles) govern a
  tiled document: at or under the limit it loads whole, above it the editor opens a WINDOW instead (see
  `MapDocumentWindowing`), centered on a nearby enabled player spawn with the document bounds center as
  fallback, and the status strip's `window:
  (minX,minZ)-(maxX,maxZ)` segment (`MapEditorScene.Window`) shows the loaded extent. Moving content into a
  tile the window never covered surfaces Ctrl+S's failure as an ordinary status message, not a crash. There
  is no in-editor window-move affordance: `convert_to_tiled`/`convert_to_single`/`retile`
  (`KhaozEngine.MapEdit.Tool`) are the tools for explicit form conversion and re-tiling. `EditorWindowRadius`
  is scaled by the operator's render-distance multiplier at open time (`MapEditorScene.EffectiveWindowRadius`,
  rounded up to whole tiles), so a wider horizon also loads a wider slice rather than reaching past it. It is
  read once, when the document opens, because re-windowing a live document means reloading it and discarding
  unsaved edits, so a multiplier changed mid-session says so in the status strip instead. See Settings menu
  below. The BASE radius and the base `RenderDistance` profile are still independently chosen, so the ring can
  reach outside the loaded window. That is degradation, not breakage: the streamer neither clamps its ring to
  the window nor throws at its edge, it meshes the unauthored analytic base out there, since the authored
  sculpt tiles that would have modified it were never read.
- `PlayerSpawnSearchTileLimit` (default 32) caps occupied tile reads when choosing that window anchor.
  Tiles are searched by distance from the bounds-center tile, then Z and X for ties. The first enabled
  spawn in ordinal ID order in the first matching tile wins. Zero disables searching. Finding no enabled
  spawn within the budget retains the bounds-center fallback. Loading the chosen window is separate from
  this search budget, and whole-document loads do not search. The six-argument `MapDocumentWindowing.Load`
  keeps its signature and uses the default budget. A seven-argument overload accepts an explicit budget.
  The editor starts its camera near the chosen spawn so the loaded window is visible. A fallback window
  starts near the bounds center. The camera aims at that anchor, and whole-document camera startup keeps
  its existing pose. Candidate selection scans manifest metadata with storage bounded by the search budget,
  then sorts only those retained candidates before reading tile content.
- `MarkerOptions` and `MarkerAssets` are the caller's native marker configuration: its roles and legacy spawn
  Surface owner (`MapMarkerConsumerOptions`), and a function returning the verified asset closure of a native
  document or manifest. With both, a windowed native open centres on the enabled start of the caller's player
  start role (`MapMarkerAnchors`) and starts the camera over that start's XZ, and a whole-loaded native document
  starts the camera at that start's effective XYZ. See Native marker readouts below.
- `ManifestPaths` are the same `AssetManifest` files the game's own prop-kit loading reads, so the
  editor's palette and picking heights match what the game actually renders.
- `Registry` defaults to `MapDocRegistry.CreateDefault()`. Pass your own to add custom terrain feature
  types (see the `KhaozEngine.MapDoc` README).
- `SpawnArchetypes` seeds the spawn tool's dropdown. The editor never interprets the strings, it only
  stamps the chosen one onto a new `MapSpawn.ArchetypeId`.
- `ShowOverlays` (default true) draws the translucent viewport overlays for exclusions, regions, and
  terrain-feature markers (see Viewport overlays below). Set false to hide them.
- `TexturedProps` (default true, matching gameplay) gates whether a manifest entry with `"textured": true`
  loads its multi-material textured parts (`PropLoader.LoadPropAuto`) or the flattened single-part form, in
  the viewport `ViewportWorld` renders. Read at prop-mesh load time, so flipping it (in code, or via the
  Layers panel's "Textured props" toggle below) triggers a viewport world rebuild rather than taking effect
  live. Session-level only, not persisted to the document.
- `RenderDistance` (default `RenderDistanceProfile.Default`, the `Far` tier) is the viewport's render
  distance as one coherent set: it drives the streamed terrain far field and the streamed-scatter prop cull
  radius (`ViewportWorld`), the fly camera's far clip, and the camera-following ocean plane's half-extent
  (`MapEditorScene`/`ViewportWorld`), so the horizon reads as one piece instead of terrain ending in a void
  inside the frustum. Dial a weaker machine down with `RenderDistanceProfile.For(RenderDistanceTier.Near)`
  (or `.Medium`). A hand-rolled profile is checked with `RenderDistanceProfile.Validate()` when the scene
  builds its world, so an incoherent set throws at editor start rather than rendering wrong. See the
  `KhaozEngine.Terrain` README for the type itself. This option is the BASE the settings menu scales: the
  operator picks Base/2x/4x and the scene runs `RenderDistanceProfile.Scaled(multiplier)` over it (see
  Settings menu below), so a head sets the floor here and the operator buys horizon above it.
- `DriveEnvironment` (default true) makes the editor OWN the host `Scene3D`'s look: it writes its own sky,
  lighting and water settings onto that scene's `Post` from the settings menu, re-applying only when a
  setting actually changed. That default is what gives a freshly opened editor a day sky instead of the
  engine's default starfield background behind the terrain, which the far plane used to cut wave-displaced
  water against as a jagged black band (`docs/design/EDITOR-SETTINGS-MENU-DESIGN-2026-07-27.md`). Set it
  false when the embedding host keeps ownership of the look (its own sky, its own `SunCycle`, its own water
  tuning): the editor then never touches `Post` at all and the menu's sky, lighting and ocean rows go inert.
  Render distance is unaffected either way, it is the viewport's own concern rather than the host's.
- `Settings` (default null) is the persisted `IEditorSettingsStore` the settings menu reads and writes. Null
  runs the menu over a session-only `EditorSettings` instead, so an embedder that wants no files on disk
  still gets a working menu, it just forgets the choices on exit. A head wires an `EditorSettingsStore`, the
  same way the landing menu is handed an `IRecentFilesStore`. See Settings menu below.
- `StatusBottomOffset` (default 0) reserves that many points of clearance at the window bottom for a host
  that draws its own bottom chrome (the Showcase's F7-F10 display readout line), shifting the status strip
  and editor body up so the editor never stacks on the host's pixels.
- `GestureRebuildInterval` (default 0.25 seconds) throttles the expensive FULL viewport rebuild while a drag
  or draw gesture is live, so a fast mid-gesture edit stream does not re-mesh the whole streamed world every
  frame. 0 disables the throttle (rebuilds every frame). See Rebuild semantics below.
- `RequestQuit` (default null) is how the editor leaves when it is the bottom scene on the stack (nothing to
  pop back to): the head wires it to its own quit path (a `GameApp3D` subclass calling the protected
  `GameApp.Quit()`), since a scene never touches window APIs directly. Leave it null when the head always
  pushes the editor above a landing scene (see Landing scene and recent files below). A head that pushes the
  editor as its only scene should set it, or the exit dialog's Close leaves an empty stack (a blank screen).

**Push it directly, do not wrap it.** `MapEditorScene` already IS a complete `GameScene` + `IGameScene3D`
(its own `Init` chain mirrors any other room's Init-injection pattern). `GameScene.Manager` is set only by
`SceneManager.Push` (an internal setter inside `KhaozEngine.Game`), so a wrapper `GameScene` that builds a
`MapEditorScene` with `new` and forwards lifecycle calls to it by hand, instead of pushing it, leaves the
inner scene's `Manager` permanently null and its first `Manager!.Input` read throws. The scene also pops
itself off the stack on the Shift+Escape exit chord (see Keys below), so a host needs no wrapper to leave
the editor either. If your game needs extra room-level behaviour beyond the built-in keys, add a thin
**factory** function that builds the options and returns the pushed-ready `MapEditorScene`, and put the
extra key handling in the outer code that owns the `Push`/`Pop` call, not in a scene wrapping this one.
See `KhaozEngine.Showcase/RoomMapEditor.cs` for a worked example (`RoomMapEditor.Create` plus one
`Rooms.Add(("Map editor", () => RoomMapEditor.Create(...)))` line).

## Generate dungeons

Supply a `KhaozEngine.Dungeon.DungeonKitMap` whose ids exist in the game's manifests. The toolbar shows a
**Dungeon** button only when `MapEditorOptions.DungeonKit` is set. `DungeonPreset` is optional and supplies
the settings the focused panel does not edit. Set these before the `sceneManager.Push` call in Quickstart:

```csharp
var kit = new DungeonKitMap();
kit.Map(DungeonPiece.Floor, "dungeon_floor");
kit.Map(DungeonPiece.Wall, "dungeon_wall");
kit.Map(DungeonPiece.DoorFrame, "dungeon_doorframe");
kit.Map(DungeonPiece.StairUp, "dungeon_stair");
kit.Map(DungeonPiece.StairDown, "dungeon_landing");
kit.Map(DungeonPiece.Ceiling, "dungeon_ceiling");
options.DungeonKit = kit;
options.DungeonPreset = new DungeonConfig { RoomCountTarget = 16, CeilingMode = DungeonCeilingMode.Roofed };
```

The modal panel edits the unsigned 64-bit seed, plot origin X/Z, base Y, yaw in degrees, plot width and
depth, room count, floor count, corridor width range, and ceiling mode. It starts with a copy of the game
preset and centres the plot on the viewport's terrain focus when possible. Generate runs one
`GenerateDungeonCommand` through `EditorDocument.Execute`, so the placements, spawns, regions, flatten
feature, and bounds expansion undo and redo together. Cancel changes nothing. Invalid settings, missing
kit ids, duplicate bake ids, and a plot crossing a partially loaded document window leave the map and undo
stack unchanged and show an error. On a windowed tiled map, open the needed tiles or load the whole map
before generating beyond the loaded window.

The same command can be used without the panel when a tool owns an `EditorDocument`:

```csharp
var editor = new EditorDocument(MapDocumentFile.Load(options.DocumentPath));
editor.Execute(new GenerateDungeonCommand(new DungeonConfig(), 42UL, kit,
    new DungeonPlotTransform(100f, 200f, 0f, 0f)));
editor.Undo();
editor.Redo();
```

Pass `loadedWindow` to the command when `editor.Doc` is a partial tiled document. The command refuses a
partial document without that constraint. Redo reapplies the first generated bake, even if the caller
later changes the config or kit map.

The Showcase Map editor room loads its committed dungeon manifest and supplies `DungeonKitMap.Greybox()`,
so its Dungeon button is a ready-made windowed validation path.

## Keys

The viewport uses a pivot-based editor camera. Middle drag orbits around the terrain point captured when the
button is pressed. Shift+middle captures pan instead, and the chosen mode stays fixed until release. A terrain
miss reuses the last pivot or starts 25 metres ahead of the camera. The wheel dollies toward or away from the
pivot between 0.5 and 100000 metres. Hold right mouse to look and use WASD plus E/Q to fly, with Shift to sprint.
While right mouse is held the wheel retunes the fly speed instead of dollying: each notch scales it by 1.2 inside
the 0.5 to 200 settings range, the new value is persisted, and the status strip reports it. Movement keys do
nothing until a right-button press acquires the viewport. Navigation cannot start over editor chrome or while a field or modal owns input, and a captured
gesture suppresses tool pointer input through its release frame. Press unmodified F to frame the current viewport
selection. F does nothing for an empty or outline-only selection and remains text input while a field is focused.

Ctrl+Z undo, Ctrl+Shift+Z or Ctrl+Y redo, Ctrl+S save, Ctrl+R reloads the current document from disk,
Ctrl+D duplicates the current selection (see
Duplicate below), Ctrl+Shift+F freezes the whole zone's procedural scatter into placements (see Freeze
zone below), Delete removes the current selection. R snaps the selected placement to the ground (an
undoable re-move with a null Y, a no-op when nothing placement-shaped is selected or the placement is
already grounded). Ctrl+Up and Ctrl+Down reorder the selected terrain feature or scatter override one step
earlier or later in its list (see Feature apply order below), clamped at the list ends so a boundary press
lands no command. Bare 1..9 recalls a camera bookmark and Shift+1..9 stores one (see Camera bookmarks below). Escape
cancels an in-flight gizmo/draw gesture and returns to Select, and opens the settings menu when there is no
gesture to cancel (see Settings menu below). Those two never collide on one keypress: the scene samples whether
the tool layer would consume this frame's Escape BEFORE the tool step runs, since by the time the shortcut
handler sees the key the gesture is already cancelled and the mode is back to Select, so asking then would let
the same press both cancel a drag and pop the menu open. Every Ctrl chord above also fires on Cmd
(Super): `InputState.IsCommandDown` treats the two as the same modifier, so the Windows/Linux chords work
unmodified on a Mac. Cmd+S, Cmd+R and Cmd+D also suppress camera motion for that frame, since those chords carry
a movement letter. All of them, plus the
bare R hotkey and the bookmark digits, are suppressed while an inspector field, the kit-palette filter, or
the spawn filter holds keyboard focus (`PropertyGrid.HasActiveEditor` ORed with the two filters' own
`IsFocused`, see `MapEditorScene.AnyEditorFocused`), so typing an "R" or a Ctrl-chord letter into a name or a
filter box types instead of firing the shortcut. A `NumberField` mid-edit is its own case: it cancels only
its own typed value on Escape, and the tool's Escape cancel is suppressed for that same press so the two
never double-fire, picking back up on the next press once the field releases focus. A focused `TextRow`,
`ChoiceRow`, or filter has no Escape handling of its own at all, so Escape is simply inert while one of those
holds focus, until a pointer action elsewhere moves focus away. Shift+Escape is the one chord never gated by
focus: it opens the exit dialog (see Exit dialog below) even from inside a focused field, since it is the
one chord a user needs reachable from there. While the dialog is open, every other editor chord, tool pick,
and camera step is suppressed until the dialog is dismissed.
The status strip leads with the active tool name and its `ModeHint` one-liner, then the undo/redo labels
and the exit chord as a standing hint. The toolbar tab bar is mirrored back onto the live controller mode
every frame, so a one-shot draw / bake tool returning to Select on completion (or an Escape cancel)
re-highlights the Select tab on its own, without a tap. A Save button sits at the right end of the toolbar
(after the tab bar), its label showing `Save*` while the document is dirty and plain `Save` once clean, as
an always-visible alternative to Ctrl+S/Cmd+S.

Lines over the status strip say why no window shows a native map. While the newest map is refused the first line gives
the reason, for an animated roof the object and its asset, and stays until a view of the newest map is accepted.
Whatever the game's host throws when it is asked for the map counts as such a refusal. Meanwhile the last accepted view
stays drawn, and every new window asks for the newest map. After a save the next lines say how many roof names of the
map no window can show and what was not checked, until the next save or reload. No bad roof name stops the save.

Ctrl+R and Cmd+R explicitly reload the document from its current path. Reload is refused while the document has
unsaved edits or an inspector or filter field owns keyboard focus. The editor reads and validates a replacement,
builds a replacement viewport, then swaps it into the scene. A read, validation or viewport-build failure leaves
the current document and viewport in place and reports the failure in the status strip. Reload uses the same
whole-document or bounded-window policy as first open. It does not watch the filesystem or poll for changes.
Native viewport replacements use the same `MapEditorOptions.NativeRenderHost`, `DocumentPath`, `NativeStyleId`,
`NativeObserver` and `NativeObserverSpaceId` configuration as the initial viewport.
Reload status text resolves the `mapeditor.reload.done`, `mapeditor.reload.unsaved`,
`mapeditor.reload.focused`, `mapeditor.reload.missing` and `mapeditor.reload.failed` keys through the ambient
catalog, with built-in English fallback text when the host does not provide them.

## Exit dialog

Shift+Escape opens a modal exit dialog (a scene-owned `PopupPanel` using its `FooterButtons`, see the
`KhaozEngine.Gui` README): a dirty document offers **Save and Close** (the default action, fires on Enter) /
**Save** / **Discard** / **Cancel**, a clean document just **Close** / **Cancel** (fires on Enter). Esc or
Cancel dismisses the dialog and returns to the editor with nothing changed. **Save** saves in place and
dismisses the dialog, staying in the editor, only when the save succeeds: a failure leaves the dialog open
with the error in the status strip and the unsaved work intact. **Save and Close** does the same save, then
leaves the editor (see below) only if that save succeeded, so a save failure never quits and never dismisses
the dialog. **Discard** / **Close** leave the editor with no save at all. While the dialog is open it blocks
every other editor chord, tool pick, and camera step (the `PopupPanel` scrim + pointer block), and its own
`HandleKeys` call routes Esc to Cancel and Enter to the default action.

Leaving the editor (`Save and Close` / `Discard` / `Close`) goes through `MapEditorOptions.RequestQuit`: when
the editor is the bottom scene on the stack (nothing beneath it to pop back to) and a quit action is wired,
that runs, otherwise the scene just pops (returning to whatever sits beneath it, for example the landing
scene, see below). A head that pushes `MapEditorScene` as its only scene must set `RequestQuit`, or Close
leaves an empty stack (a blank screen, since a scene never touches window APIs directly).

## Settings menu

Bare Escape, with nothing for the tool layer to cancel, opens a modal settings menu
(`MapEditorSettingsDialog`): a scrim, a centred card and a `PropertyGrid` of live rows over one
`EditorSettings` instance, plus **Reset to defaults** and **Close**. Escape or Close dismisses it, except while
a `NumberField` row holds a live edit, where that row's own Escape cancel takes the press first and the menu
stays open. It sits one gate below the exit dialog in `OnUpdate`, so Shift+Escape still wins when both would
apply and the two never stack. Built on `PropertyGrid` rather than the exit dialog's `PopupPanel` because the
popup has label/value rows plus footer buttons and no interactive row type.

The rows, and what each one drives:

- **View / Render distance** - `Base`, `2x`, `4x`. Runs `RenderDistanceProfile.Scaled(multiplier)` over
  `MapEditorOptions.RenderDistance` and pushes the result at everything that reads a render distance: the
  viewport world (which streams and culls from it), the camera far clip (an independent copy of the same
  number), and the streamed ring itself. The ring is the part that cannot be assigned: `ViewportWorld` bakes
  its streamer config and every prop layer's cull radius when it BUILDS, so a change to a built world drives
  the same rebuild path the Layers panel uses and pays its hitch. A tiled document that opened windowed is the
  one thing this cannot grow live (`EditorWindowRadius` is read at open time), so it says so in the status
  strip rather than under-loading in silence. Editor view only, it never touches the document.
- **Navigation / Fly speed** - world units per second while right mouse owns the viewport, from 0.5 to 200.
  Scrolling while right mouse flies changes the same value. Scrolling outside a fly gesture only dollies.
- **Sky / Sky preset** - `Day` (the default), `Sunset`, `Night`, `Starfield`, via
  `Render3D.EnvironmentPresets`. Picking one resets the sun and lighting sliders to that preset's own values,
  so a pick shows that preset rather than the previous one's sliders carried onto a new palette.
- **Sky / Sun azimuth, Sun elevation** - degrees, clockwise from north and above the horizon. Fed through
  `EnvironmentPresets.SunLightDirection`, so the sun disc, the key light and the water glint move together.
- **Lighting / Key light, Ambient** - multipliers on the preset's own key and ambient colours, 1 being the
  preset value.
- **Ocean / Ocean preset** - `Calm`, `Moderate` (the default), `Rough`, via `Render3D.OceanPresets`, with the
  same pick-resets-the-sliders rule as the sky.
- **Ocean / Swell amplitude, Foam strength** - overrides on top of the ocean preset.
- **Ocean / Surf** - off by default. On, the editor builds a `WaterBathymetry` depth field from this
  document's own terrain and water level over the document bounds and hands it to the water renderer, so waves
  shoal and break along the shoreline. It is rebuilt only when the terrain field instance or the water level
  changes (a world rebuild hands out a new field), which is why it is off by default: the fill costs one pass
  over the document bounds and is not worth paying unless the shoreline is what is being authored.

Everything above is view preference, not document state, so two operators can prefer different horizons and
skies over the same world. Every row writes straight into the settings instance and fires the change hook, so
a change takes effect on the next frame and is persisted immediately rather than on close. The sky, lighting
and ocean rows are inert when `MapEditorOptions.DriveEnvironment` is false.

`MapEditorOptions.Settings` is where persistence comes from. `EditorSettingsStore` rides the engine settings
seam (`ISettingsStorage`) on its own `editor-settings.json`, so it never collides with a game's
`settings.json` or with the editor's own recents file, and writes through the coalesced persistence queue so a
run of slider frames collapses to one file write. Construct it with an already-built `ISettingsStorage` (the
testable shape) or with a publisher / app-name pair, which builds a publisher-rooted `GameStorage` internally
so the preferences land beside the game's own app data. `Flush()` drains any pending write and a head calls it
once during its own quit flushing, exactly like `IRecentFilesStore.Flush`. Loading always runs
`EditorSettings.Sanitize()`, so a hand-edited, truncated or version-skewed file can only ever produce a duller
editor and never a crash or a black viewport: an unknown enum falls back to its default preset, a non-finite
number falls back to the value that preset itself carries, the render-distance multiplier snaps to the nearest
offered tier, and everything else clamps.

```csharp
var options = new MapEditorOptions
{
    // ...
    Settings = new EditorSettingsStore("MyPublisher", "MyGame"),
};
```

## Landing scene and recent files

`MapEditorLandingScene` is a turn-key entry menu a per-game head pushes as the BOTTOM scene on its
`SceneManager`, so an editor pushed on top of it later pops back to the menu instead of leaving the app with
nothing to show. It draws a title, a New Map row (a name field plus a Create button), an Open Recent list
(one button per recent path, most-recent first, a missing file's button greyed but still clickable so a tap
prunes it instead of erroring), an Open Map section below Open Recent for maps the head knows about that
are not (yet) in Open Recent (see Open Map below), and a Quit button. It is 2D-only chrome (no
`IGameScene3D`) and runs headless: every action (`TryCreateMap`/`CreateMapNamed`, `ActivateRecent`,
`ActivateDiscovered`, `RequestQuitLanding`) is reachable directly, with no live viewport required.

```csharp
var landingOptions = new MapEditorLandingOptions
{
    Title = LocalizedText.Raw("My Game Editor"),
    CreateMap = name => CreateMapDocument(name),         // head owns file IO, returns the new path or null
    OpenEditor = path => BuildMapEditorScene(path),       // head assembles a fully-initialized MapEditorScene
    Recent = new EditorRecentFiles("MyStudio", "MyGame"), // rides GameStorage under the publisher/app pair
    DiscoverMaps = () => Directory.GetFiles(mapsDir, "*.map.json"), // head owns file IO, picks the directory
    RequestQuit = () => app.Quit(),
};
sceneManager.Push(new MapEditorLandingScene().Init(whiteTexture, dpiFont, landingOptions));
```

- `CreateMap` (`Func<string, string?>`) receives the validated, trimmed name (non-empty, no path
  separators, the scene checks both before calling it) and returns the created document's path, or null on
  failure (the scene shows an inline note and pushes nothing). On success the scene touches the recent-files
  store and pushes the built editor.
- `OpenEditor` (`Func<string, GameScene>`) builds the fully-initialized `MapEditorScene` for a path (Scene3D,
  manifests, registry, all head concerns). The landing scene only `Push`es the result and stays underneath
  it, so the editor's own exit dialog pops back to this menu (see Exit dialog above).
- `Recent` (`IRecentFilesStore`, nullable) backs the Open Recent list. Null renders an empty list.
- `DiscoverMaps` (`Func<IReadOnlyList<string>>?`) backs the Open Map section: the head returns the map
  document paths it knows about, since the head owns file IO and picks which directories it looks in, the
  same seam as `CreateMap` and `OpenEditor`. The engine never traverses a directory itself. Null renders no
  Open Map section at all, byte-identical to a head that has not adopted it. See Open Map below.
- `RequestQuit` mirrors `MapEditorOptions.RequestQuit`: null leaves the Quit button an inline no-op note
  instead of touching window APIs directly.

**Open Map.** The section sits below Open Recent and above the status note and Quit: Open Recent is the
most-recently-used fast lane whose entries keep stable positions, Open Map is the variable-length remainder.
A path already tracked by `Recent` is filtered out of Open Map (the same ordinal identity rule
`IRecentFilesStore.Touch`/`Remove` use), so a map renders exactly once and migrates from Open Map into Open
Recent the first time it is opened. The returned paths are deduplicated (ordinal), blank entries dropped, and
sorted by file name `OrdinalIgnoreCase` with the full path `Ordinal` as tiebreak: filesystem enumeration
order is not stable across platforms or launches, both comparisons are culture-independent so the order
cannot shift with the machine's locale, and the pair is a total order so two maps sharing a file name in
different directories keep a fixed relative position. Open Recent and Open Map share a clipped
`ScrollablePanel` region. The title, New Map row, status note, and Quit button stay fixed while every returned
map remains reachable by wheel or drag scrolling, including when both lists are full at 1280x720. A drag or
wheel movement consumes the active pointer gesture, so releasing over a row after scrolling cannot open it. A
fresh tap after scrolling still opens the selected map.

A discovered path whose file is gone greys with the same missing-file style as a stale recent entry, and
clicking it re-queries the head and leaves a note instead of pushing: there is no store to prune (the head
owns the directory), so the re-query is the prune, and a recent entry pruned for being missing also triggers
a re-query so it does not reappear greyed under Open Map. `DiscoverMaps` is called on scene enter and again
on the re-expose edge (this scene becomes the top of the stack again after a pushed editor pops), so a map
created or deleted outside the editor shows up with no restart needed. It is deliberately not called every
frame, unlike the Recent list's own per-frame diff (self-heals below), since this is head file IO rather
than a cheap in-memory compare. A non-null hook returning nothing still renders the label plus a "No other
maps found" placeholder row, so the layout does not jump as maps migrate into Open Recent. Each row reuses
the Open Recent button machinery: `FriendlyLabel` (the file name) for the display text, the full path as
identity, and the same `Touch` + `OpenEditor` push `ActivateRecent` performs, through a new internal
`ActivateDiscovered(path)`.

`IRecentFilesStore` is the seam (`Paths`, `Touch`, `Remove`, `Flush`): `Paths` is the most-recent-first list a
test or a fake can substitute, `Touch`/`Remove` mutate it (ordinal, case-sensitive dedup), and `Flush` drains
any coalesced pending write so the on-disk file is current before shutdown. `EditorRecentFiles` is the
canonical implementation, riding the engine's `ISettingsStorage` seam under its own `editor-recents.json`
file name (`EditorRecentFiles.FileName`, distinct from a game's own `settings.json`), capped at
`EditorRecentFiles.MaxPaths` (10) entries. Construct it either from an already-built `ISettingsStorage`
(the testable shape, optionally passing the `IPersistenceQueue` it writes through so `Flush` can drain it),
or with a `(publisher, appName)` pair, which builds and owns a `GameStorage` internally (following
`AppDataPaths`' `<os-base>/<publisher>/<appName>/` layout) so `Flush` always has a queue to drain. A head
that owns the `GameStorage` overload should call `Flush()` itself during its own quit/shutdown, since a scene
never touches persistence directly. `RecentFilesRecord` is the plain `Paths` list the JSON file round-trips.

The landing scene self-heals if the store changes while it is not the one driving the actions (for example a
future Save-As pushed from the editor scene on top): it re-diffs the store's live paths every driven frame
and rebuilds its button list on a mismatch, so the Open Recent list never goes stale.

## Duplicate

Ctrl+D (Cmd+D on a Mac) duplicates the current selection through `EditorToolController.DuplicateSelection()`,
mirroring the `DeleteSelection` dispatcher's shape across all ten selectable kinds (placement, spawn, player
spawn, feature, exclusion, scatter override, region, biome band, scatter layer, companion layer). Each
duplicate is a deep clone with a fresh, unique identity, added through that kind's own `Add` command and
immediately sealed as its own undo step, then selected: a placement, spawn, or player spawn gets a fresh id
off the same `placement-N` / `spawn-N` / `player-N` generated-name scheme a freshly placed element already
uses, not a name derived from the source id. A named feature, exclusion, or scatter override gets a
uniquified `<name>-copy`/`-copy-2` suffix while an unnamed one stays unnamed (index-keyed, no collision to
dodge). A region always takes a fresh generated name, the same as a freshly drawn one, and a scatter or
companion layer gets `<name>-copy` uniquified the same way. Every kind that carries a position (placement,
spawn, player spawn, feature, exclusion, scatter override, region) offsets its clone by +2/+2 world units on
X/Z so it never lands exactly on top of its source. A biome band, a scatter layer, and a companion layer
have no position: a biome band clones verbatim (it has no name either), while a scatter or companion layer
still takes the uniquified `<name>-copy` name described above.

`DuplicateSelection()` returns a `DuplicateResult?` (the duplicated kind plus its fresh id/name/index), or
null when nothing was duplicated: an empty selection, the Terrain singleton (nothing to clone), or a custom
feature type `FeatureGeometry.Translated` does not know how to offset. Both no-op cases stay silent in the
controller itself, the same as `DeleteSelection`'s own default branch. `MapEditorScene`'s Ctrl+D handler is
what surfaces a status-strip note for the two skip cases ("Nothing to duplicate: Terrain is the document
singleton." / "Cannot duplicate this feature type."), telling a real skip apart from an ordinary empty
selection. `KhaozEngine.MapEdit.Tool`'s `element_duplicate` MCP verb reuses this exact same clone and
unique-identity logic (see the `ke-mapedit` README), so a GUI-driven and an MCP-driven duplicate can never
drift apart.

## Camera bookmarks

Shift+1 through Shift+9 stores the editor camera's current pose (`Position`/`Yaw`/`Pitch`) into that numbered
slot, overwriting whatever was there. A bare 1 through 9 recalls a previously stored slot, snapping the
camera straight back to it. Both are session-only (nothing persists across an editor close/reopen this
round, see the design ledger for the deferred persistence follow-up), and the status strip confirms every
store/recall, or reports an empty slot when a bare digit hits a slot never stored this session. Both are
gated below `MapEditorScene.AnyEditorFocused` like every other chord, so typing a digit into a name or filter
field never fires a bookmark. Cmd+S and Cmd+D carry a WASD letter, but movement keys affect the camera only
while a right-button navigation gesture owns the viewport. The camera's aspect-ratio upkeep still runs every
frame, so a resize during a held modifier is never missed.

## Kit palette

The bottom-left panel is a filter box over a collapsible, category-grouped `TreeView`. A kit id's category is
`AssetEntry.Category` when the manifest declares one, else the declaring manifest's own file-name stem with a
trailing `.manifest` suffix stripped (`props.manifest.json` falls back to `props`), first-manifest-wins on a
duplicate id across manifests (`ViewportWorld.KindCategories`). `MapEditorScene.BuildPaletteSource` groups the
map once, on enter, into a twice-sorted source (categories ordinal, kit ids ordinal within each), and the live
tree rebuilds only when the filter box text changes, never every frame. Typing in the filter narrows leaves
case-insensitively, hides a category left with no matches, and forces every surviving category open. Clearing
the filter restores each category's remembered expand/collapse state instead of resetting it.

The panel is tool-scoped, hosting at most one of three pickers: the `PlacePlacement` tool shows the kit
palette, the `PlaceSpawn` tool swaps the same region to a flat, filtered spawn-archetype list instead (no
categories, since the archetypes are a flat game-supplied list from `MapEditorOptions.SpawnArchetypes`), and
the `EditFeature` tool swaps it again to a flat, unfiltered list of the registry's feature types
(`MapDocRegistry.FeatureTypes`, in registration order - no filter box, since the registered set is small and
static). Every other tool shows no panel at all and the outline reflows over the freed space, taking the
whole left column. Selecting a palette leaf sets `EditorToolController.PlaceKind`, selecting a spawn-list
leaf sets `SpawnArchetype`, selecting a feature-list leaf sets `PlaceFeatureType`, and tapping a category row
itself changes neither. The spawn-archetype list carries one extra, pinned leaf above every archetype: "player
spawn". Selecting it sets `EditorToolController.PlacingPlayerSpawn` instead of an archetype, so the next click
places a player start rather than an NPC spawn (see Player spawns below).

## Player spawns

A player spawn (`MapPlayerSpawn`) is a stable-id, position-plus-yaw start marker with no archetype: unlike an
NPC spawn, which game code interprets by `ArchetypeId`, which start a game actually uses at runtime is game
code's own concern, so the editor only authors the marker. `ViewportWorld.SubmitSpawnBillboards` draws each
one as a green marker disc (enabled) or the same grey a disabled NPC spawn uses (disabled), the one color
distinguishing it from an NPC spawn's blue at a glance. It picks and drags exactly like an NPC spawn: the same
fixed 1.5-tall, 1.0-wide pick box (`EditorPicking`), the same `GizmoAffordance.Marker` translate-XZ gizmo
(rotate/scale are not offered, matching NPC spawns), and the same body-drag-past-threshold path any gizmo
target gets.

Placing one goes through the pinned "player spawn" palette leaf above (Kit palette): a click in `PlaceSpawn`
mode with it selected auto-names the new spawn `player-N` (the smallest unused suffix) and executes
`AddPlayerSpawnCommand`, which absorbs an immediately-following same-id `MovePlayerSpawnCommand` (`TryMerge`)
so a place-then-drag-into-position gesture is one undo step. The outline's "Player Spawns" category
(`RebuildOutline`) lists one node per spawn, labeled with the id and a trailing "(disabled)" while off,
mirroring how the NPC "Spawns" category labels its nodes with the archetype. The inspector
(`BuildPlayerSpawnInspector`) groups Identity (an inline-rename Name row, `RenamePlayerSpawnCommand`,
rejecting a blank, unchanged, or colliding id before it touches the document) and Transform (X/Z through
`MovePlayerSpawnCommand`, Yaw in raw radians through `SetPlayerSpawnYawCommand`, both same-id merges
coalescing a scrub into one undo step) and State (an Enabled `BoolRow` through
`SetPlayerSpawnEnabledCommand`, plus the standard Visible row). Delete routes through
`RemovePlayerSpawnCommand`, restoring the removed spawn at its original list index on undo. Player spawn ids
are unique only within the `playerSpawns` section (an NPC spawn and a player spawn may share the same string
id with no collision), per `KhaozEngine.MapDoc`.

## Inspector look and feel

Every inspector row now carries a real hover tooltip: each `MapEditorScene.Add*Row` helper passes a
`description` (`LocalizedText`) explaining what the field does (terrain scalars describe their visual effect,
biome band fields explain the open-edge toggle, scatter/companion fields explain the weighted-kind syntax
and the `HostKinds` empty-means-all rule, exclusion/region rows explain targeting, and so on). The scene
builds one lazy `Tooltip` (`DrawInspectorTooltip`, the `PatchNotesView` precedent: built after a `UiViewport`
exists, since `Tooltip`'s fonts are fixed at construction and must track a DPI rebake) and draws it after the
chrome pass, escaping the grid's own scissor, anchored to `PropertyGrid.RowLabelBounds` of the currently
`HoveredRow`, showing immediately with no delay.

Every inspector is broken into named `HeaderRow` groups instead of one flat row list: Terrain gets Water /
Noise / World, a biome band gets Range / Shape, a scatter layer gets Identity / Placement / Scale / Rules, a
companion layer gets Identity / Host / Output / Shape, an exclusion or region gets Identity / Shape (plus
Targeting for exclusions), a scatter override gets Identity / State / Shape / Scatter (a DensityMultiplier
scalar and a Kinds substitution list, the same "id:weight" text convention as the scatter-layer rule rows,
empty Kinds meaning null) / Layers (the same All-layers + per-layer targeting rows the exclusion uses),
and a placement / spawn / player spawn gets Identity / Transform / State. The
empty-selection Layers panel groups its own rows the same way (Groups, then Scatter Layers). The shape editor
(`AddShapeRows`, shared by exclusions, scatter overrides, regions, and terrain features) sits under a "Shape" group header but
its own disc/rect selector row is labeled "Kind", not "Shape" - the group name and the row label are
deliberately distinct so neither reads as a duplicate of the other.

The editor now runs `GuiStyle.Modern` throughout: `PropertyGrid.EditorStyle` and every `TreeView.Style`
(outline, kit palette, spawn list, feature list) are constructed with it, so every inspector row's inner
widget and every tree's selection highlight pick up its rounded corners, gradient, and glow. The toolbar,
outline, inspector, and status-strip chrome panels draw through `SpriteBatch.DrawRounded` at
`GuiStyle.Modern.CornerRadius` instead of a flat fill, against a slightly lifted dark palette (colors are not
pinned exact in tests, only that they stay dark and the rounded-fill call shape is used). The inspector
column is also noticeably wider: `MapEditorScene.ComputeLayout` splits the old single `PanelWidth` into
`OutlinePanelWidth` (260 points, left column: outline + kit palette, unchanged) and `InspectorPanelWidth`
(340 points, right column, up from 260), flush against the window's right edge independent of the outline
width, giving the wider companion/scatter-layer rows and their group headers room to breathe.

## Viewport overlays

Exclusions, scatter overrides, regions, and terrain-feature markers are otherwise-invisible authoring
shapes, so with `MapEditorOptions.ShowOverlays` (default true) the viewport draws them as translucent
ground fills: exclusions red, scatter overrides orange, regions blue, and a small amber marker disc at
each terrain feature's center, with the selected element brightened. They render through the `Scene3D`
debug-fill pass, which runs depth-disabled after post, so the overlays composite always-on-top of the
terrain for authoring visibility rather than depth-testing against it. `MapEditorScene.ComputeOverlayDrawList`
is the pure, headless-tested doc-to-draw step, and only the per-entry GPU submission lives in `DrawOverlays`.
Set `ShowOverlays` false to hide the lot.

## Shape and feature editing

The exclusion, scatter override, and region inspectors show the shape as live-editable rows, not a
read-only summary: `MapEditorScene.AddShapeRows` adds a `ChoiceRow` (kind: `disc` / `rect`) plus one
`FloatRow` per parameter (disc gets CenterX/CenterZ/Radius, rect gets MinX/MinZ/MaxX/MaxZ), each writing a
clone of the live `MapShapeDoc` with one field changed through
`EditExclusionShapeCommand`/`EditScatterOverrideShapeCommand`/`EditRegionShapeCommand`, whose
same-index/name `TryMerge` coalesces a scrub into one undo step. Switching the kind ChoiceRow converts the
shape center-preservingly (`MapEditorScene.ConvertShape`): a disc becomes the square of side `2r` around its
center, a rect becomes the disc centered on the rect with half its longer extent as the radius. A polygon
shape is read-only v1 (kind + point count, no conversion in or out). A kind conversion (or an undo/redo of
one) is caught by `MapEditorScene.SyncShapeInspector`, which rebuilds the inspector's row set the next chrome
step so disc rows swap to rect rows and back.

Exclusions, scatter overrides, regions, and terrain features are also draggable through the transform gizmo
once selected (`EditorToolController.TryGizmoTarget`/`RestrictHandle`, shared geometry helpers
`ShapeGeometry`/`FeatureGeometry`): translate XZ moves the shape/feature center and the scale handle
resizes its primary radius (a lake or flatten's `Radius`, a rim's `InnerRadius`/`OuterRadius` scaled
together, a ridge's `Width`). A ridge or a rim with at least one pass also draws a yaw ring
(`GizmoAffordance.MoveScaleRotate`): dragging it rotates the ridge's stored direction, or offsets every one
of the rim's pass angles together by the same delta, tracking the cursor around the ring the same way the
placement gizmo's ring does. A lake, a flatten, a passless rim, and the disc/rect shapes (exclusion, scatter
override, or region) carry no orientation to show, so they keep the plain translate XZ + scale handle set
with no ring at all, and none of these draw the placement gizmo's unusable +Y arrow either way. The drag
snapshots the pre-drag shape/feature on grab and rewrites it from that fixed start each frame, routed
through the same `Edit*ShapeCommand`/`EditFeatureCommand` merge as an inspector scrub, so a whole drag
coalesces into one undo step.

Any selected gizmo target also arms a body drag, not just placements and spawns: pressing anywhere on the
object itself, away from every gizmo handle, and moving the pointer past
`EditorToolController.BodyDragThreshold` (6 screen-space units, matching the outline tree's own row-drag
threshold) drags it in XZ through the same translate-XZ path the gizmo's arrows use, starting from the
press-time ground point (a placement or spawn moves via `MovePlacementCommand`/`MoveSpawnCommand`, a feature,
exclusion, scatter override, or region translates through the same command its gizmo arrows already use). A
release below the threshold is a plain tap: the selection the press already made stands, and no history
entry lands. The gizmo handles themselves are unaffected. A press that lands on a handle still grabs that
handle exactly as before.

**Overlay picking.** In `Select` mode, a ray that hits only the terrain (no placement or spawn) falls back
to `OverlayPicking.Pick`, a containment test over the otherwise-invisible authoring shapes: a feature marker
(a disc of `OverlayPicking.FeatureMarkerRadius` at its center, matching the drawn overlay marker) beats an
exclusion beats a scatter override beats a region, even when the point also lies inside a lower-priority
shape, with a nearest-shape-center tiebreak within one category for overlapping same-category shapes. The
scatter override sits between exclusion and region because it is rarer and usually larger than an
exclusion (so the more specific exclusion wins where they overlap) yet more specific than a broad gameplay
region (so the override wins over the region it sits inside). This is what makes exclusions, scatter
overrides, regions, and feature markers selectable with the mouse instead of only through the outline tree.
The region leg runs on `MapRuntime.BuildRegions(doc).RegionAt(x, z, filter)` (`KhaozEngine.MapDoc`), the
same resolver a game uses at run time, so editor picking and gameplay cannot disagree about which region a
point is in.

**Feature placement.** `EditorToolMode.EditFeature` click-places a default-parameterized feature of
`EditorToolController.PlaceFeatureType` (list-selected from the bottom-left panel, see Kit palette above) at
the terrain hit (`FeatureGeometry.CreateDefault`: a lake r10 d3, a flatten r10 target-height-at-click, a
ridge through the point, or a rim centered there), executes `AddFeatureCommand`, selects the new feature, and
one-shots back to `Select` so the next click picks it rather than placing another. A `PlaceFeatureType`
outside the registry's four built-ins has no editor default, so a click with such a type selected consumes
the click but places nothing. `Delete` on a selected feature routes through `RemoveFeatureCommand`.

## Terrain sculpt

`EditorToolMode.SculptTerrain` (the Sculpt toolbar tab) sculpts the document's authored height deltas
(`MapDocument.TerrainOverrides`, the sculpt layer added in map format v2) with a brush. A press-drag-release
stroke is one undo step: each frame's dab picks the terrain point under the cursor
(`EditorPicking.PickTerrain`, the same ground raycast the place tools use) and applies the brush, and the dabs
coalesce into a single `TerrainSculptStrokeCommand` via `TryMerge`, exactly like the transform-gizmo drag.

The viewport previews the live brush with a terrain-following outer footprint, a dashed guide at the
half-strength falloff, and a centre cross whose world size follows camera distance so it remains readable in
screen space. A nearby label names both the operation and its Hover, Active, or Unavailable state. Operation
colour reinforces that label instead of carrying the meaning alone. The geometry uses the same field, pick,
radius, paintable bounds, and applied terrain-chunk residency as the stroke. It clips at paintable document
bounds and omits segments over unloaded or non-finite terrain. A missed or unloaded target shows Unavailable
without presenting a valid footprint.

The feedback hides over editor chrome and the View panel, under exit or settings modals, while navigation owns
the pointer, and outside sculpt mode. Terrain Only keeps sculpt feedback visible while hiding unrelated markers.
The overlay uses one fixed caller-owned 130-line buffer. Its outer footprint has 64 samples, its falloff guide
has 64 samples, and the centre marker has two lines.

The inspector shows the brush parameters while the tool is active (`BuildSculptInspector`), editing the
controller directly (they are tool settings, not document edits, so they carry no undo gesture):

- **Brush** (`EditorToolController.Brush`, a `SculptBrush`): `Raise` / `Lower` add or remove height, `Smooth`
  blends each delta toward its 3x3 neighbourhood mean (over the delta field, so it softens sculpted features
  without fighting the procedural base), `Flatten` blends the surface toward the height under the first press,
  `SetHeight` blends toward the **Set height** value.
- **Radius** (`BrushRadius`, world units) is the disc footprint; the falloff (`TerrainSculptBrush.Falloff`, a
  smoothstep) is 1 at the centre and eases to 0 at the rim.
- **Strength** (`BrushStrength`) is meters per stroke-second for raise/lower and a per-second blend rate for the
  toward-a-target brushes, so a stroke builds up while held and is deterministic given its dab sequence.

The brush math (`TerrainSculptBrush.ComputeDab`) and the stroke command are GPU-free and headless-tested. The
footprint is clamped (`SculptBounds`) to the cells of tiles that lie wholly within the document bounds, so the
brush never creates a tile the validating writer refuses (a consequence is a dead strip up to one tile wide on
a non-tile-aligned edge). The stroke command reports a bounded `DirtyRegion` over its footprint, so the
viewport re-meshes only the chunks the stroke touched (`ViewportWorld.PartialRebuild`) rather than the whole
world. Undo restores every touched tile exactly, removing tiles the stroke created and dropping a layer it
created back to null.

`TerrainSculptTiles.BuildTileDeltas` groups a dab's per-cell writes into tiles (prior/final capture, dab-bounds
footprint): a public helper both this tool's `ApplyDab` and the `ke-mapedit` `sculpt_apply`/`sculpt_flatten_region`
MCP verbs call, so the GUI and MCP surfaces build tiles identically. `TerrainSculptRegion` is the headless
region-scale sculpt core the MCP verbs ride: `ComputeFlattenRegion` sets every cell in a rect to an exact
target height with no falloff (unlike a brush dab), and `SelectClearTiles` picks the tiles a clear touches
(a whole layer, or only the tiles intersecting an optional rect). `TerrainSculptClearCommand` is the
undoable clear command (`SculptTileClear` captures a removed tile's prior grid), dropping the layer back to
null once emptied, the same convention `TerrainSculptStrokeCommand` uses for a layer it created. See the
`KhaozEngine.MapEdit.Tool` README's "sculpt" verbs for the MCP surface, and
`docs/design/TERRAIN-SCULPT-LAYER-DESIGN.md` for the full design.

## Feature apply order

Terrain features fold in list order: `MapRuntime.BuildField` runs each feature's height modifier on the
height the prior feature produced, so where two features cover the same ground the LAST one in the list
wins the overlap (a lake and a flatten over the same clearing, say). Reordering is how the author picks the
winner between overlapping features. Ctrl+Up and Ctrl+Down (`MapEditorScene.ReorderSelectedElement`) move
the selected feature one step earlier or later through `ReorderFeatureCommand`, clamped at the list ends (a
press at a boundary lands no command). The move is its own inverse (`Revert` is `Apply` with the endpoints
swapped) and it never coalesces, so each reorder is its own undo step. The feature inspector's read-only
"Apply order N of M (last wins overlap)" row (`MapEditorScene.FeatureOrderText`) polls the feature's live
1-based fold position and the total count, so it tracks reorders and undo/redo live. Reordering is
`AffectsWorld` (it changes the folded terrain shape), triggering the same streamed-world rebuild as any
other terrain-feature edit (see Rebuild semantics below).

Undo/redo of a reorder does not re-follow the feature (v1): the selection is a bare index string, so an
undo leaves the selection on the same index, which may then address a different feature. Ctrl+Up/Ctrl+Down
itself re-selects the moved feature's new index, which is what keeps the selection glued to it during
ordinary use.

Dragging a feature row in the outline tree is the mouse-driven equivalent of Ctrl+Up/Ctrl+Down: the
`TreeView` drag-and-drop gesture (`OnReordered`, same-parent only) fires the same `ReorderFeatureCommand`
through `MapEditorScene.OnOutlineReordered` and re-selects the dropped index, exactly like the keyboard
path. Exclusion rows are also drag-reorderable in the outline, through `ReorderExclusionCommand`, but
exclusions combine as a pure set union (see `KhaozEngine.MapDoc`), so their list order never changes what
scatter is masked. It is `AffectsWorld` false, unlike the feature reorder, so dragging an exclusion row
never triggers a streamed-world rebuild. Scatter override rows reorder on both paths as well, but their
order genuinely matters: the FIRST matching override wins a patch of ground, so `ReorderSelectedElement`
dispatches a selected override to `ReorderScatterOverrideCommand` (Ctrl+Up/Ctrl+Down), the outline drag
fires the same command through `OnOutlineReordered`, and both are `AffectsWorld` true (a reorder rebuilds
the streamed world). Exclusions are deliberately left off the Ctrl+Up/Ctrl+Down chord for that reason:
their order is meaningless, so only the drag exposes it (for a stable authored layout). Only Feature,
Exclusion, and ScatterOverride rows can arm a drag at all: `MapEditorScene.OutlineNodeIsReorderable` is
wired as the outline's `TreeView.CanReorder`, so every other row (Placements, Spawns, Regions, Terrain,
Biomes, Scatter Layers, Companion Layers, and the category headers and add-actions) is rejected at the
press-origin gate before it grabs, showing no insertion line and firing no `OnReordered` at all, rather
than arming and being rejected as a no-op after the drop. `OnOutlineReordered`'s own kind check stays as
the safety net behind the gate. Wheel-scrolling the outline while a drag is armed is supported: the drop
geometry resolves against the live scroll position each frame, so a long outline can scroll mid-drag
instead of freezing.

A per-element hide follows the moved, deleted, or renamed element automatically, driven by an
`IVisibilityEffect` the reorder, remove, and rename commands carry (`VisibilityOp` describing a
reorder / remove / rename). `EditorDocument` raises `CommandApplied` / `CommandRedone` / `CommandUndone`
around each mutation (before `DocumentChanged`), and `MapEditorScene` subscribes once: a forward op runs
`RemapIndex` / `RemoveIndex` / `RenameKey` on execute and redo, and its inverse (`RemapIndex` with swapped
endpoints, `InsertIndex`, `RenameKey` with swapped keys) runs on undo. So a hide survives undo and redo of a
reorder, delete, or rename, and a rename moves the hide with the key leaving no orphan under the old one.
This is the single source of hide maintenance: the reorder / delete call sites no longer remap inline (the
old `EditorToolController.OnIndexRemoved` callback is gone), so a single reorder remaps exactly once. The one
residual: a deleted element's own hide is dropped and not restored on undo (it was never part of the
reversible document), an accepted view-only limit.

## Visibility

`EditorVisibility` is editor-session view state, not part of the document: it gates whole
`VisibilityGroup`s (`Placements`, `Spawns`, `Water`, `Exclusions`, `ScatterOverrides`, `Regions`,
`FeatureMarkers`, `PlayerSpawns`), the `OtherProps`, `Trees`, and `Rocks` prop categories, named scatter
layers, and individual elements. None of it is saved or undoable. A group or element toggle
writes straight to `EditorVisibility`, never through `EditorDocument.Execute`, so hiding something never
dirties the document (no leading `*` in the status strip) and never lands an undo step.

The toolbar's persistent **View** button opens a floating `EditorViewPanel` without replacing the selection
or sculpt inspector. Its **Authored props** switch gates all authored placements independently of the prop
category and named scatter-layer choices. Its **Terrain Only** switch temporarily masks every non-terrain choice. Turning it off
restores the underlying group, category, layer, and per-element choices, including choices edited while the
mask was active. **Show All** clears every hide choice and exits Terrain Only. The panel uses localized
`StringId` labels for fixed UI text and raw labels only for authored layer names.

`MapEditorOptions.ResolvePropCategory` can explicitly classify each kit identity. When it is null, manifest
entries whose authored `AssetEntry.Category` is `tree` or `trees` classify as `Trees`, and `rock` or `rocks`
classify as `Rocks`. Every other kit is `OtherProps`. The palette-only manifest file-name fallback in
`ViewportWorld.KindCategories` never classifies a kit.

**Layers panel.** The empty-selection inspector (`MapEditorScene.BuildLayersInspector`) is the Layers
panel: one `BoolRow` per `VisibilityGroup` (raw dev-tool labels, `FeatureMarkers` reads "Feature markers",
`ScatterOverrides` reads "Scatter overrides", `PlayerSpawns` reads "Player spawns"),
a **Rendering** section holding the "Textured props" `BoolRow` bound to `MapEditorOptions.TexturedProps`,
then one `BoolRow` per named scatter layer in the open document. A group or scatter-layer toggle only gates
draws and picks, with no terrain, scatter, companion, or mesh rebuild. The "Textured props" toggle still calls
`ViewportWorld.Rebuild` (`RebuildWorldForVisibility`), since mesh form is read at prop-mesh load time. Flipping
"Textured props" reloads every manifest entry's mesh through `PropLoader.LoadPropAuto` under the new
setting. Because `Rebuild` now retains the cached kit meshes and splat material
by default (see Rebuild semantics below), the "Textured props" toggle calls `ViewportWorld.InvalidateKitMeshes`
first (`MapEditorScene.InvalidateViewportKitMeshes`) so the follow-up rebuild reloads every mesh in its new
form instead of serving the stale cached one. The panel rebuilds on every selection change, so it always
tracks the document's live scatter-layer set. `Water` has no matching selection kind or per-element hide:
its toggle turns the single water-plane draw on or off outright.

**Per-element hide.** Every placement, spawn, feature, exclusion, scatter override, and region inspector
carries a "Visible" `BoolRow` (`MapEditorScene.AddVisibleRow`) bound to that one element's hidden flag, independent
of its group. A renamable element's row is polled through the same live-key closure the Name row uses
(`AddNameRow`'s returned getter), so it keeps toggling the right key across a rename.

**Hidden but still selectable in the outline.** A hidden element is neither drawn nor pickable from the
viewport: `EditorPicking.Pick` and `OverlayPicking.Pick` both take an optional visibility filter, wired to
`EditorToolController.IsVisible` (which the scene points at `EditorVisibility.IsElementVisible`), that skips
it. A hidden prop category (Trees, Rocks) filters placements through a second, kit-keyed filter,
`EditorToolController.PlacementKindVisible`, which the pick reads from the placement it already holds. A third,
position-keyed filter, `EditorToolController.PlacementDrawnAt`, skips a placement the viewport does not draw
(see Rebuild semantics below), except the current selection. All three filters run once per element inside the
pick loop, so each must be constant-time. A filter that searches the
document per call makes one click quadratic: that cost about 510 ms per click on a 17,281-placement island
before the kit-keyed filter replaced an id lookup. But a hidden element stays exactly where it was in the outline tree, since the outline is rebuilt straight from the
document and visibility never touches the document. Selecting it from the outline still opens its
inspector, Visible row included, so hiding something never blocks un-hiding it.

`ViewportPick_StaysLinearAcrossALargeAuthoredDocument` checks 200 and 20,000 placements without a clock.
It compares document reads and the maximum `MapPlacement.LookupReads` delta on any one placement during
one pick. Lookup-key reads (`Id`, `Kind`, `X`, `Z`) expose repeated scans even through a captured document or a
different collection holding the same placements. The fixture seeds the viewport's CPU pick state with
a real synchronous streamer, so the drawn-here filter runs past its built-state guard. GPU construction
and drawing are outside this headless test.

## Selection sync

Picking an object in the viewport (or anywhere else the selection changes: an outline tap, a
`RunOutlineAction` select-on-add) also highlights and scrolls to the matching row in the outline tree, so
the tree always shows what is actually selected instead of drifting out of sync with the viewport.
`MapEditorScene.SyncOutlineSelection` resolves the live `EditorSelection` to its `TreeNode` via
`TreeView.FindByTag` (matching on `OutlineRef` kind/id value equality, so a new `SelectionKind` gets this for
free the day its outline nodes start carrying an `OutlineRef` tag), sets `TreeView.Selected` to it, and calls
`TreeView.ScrollTo` to bring it into view. A placement resolves through `PlacementOutline.Resolve` instead (see
Placement groups below), which answers with the kit group row while that group is collapsed. It runs from `OnSelectionChanged` (a viewport pick or an outline
tap) and again at the end of every `RebuildOutline`, since a rebuild replaces every `TreeNode` wholesale and
would otherwise orphan the previous highlight against a node no longer reachable from `Roots` - this is what
fixes the highlight dropping on every document edit. An outline-originated selection resolves back to the
same node it already set, so the re-set and `ScrollTo` are harmless no-ops, not a feedback loop.

### Placement groups

The Placements branch holds one row per kit id, labelled with its count ("grass (5524)"), and the placements of
that kit sit beneath it labelled by id. `PlacementOutline` builds it. A baked scatter leaves thousands of rows of a
few kits in the document, and a flat list buried every other outline category. Groups sort by kit id. A group of
more than `PlacementOutline.AutoExpandLimit` (12) rows starts collapsed and a smaller hand-placed one starts open.
A toggle away from that default is remembered across the rebuild every document edit triggers, while a group left
at its default keeps following its size. Picking a placement whose group is collapsed highlights the group row
and leaves it collapsed, so a viewport click never unrolls thousands of rows. A tap anywhere on a group row
toggles it, not only its caret, and leaves the selection alone.

Mid-rename, the highlight stays glued to the row being renamed: each keystroke executes a rename command
that rebuilds the outline before the actual re-select onto the new key fires (that re-select is deferred
until the Name row loses focus, see Renaming above), so `SyncOutlineSelection` resolves against the pending
new key instead of the stale `EditorSelection.Id` for the rest of that frame, keeping the highlight on the
row live as the operator types.

## The headless core

GPU-free and fully unit-tested:

- `EditorDocument` holds the open `MapDocument` plus editor state (dirty tracking, selection, world-rebuild
  signalling) and is the mutation choke point: every edit routes through `Execute`.
- `EditorHistory` is the engine's first undo/redo command stack, with gesture coalescing (a drag collapses
  to one undo step).
- `EditorCommands` are the reversible edits over the document model (placements, spawns, player spawns,
  exclusions, scatter overrides, regions, terrain features, terrain globals). Commands are the only mutation
  path, so undo is total by construction. `EditTerrainCommand` carries all seven terrain-wide scalars as
  nullable fields (WaterLevel, Seed, BiomeBlend, GentleFrequency, GentleAmplitude, DetailFrequency,
  DetailOctaves): a caller passes only the fields it is changing, each field merges independently on a
  same-command follow-up (a scrub coalesces into one undo step per field, not per command), and the
  `MutationService` seed-only special case collapsed into this one widened command. `ReorderFeatureCommand`
  and `ReorderScatterOverrideCommand` move a terrain feature or a scatter override within its list (see
  Feature apply order above). Neither coalesces, so each reorder is its own undo step.
  `SetSpawnArchetypeCommand` and `SetPlayerSpawnYawCommand` make an NPC spawn's archetype id and a player
  spawn's yaw both undoable and dirty-marking through the same free-typed-row, same-id-merge pattern the
  rename rows use (an earlier gap left NPC archetype retyping outside the command stack, fixed alongside the
  new player-spawn command family).
- `EditorVisibility` is the GPU-free, headless-tested editor-session view state described in Visibility
  above: visibility groups, scatter-layer toggles, and per-element hides. It never touches the document, so
  visibility carries no dirty flag and no undo/redo of its own.
- `BakeRegionCommand` freezes a scatter layer's procedural output over a rect region into authored
  placements (tagged `baked`, explicit Y) plus a covering exclusion, so a designer can hand-edit props that
  were procedural. It captures the generated placements on first apply and reuses them on redo, so an
  undo/redo cycle is byte-identical.
- `FreezeZoneCommand` is the terminal whole-zone freeze: it bakes every scatter layer AND every companion
  layer across the document bounds into authored placements (`baked-<source>-N` ids, explicit frozen Y,
  tagged `baked` plus the source layer name) and removes all scatter layers, companion layers, exclusions,
  and scatter overrides, leaving a placements-only document with no procedural generation left to exclude
  against. Where `BakeRegionCommand` freezes one layer over one rect and keeps the layer alive behind a
  covering exclusion, this is the terminal form, converting a hybrid procedural document into a fully
  authored one. One undoable command, captured once on first apply and replayed verbatim on redo, gated by
  a static `HasWork` check so a document already placements-only never lands a phantom undo entry. See
  Freeze zone below.
- `TerrainSculptStrokeCommand` is one undoable sculpt stroke: each frame's brush dab is a stroke command the
  on-stack one absorbs via `TryMerge`, keeping every touched tile's earliest pre-stroke grid and latest final
  grid, so the whole press-drag-release gesture is one undo entry. Undo restores each tile exactly, removes
  tiles the stroke created, and drops a stroke-created layer back to null (byte-identical to no sculpting). It
  reports a bounded `DirtyRegion` so only the touched chunks re-mesh. The brush math (`TerrainSculptBrush`) and
  the footprint clamp (`SculptBounds`) that feed it are pure and headless-tested. See Terrain sculpt above.
- `TerrainSculptClearCommand` is the undoable counterpart for a sculpt clear (the `ke-mapedit` `sculpt_clear`
  verb): it removes the tiles it was built with (`SculptTileClear`, a tile coordinate plus its captured prior
  grid) and drops the layer back to null once emptied; undo restores each removed tile's prior grid, recreating
  the layer if the clear nulled it. See Terrain sculpt above.
- `EditorToolController` is the GPU-free per-frame policy: it reads a plain `EditorFrameInput` (pick ray +
  pointer/keyboard edges) and emits commands. Select mode picks (a press either grabs a gizmo handle or, past
  `BodyDragThreshold` on the object's own body, arms a body drag on the same translate-XZ path) and drives
  the transform-gizmo drag (coalesced into one undo step, sealed on release). The place modes place on the
  press (a ground-snapped Add) and keep tracking the ground point while the pointer stays held, so the whole
  press-hold-release gesture coalesces into that one Add's undo step. The draw modes rubber-band a disc
  (drag) or rect (shift-drag) into an exclusion, a scatter override, or an auto-named region. The
  bake mode drags a rect on the ground and bakes the `BakeLayer` scatter over it. The four draw tools
  (draw-exclusion, draw-scatter-override, draw-region, bake-region) are one shot: a completed gesture (the
  release that emits the command) falls back to Select automatically, so the next click picks the shape
  rather than starting another.
  An abandoned gesture (Escape, a mode switch, or a degenerate sub-threshold click that emits nothing) keeps
  the tool armed. `EditorToolController.ModeHint` returns a one-line description of the active tool, folding in
  `PlaceKind` / `SpawnArchetype`, which the scene renders in the status strip.

`MapEditorScene` is the turn-key scene a per-game head pushes: it wires the streamed `ViewportWorld`, a fly
camera, the `EditorToolController`, and the Gui chrome (toolbar tab bar, tree outline, property-grid
inspector, kit palette, status strip) with the undo/redo/save hotkeys. The GPU work sits behind build /
teardown / rebuild seams, so the lifecycle, update ordering, and save-failure handling stay
headless-testable. Developer-only tooling, so the editor UI is `LocalizationExempt`.

## The command stack and gesture sealing

Every mutation goes through `EditorDocument.Execute(IEditorCommand)`, which applies the command, pushes it
on `EditorHistory`, and raises `DocumentChanged`. A command that returns true from `TryMerge` on a
same-target follow-up (drag, scrub, successive rotate/scale) collapses into the command already on top of
the undo stack instead of pushing a second step, so a whole drag or a slider scrub is one undo, not one per
frame.

`EditorDocument.SealGesture()` (delegating to `EditorHistory.SealGesture()`) raises a merge barrier: the
NEXT `Execute` always starts a fresh undo step, even if it targets the same object as the command before
the seal. `MapEditorScene`/`EditorToolController` call it at every natural gesture boundary: pointer
release after a gizmo drag or a place/draw click, a tool-mode switch (`EditorToolController.Mode`'s setter
seals before changing tools), Escape (cancels the in-flight gesture and seals), and `MarkSaved` (a save is
always a gesture boundary, so a later same-gesture edit can never merge into the just-saved command and
hide itself from `IsDirty`). Undo and Redo also raise the barrier themselves, so an edit right after an
undo never re-merges into the command that was just reverted. Call `SealGesture()` yourself after any
custom multi-frame gesture you drive through `EditorDocument.Execute` directly, or a drag-like edit will
keep coalescing into later, unrelated edits of the same object.

Every `FloatRow` the inspector builds goes through a single `AddFloatRow` helper that wires
`FloatRow.GestureEnded` (a pass-through of `NumberField.GestureEnded`, firing once a scrub that moved the
field's value releases, or a typed edit commits) to `SealGesture`. So the SAME field's scrub still coalesces
into one undo step (unchanged, `EditTerrainCommand.TryMerge` merges ANY two terrain edits within one
gesture), but scrubbing one field then a DIFFERENT one back to back - e.g. `WaterLevel` then `BiomeBlend` -
now seals between them and lands as two separate undo steps instead of silently merging into one just
because no explicit tool-level boundary (a mode switch, a pointer release elsewhere) happened to fall
between the two drags.

## Native document transactions

For a document with `ResolverIdentity`, bind an immutable verified `MapAssetClosure` with
`EditorDocument.BindNativeAssets` before editing. Direct `EditorHistory` users bind with
`BindNativeAssets(document, assets)`. Binding validates the complete native document without marking it
dirty. Missing or mismatched closures refuse edits. Loading assets is the host's responsibility.

Native add, remove, move, rotate, scale, label and remap commands prepare a detached candidate and validate
it before publication. The `MapDocument` object stays the same. Rejections preserve command retry state,
history, allocator, dirty state, effects and notifications. The shared transaction seam publishes only
the patch payloads, surface declarations and placement state named by its typed `MapNativeWriteSet`.
Unwritten payloads and collections keep their object identity. Partial documents, including surfaces-only
windows, refuse before closure checks or command preparation. Validation checks local or bound native
validity, patch payloads, seams and corner owners over a complete surface view. Surface writes and record
or space changes also validate space coverage. `EditorDocument.LastNativeEffects` reports the last
accepted execute, undo or redo, including invalidation flags and affected patch and dependency IDs.
Placement commands use the same seam with `PlacementsOnly`. Their effects diff placements by ID before and
after: an add, a removal, or a change of position, yaw, scale, asset, support binding or numeric ID. A host binds
`INativePlacementBounds` next to the closure with `BindNativeAssets(assets, placementBounds)`, beside the released
`BindNativeAssets(assets)`, which binds none, and such an edit then reports `Physics`, `Nav` and `Residency` with the
changed placements' collider and envelope bounds before and after. Without a binding, on the closure-free direct
`Apply` and `Revert` paths, or when the provider marks either side unknown, it reports those flags with `Unbounded`
and no bounds. The provider never refuses an edit. An edit with no such change, or whose changed placements have no
collider and no selection volume, reports `Placements` only. The editor takes no physics reference, and ke-mapedit
supplies the provider.
Providers may additionally set `NativePlacementExtent.SpatialBounds` to conservative installed geometry bounds.
The effects keep their tight reports in `OldBounds` and `NewBounds`, and carry conservative extents in
`OldSpatialBounds` and `NewSpatialBounds` for Physics, Nav and Residency. Existing providers use the reported
bounds for both quantities. Unknown geometry keeps the same `Unbounded` behavior.
Commands outside this native document transaction protocol are refused on opted-in documents.
Analytic documents keep their existing command behavior.
Direct placement `Apply` and `Revert` check document-local native validity only, without asset membership.

`TerrainEditCommand(MapTerrainEdit)`, new in 20.30.0, uses the same transaction seam for native terrain
edits. It captures exact before and after patch and surface-ref snapshots of the accepted write set.
Undo and redo replay those snapshots, restoring corner owners, topology records, surface-ref order and
semantic identity without rerunning smoothing or conversion. Undo reports digest and owner changes from
new to old. Its `MapNativeWriteSet.OwnerChanges` includes only dependent patches present after undo,
matching forward preparation. Undoing a patch addition reports no owner changes for that removed patch.
A rejected preparation never captures command state. Both modes validate the published
surfaces, including space coverage. Direct terrain `Apply` and `Revert` check document-local validity
only, while bound editor transactions also check the asset closure. `EditorDocument.LastNativeEffects`
reports the accepted terrain execute, undo or redo. Bound terrain edits report old and new resolved poses for
placements the edit reseats, in the direction applied by the command. `MutationService.TerrainApply(edit)` runs this same
command under the service session lock and returns `MapTerrainMutationResult` with identical document
bytes and effects text. These are programmatic APIs. Terrain MCP verbs are deferred to R10.

`WaterEditCommand(MapWaterEdit)`, new in 20.32.0, uses the same atomic transaction seam for resolver-2 documents.
`MapUpsertWaterBody`, `MapRemoveWaterBody`, `MapUpsertWaterMedium`, `MapRemoveWaterMedium` and `MapSetBoundedWater`
prepare detached water sets. Undo and redo restore accepted snapshots and effects rather than recomputing edits.
Every publication with water validates the complete set's containment, and bound transactions check its render
materials against the asset closure. Rejections preserve history, retry state, dirty state and notifications.
Body and medium edits name affected `WaterBodyIds` and report `Medium`, `Residency` and `Nav` invalidation.
A changed render material also reports `Material`. A bounded-mode change reports `Medium` with `Unbounded`.
These are programmatic commands. Water brushes and inspector controls remain with R9.

The service lifecycle, new in 20.30.0, routes resolver identity `(1, 2)` through
`NativeDocumentService.SessionOptionsV2` and `MapResolverV2` over captured authored surfaces at every
open, window replacement, save, validate, summary, conversion and retile. Resolver identity `(1, 1)`
keeps `SessionOptions` and analytic support. Unknown identities or mismatched resolver options refuse
before resource reads. See the MapEdit.Tool README for both session build identities.

The scene reports expected native edit refusals in its status strip across tool frames, shortcuts and
inspector widgets. Rejected actions keep committed document/history and selection, cancel transient
controller gestures and discard rejected inspector drafts after widget dispatch. Camera and view-only
controls remain available. Unexpected programming failures still propagate. This does not load or bind assets.

`AllocateNativePlacementCommand(placement, allocateNumericId)` allocates once on acceptance. Undo and
delete retain the high-water mark, redo restores the accepted ID, and a new branch allocates above the
mark. Use `false` when numeric identity is omitted or explicitly supplied. `AddPlacementCommand` allocates
when its native input has no numeric ID and reserves explicitly supplied IDs. GUI and service duplication
copy native asset metadata and ordered tags, with fresh identities. Undoing allocation can therefore leave
an otherwise empty history dirty. `MarkSaved` acknowledges both the history position and the watermark.

For native placements `RenamePlacementCommand` and the inspector edit `DisplayName`, leaving selection
and both identities unchanged. `SetPlacementLabelCommand` names that behavior explicitly.
`RemapPlacementIdCommand` is the separate stable-ID operation. Its reference visitor visits only typed
placement references, including unpacked binding inventories, transfers, precise owner frames and light
owners. Tags and asset/resource IDs are never rewritten.

Format-9 native commands use the effective resource policy `kemap/effective-resources/1` and query policy 2.
Their complete bound validation includes support, paint, room coverage and water before publication. Native
GUI closure/bounds binding, prefab mode and pointer/key acceptance remain R9 and #1349 work.

`PrefabEditCommand(MapPrefabEdit)` and `InteriorEditCommand(MapInteriorEdit)` prepare pure edits against the
closure bound to `EditorHistory`. Fresh commands need no constructor capture. Direct `Apply` or `Revert`
without a closure refuses before preparation. Accepted undo and redo restore captured roots, child IDs,
storeys and frames, retaining the numeric high-water mark and dormant reservations.

`MarkerEditCommand(MapMarkerEdit)` is the one standalone marker command that the GUI inspector and the tool session
invoke. It prepares `MapMarkerEdits` against the bound closure through the same accepted before/after state as the
prefab commands, so a refusal or retry consumes no history. It publishes the building intent, plus a marker frame or
transfer only when a removal changed it. Its effects are the shared marker diff. A metadata edit carries its marker
ID and any rename row with no bounds or invalidation, and a spatial edit adds both point boxes with Residency only.
The generic resource combination keeps these narrow effects. `AffectsWorld` is false, since markers never change the
terrain field. Inspector widgets and the native editor host remain R9 work.

`AdoptSpawnsCommand(choices)` publishes `BuildingIntent` and both legacy spawn lists atomically as one history entry.
Its choices are the exhaustive `MapMarkerAdoption` choices. It captures accepted before and after documents, so undo
restores the exact legacy records and redo restores the same destination IDs and height modes. Failed preparation or
publication consumes no command state. Marker effects use the same complete before/after diff as other native commands.

These two commands are the editor's marker seams for consumers. A host injects its own role vocabulary through
`MapMarkerConsumerOptions`, spawns from `MapMarkerRegistry.Enabled`, validates and keys persistence on `All`, and
never relies on an engine role. `MarkerVillageWorkflowTests` drives the invented marker village through these commands, the shared tool
services and the MCP verbs with identical documents, effects and history at every step, including a duplicate-name
refusal, a local replace override, prefab moves at yaw 0.371 and scales 0.8 and 1.2, unpack, adoption, undo, redo and
save and reopen. The full GUI host, marker inspectors and windowed native editing remain R9 work.

Legacy native spawn commands refuse with `MapDocumentRefusal.EditorLegacySpawnEditProtected`, `DocumentId`,
`ResolverVersion`, `Operation` and an owned `SourceIds` snapshot in spawn then player-spawn order. Resolver (1, 1)
requires resolver adoption through `MapResolverAdoption.ConvertToAuthoredSupport` first. Existing `marker_set`,
`marker_remove`, `spawns_adopt` and resolver-adoption guidance stays in the status text. Analytic
spawn commands retain their released behavior. Native transactions compare canonical legacy-list bytes during
staging and again as the first publication step, including undo and redo. Only the adoption command can obtain a
permit for its exact captured transition. Generic snapshots and a `LegacySpawns` write-set flag cannot obtain one.
The tool session checks before hooks and checkpoints, and refuses callback list changes after staging, including
in-place edits to shared records and edits to an unshared callback list.

In the GUI, spawn billboards, spawn pick boxes and spawn focus share one height source, `SpawnBillboards`. An analytic
document, and a resolver (1, 1) native one, stand each marker on the terrain field with the released billboard lift
1.0 and focus lift 0.75. A resolver-2 native document reads its unadopted legacy spawns on the caller's
`LegacySpawnSurfaceId` through `NativeMarkerReadouts`, which samples the shared seat query over one effective
snapshot of the accepted whole document. The snapshot is built on first use and dropped after every edit, undo,
redo and reload, never per billboard. A legacy spawn whose sample is not Supported is not drawn, cannot be picked
and does not take focus. The frame carries a developer diagnostic naming the spawn and `spawns_adopt`, and F says
the same in the status strip. Without `MarkerOptions` and `MarkerAssets`, or on a windowed native document, the
readouts are unavailable with a diagnostic and nothing falls back to the terrain field. Windowed native editing
and the complete native GUI host remain R9 work.

Native publication has two internal modes. Focused commands project their named write sets before
validation, so unlisted edits cannot leak or satisfy dependencies. Complete snapshot commands clone and
validate every semantic root and publish the captured document with its matching closure. Both stage
without changing the live document or accepting command state. Publication precedes acceptance, closure
rebinding and prepared history adoption. Partial documents refuse either mode. Complete undo retains
removed instance inventories and retired transfers without recreating live standalone owners.
Detached publication snapshots clone mutable roots structurally and share immutable payload members.
They accept complete tiled worlds beyond the monolithic surface embedding envelope.

An edit encodes no authored ground that it leaves alone, with the exceptions at the end. The surface set of an
edited document keeps the digests of its patches, each with a copy of the content that it was computed from, and
every copy of the set shares them. An answer is given only after that copy was compared, so a patch that was changed
in place or replaced is encoded again. Opening or binding a document encodes each patch once. A patch that is not in
the map, such as a removed one or one of a refused import, is forgotten a few edits later. Refused edits count too.
A document that is not edited keeps none of this. Three things are still encoded by every command that reads them:
ground with a pose of its own, the surfaces of prefabs, and the ground under the plants that a command works out
again.

`PrefabAssetEditCommand(edit, beforeAssets, afterAssets)` switches an immutable prefab version using
`MapUpdatePrefabAsset`. Its first preparation receives both captured closures. Accepted undo and redo
restore their matching roots and closures without looking up ambient files.

`MapPrefabLocalSession(asset, assets, authoringContext, parentSpace)` edits a detached native document.
Its `Document` property returns a detached snapshot whose transfer bindings map stable local keys to
command document IDs. A captured referring instance supplies the detached placement and export origin,
so explicit parents remain valid at far sites and under free yaw/scale. Export returns asset-local values
through the existing wide extraction path. Existing placement, `TerrainEditCommand` and `WaterEditCommand` commands run
through `Apply`, `Undo` and `Redo`. `Export` captures current definitions and precise frames under the
same local keys. Materialized support and light rows retain their original resource pins, local scopes
and empty suppression edges. Removing an owner removes its exported row. Undo restores captured
values rather than regenerating children from the resource bytes. `Cancel` changes no world or file.

Local authoring retains the full captured map except the chosen source's own children. World roof
groups omit that source's room memberships in the detached context, while keeping foreign rooms and
the same group identity. The exported prefab retains its World group reference, and the open map's
group membership stays unchanged. Ordinary foreign topology dependencies still require their full
authored closure.

`PrefabVillageWorkflowTests` exercises whole-building moves, keyed overrides, unpack reservations,
nullable-Y support ownership, undo/redo, immutable version updates and save/reload on the invented
village. The same commands serve `PrefabService`, `MutationService` and the prefab/interior MCP
adapters. Local water, paint and marker changes remain detached until one accepted publication.
Paint changes add Material and Residency invalidation with bounds from captured clipped target
polygons. The authored paint height never supplies physical faces or an effects extent.
Real MCP calls also prove typed mutation responses and atomic Room/prism creation. The
[MapDoc handoff table](../KhaozEngine.MapDoc/README.md#public-synthetic-village-acceptance) names the
remaining GUI, rendering and broader wire proofs.

The history staging seam prepares command acceptance, stack capacity and gesture adoption before an
outer publisher runs. The publisher validates and publishes first, then accepts the prepared history
movement. Callback snapshots delegate to the complete-snapshot command and capture every semantic
root. Failed outer publication leaves both stacks and command retry state unchanged. Owner-removal commands that
reach marker seating retain `MapDocumentRefusal.MarkerSupportUnresolved`, `MarkerId` and typed `SupportStatus`.
Callback edits can fail earlier in space-coverage validation. Its aggregate forwards the first typed
finding's reason and identifiers and retains the ordered `Findings` snapshot.

When a session callback's final detached candidate differs from its command's staged snapshot, the session
restages that candidate as one complete snapshot under the command's label. This includes edits made before
or after staging outside the write set, whose members may not share storage with the staged snapshot.
Final validation, effects and history therefore describe the same state. A callback with no additional
edits keeps the command's own staged effects and history entry. The session refuses publication and
lifecycle changes only while the callback is executing. After acceptance, `NativeEdited` handlers may save
or perform other lifecycle operations. Nested native mutation remains refused until the outer mutation returns.

Unpacked placement commands preserve binary64 pose components outside the explicit edit intent. Moves
replace XZ and supplied Y, rotations replace yaw, scales replace scale, and label edits retain the pose.
Missing Y retains authored support seating. Floor changes consume that dependency using precise XZ and
capture the reseated registry and attachment descriptors. Gesture merging captures the final validated
resource state, so one undo returns to the original state and redo restores the final accepted state.
Invalidations include pre/post resolved leaves, aliases, attachment surfaces and shared-frame lights,
with tight reports and conservative spatial bounds. Changed support or prism geometry invalidates Physics,
Nav and Residency independently of the owner's shape. Changed lights or markers invalidate Residency.
Unknown resource bounds carry the matching spatial reset. Mesh-only owners without changed spatial
resources remain placement-only. Unknown geometry reports `Unbounded` and does not prevent repair or deletion. MapEditor still has no physics package reference.

## Native foliage commands and acceptance

`FoliageEditCommand(MapFoliageEdit)` runs pure layer, density, brush and removal proposals through one accepted native
history step. It shares public `MapDocumentEditFinalizer` with pure consumers and late callbacks. Standalone remap,
publication, undo and redo preserve the foliage root and conditional write flag. Captured contexts and command stamps
survive preparation and acceptance, with stale sides rebuilt before publication. `MapNativeEditEffects.FoliageChunks`
and `FoliageLayers` are separate cosmetic effects. Layer entry presence invalidates every batch even with equal stored
digests. `MapFoliageEffects.Describe` returns `MapFoliageEffectSet(Chunks, Layers)`.

Policy definition changes need `PreviewPolicyChange` and publish alone, since the token binds the exact candidate.
A tool dry run for a new layer refuses. All refusals leave document, history, dirty state and identity unchanged.
`foliage_get` previews one accepted complete snapshot through a cached context, invalidated by native publication or
snapshot/closure replacement. Returned metadata, bytes and nested pose/material values are detached or immutable.

| Evidence | Accepted headless seam |
| --- | --- |
| `FoliageAcceptanceWorkflowTests.StackedDomains_WireEditsInvalidateOnlyTheirOwnLayer` | OA9 stacked domains through shared history and real MCP |
| `FoliageDependentWireTests.DocumentFinalizer_PureEditorWireEffectsAgree` | Pure, editor and wire effects agree |
| `NativeFoliagePublicationTests.LateCallbackFoliage_PublishesOneSnapshotEffectsAndRedo` | Late callback atomic completion and replay |
| `FoliageToolTests.FiveFoliageVerbs_MakeExactInventory101` | Five verbs in the exact 101-tool inventory |
| `FoliageWireTests.FoliageWire_ContainsEveryByteQuaternionAndMatrixComponent` | Actual generated CPU pose survives the wire |

The [MapDoc contract](../KhaozEngine.MapDoc/README.md#native-foliage-consumer-contract) consolidates payload/storage limits,
compatibility, full-request support, refusal, effects, immutable padded R8 handoff and platform evidence.
[ke-mapedit](../KhaozEngine.MapEdit.Tool/README.md#foliage) owns exact parameter/result shapes. Neither proof certifies
pixels or windowed input. R8a supplies the windowed context, immutable closure/completeness, residency/upload
and native drawing. R8b owns the interior-cut adapter [#1474](https://github.com/APKiwiOrg/KhaozEngine/issues/1474) and R8/G3 appearance. R9 owns interactive
painting and the space-footprint authoring decision after presence removes floor cells
([#1516](https://github.com/APKiwiOrg/KhaozEngine/issues/1516)). R10 owns full verb parity and the native placement ID
rename wire verb. R11/G2 owns actual import/source acceptance.

## Rebuild semantics

`EditorCommand.AffectsWorld` (internal) classifies each command: terrain features (add, edit, remove, and
reorder via `ReorderFeatureCommand`), terrain globals (the water level, `EditTerrainCommand`), scatter
exclusions, scatter overrides (add, edit, remove, AND reorder via `ReorderScatterOverrideCommand`, unlike an
exclusion reorder), and bake-region are `true` (they change terrain shape or scatter inputs). A rename-only
edit (`RenameScatterOverrideCommand`) is `false`, since a name change affects neither shape nor lookup
order. An exclusion reorder (`ReorderExclusionCommand`) is also `false`, since exclusions combine as a set
union with no order dependency (see Feature apply order above), the one place a reorder command does NOT
match its sibling add/edit/remove commands' `AffectsWorld` value. Placement/spawn/region edits are `false`
(spawns and regions draw outside the streamed sink, and placements reach it through their own incremental
layer path, below, so neither needs a world rebuild). `EditorDocument` sets
`WorldRebuildPending` whenever an executed, undone, or redone command's `AffectsWorld` is true.

Visibility switches do not enter any rebuild path. `ViewportWorld.BuildPropLayers` keeps every scatter and
companion layer resident and carries the host scatter-layer identity into its `PropLayer`. At draw time the
sink filters retained batches by layer and kit identity. The same effective category predicate gates authored
placement drawing, picking, and the selected placement gizmo. Picking also follows the streamed draw: a placement
counts as pickable only when the viewport draws it, meaning its chunk is resident in the gameplay ring and it lies
within `RenderDistance.PropDrawRadius` of the camera the last frame drew from (`ViewportWorld.IsPlacementDrawnAt`,
wired to `EditorToolController.PlacementDrawnAt`). A click on visible terrain therefore never selects an
undrawn placement behind it. The current placement selection stays pickable, since the viewport always draws it.
See Visibility above.

**Authored placements stream through the sink.** `ViewportWorld.BuildSinkLayers` appends one live
`PropLayer.PlacementLayer` after the scatter and companion layers, backed by `AuthoredPlacementLayer` (an
`IPlacementSource` over the document) and render-only (`colliders: false`). Authored placements therefore get
the same chunk residency and `RenderDistance.PropDrawRadius` cull as scatter, driven by the editor camera: a
placement outside the gameplay ring (four 60 m chunks around the camera at every render-distance setting) is
not drawn, and it appears once its chunk streams in. The viewport no longer submits a whole-document
`DrawProps` list every frame.

Each built-in command declares whether it can change authored placements. Commands implemented by another assembly
take the conservative dirty path. Execute, undo and redo of a placement-changing command mark the layer dirty.
Other built-in document edits, including exclusions and terrain fields, skip the placement diff. A field rebuild
still invalidates the layer against the replacement field so ground-snapped placements move to the new height. The
next `ViewportWorld.Draw` diffs dirty placements against the set the layer last published, keyed by
stable id, and refreshes only the loaded chunks whose placements changed (one chunk for a rotate, scale, add or
delete, two for a move across a chunk edge). The refresh is props-only
(`TerrainStreamer.RefreshPlacements`): the sink re-queries the placement layer for that chunk and republishes
its prop instances, and the chunk's terrain mesh is never rebuilt. Execute, undo and redo all take this path,
so an edit shows on the next frame. An idle frame costs a few compares and allocates nothing. The selected
placement is kept out of the layer and drawn directly with the highlight tint, so a gizmo drag touches no
chunk. A selection change moves only the old and new selected placements between the layer and the highlight
draw, keeping each chunk's document order, and refreshes at most the two chunks they sit in. It skips the diff
over the document, but the first selection after a document change builds an id-to-index map, which is one O(n)
pass that allocates. Later selections until the next document change cost tens of microseconds. A per-element hide
leaves the layer through the diff. The **Authored props** switch, Terrain Only and prop categories gate the
layer through the sink's draw filter without a refresh, and the diff is deferred while the group is hidden.

A rebuild reads the document as it stands, and mid-edit that can be invalid: `ViewportWorld`'s prop-layer
build refuses a companion layer whose host scatter layer is absent with `MapDocumentException` and
`ReferenceMissing`. `DocumentId` names the document, `LayerId` the companion, `EntityId` the missing host,
and `FieldPath` is `CompanionLayers.HostLayer`. `CheckWorldRebuild` runs inside `OnUpdate`, so it catches that rather than letting it escape the
frame and take the editor down. The message goes to the status strip, the world already on screen stays up
(neither seam swaps anything before it has built), and the pending flag is consumed, so a document that
stays invalid does not throw once a frame. The next edit marks it pending again and the world catches up as
soon as the document is valid. Save-time validation is unchanged and still rejects the same document.

The water level is `AffectsWorld` because scatter honours it (underwater candidates skip), so a change must
rebuild the streamed world. The water SURFACE itself is separate: `ViewportWorld.Draw` submits one
`Scene3D.DrawWater` plane per frame, centred on the CAMERA in XZ at `Terrain.WaterLevel` with a half-extent
of `MapEditorOptions.RenderDistance.OceanHalfExtent` (`ViewportWorld.BuildWaterPlane`), not the document
bounds. A document-sized plane on a map smaller than the far clip would put its own rim inside the frustum,
reading as a rectangular slab of sea with a visible lip, so the plane follows the camera instead and its rim
always sits past the far clip while staying within the streamed terrain's far field (see the
`RenderDistanceProfile` coherence rules in the `KhaozEngine.Terrain` README). It is always submitted (no
"skip when dry" guard): the water pass is depth-tested against the terrain and its shore-fade drives the
alpha to zero at the waterline, so a level below all terrain renders nothing at negligible cost. Deriving the
plane live means the surface tracks a water-level edit, or a camera move, immediately, ahead of the scatter
rebuild. The terrain root in the outline (a `SelectionKind.Terrain` node) selects into an inspector with
all seven terrain scalars editable
(`BuildTerrainInspector`: WaterLevel, Seed, BiomeBlend, GentleFrequency, GentleAmplitude, DetailFrequency,
DetailOctaves, with Seed and DetailOctaves scrubbed as whole steps and rounded to an int on write), plus a read-only Biomes
count. Biome bands themselves are edited via the Biomes outline category, not the terrain inspector, see
Procedural setup editing below.

`MapEditorScene.OnUpdate` runs, in order, `UpdateCamera` -> `UpdateTools` -> `UpdateChrome` ->
`CheckWorldRebuild` -> `UpdateStreaming`. `CheckWorldRebuild` dispatches a pending edit to one of four paths,
cheapest first:

- **Props only** (`ViewportWorld.RefreshLayerProps`), for a batch that changed captured scatter configs and left
  the terrain field alone (`EditorDocument.PendingFieldChange` false). Exclusion and scatter-override shape edits
  re-serve the loaded chunks their bounded region overlaps. Scatter-layer and companion-layer value edits plus an
  override reorder re-serve the whole loaded set. Both forms hand the sink the document's rebuilt layer list,
  require `Scene3DChunkSink.KeepsLayerShape`, and call `TerrainStreamer.RefreshProps`. The field is not rebuilt, no
  terrain is re-meshed and no authored placement is re-snapped.
- **Bounded re-mesh** (`ViewportWorld.PartialRebuild`), for any other bounded batch: features, sculpt strokes,
  and a batch that mixes one of those with an exclusion or override edit. It swaps the field, refreshes the
  captured configs when the batch needs it, and re-meshes the chunks the region overlaps.
- **All loaded re-mesh** (`ViewportWorld.RefreshLoaded`), for terrain scalars, biome bands and a field-neutral
  layer edit whose replacement does not keep the sink's layer shape. It refreshes the field and captured configs,
  then re-meshes every loaded chunk.
- **Full** (`ViewportWorld.Rebuild`), for layer-count and other topology changes.

A bounded path refreshes only some chunks, so every chunk outside its region keeps the placement arrays, prop
clusters and HLOD handles it has, indexed by layer. The bounded props path and whole-loaded props path therefore
take a new layer list only when it differs from the sink's current one in nothing but its generation configs
(`Scene3DChunkSink.KeepsLayerShape`): the same count, kinds, companion hosts, HLOD, meshes, radii and identity.
They decline anything else, touching nothing: a declined bounded props refresh falls back to the bounded
re-mesh, a declined whole-loaded props refresh falls back to the all-loaded re-mesh, and a declined bounded
re-mesh falls back to the full rebuild. The commands
make the other half of the guarantee: an exclusion or override command pads its shape bounds with the document's
largest scatter jitter, because a candidate belongs to the chunk of its un-jittered cell centre while the shape
test reads its jittered position. After every drag frame and after the drag ends, every loaded chunk therefore
shows exactly what a full rebuild would. The full path tears down the sink + streamer, then
rebuilds wholesale from the document (keeping the cached kit meshes and the splat material so a full rebuild
does not re-decode every prop glTF from disk), then calls `EditorDocument.AcknowledgeWorldRebuild()`. The
full path is throttled while a drag or draw gesture is live (`EditorToolController.IsDragging` / `IsDrawing`):
it runs at most once per `MapEditorOptions.GestureRebuildInterval` seconds (default 0.25, 0 disables the
throttle), with `WorldRebuildPending` left untouched on a throttled frame so the very next check after the
gesture ends always performs the final full rebuild. The props-only, bounded and all-loaded paths are never
throttled. Adding or removing a scatter or companion layer still changes topology and takes the full path.

**Same-frame inspector rebuild.** A terrain-feature parameter scrub lands through the `PropertyGrid`
inspector, which is polled inside `UpdateChrome`, now BEFORE `CheckWorldRebuild` in the per-frame order (moved
there to fix a one-frame lag the editor used to have: chrome used to run after the rebuild check, so an
inspector edit's `WorldRebuildPending` flip landed one frame too late for that frame's rebuild). So when the
inspector's `FloatRow` setter calls `EditorDocument.Execute(new EditFeatureCommand(...))`, the streamed world
rebuilds (or partial-rebuilds) the SAME frame, same as a gizmo-driven drag (`UpdateTools`, which runs even
earlier still). Placement/spawn drags never trigger a rebuild either way (`AffectsWorld` is always false: a
spawn draws outside the streamed sink, and the dragged placement is the selected one, which the authored
placement layer serves outside the sink), and neither do region drags (game-interpreted, also `AffectsWorld`
false).

## Bake-region

`EditorToolMode.BakeRegion` drags a rect on the ground. On release, `EditorToolController` executes a
`BakeRegionCommand(region, layer, registry)` for `EditorToolController.BakeLayer` (defaults to the
document's first scatter layer, null when the document has none, in which case the drag is a no-op). Like the
draw tools it is one shot: a committed bake returns the tool to Select.
`BakeRegionCommand.Apply` runs `PropScatter.Generate` against the document-built field and scatter config
for that layer over the rect, converts each generated placement to an authored `MapPlacement` (a
document-unique `baked-<layer>-N` id, the scatter kit id, the frozen ground Y so a later re-snap cannot
drift it, and a `baked` tag), and adds a matching rect exclusion scoped to that one layer so the frozen
props are never re-scattered on top of themselves. The generated placement list and exclusion are captured
on the FIRST `Apply` and replayed verbatim on every redo (never regenerated), so an Apply/Revert/Apply
cycle is byte-identical even though `PropScatter` is otherwise deterministic only against a fixed field.

## Freeze zone

Ctrl+Shift+F (Cmd+Shift+F on a Mac) runs `EditorToolController.FreezeZone()`
(`MapEditorScene.FreezeZoneChord`, `MapEditorScene.Shortcuts.cs`). A chord rather than a tool mode: unlike
the draw and bake tools, freezing has no gesture to arm, drag, or cancel, it is a one-shot whole-document
action, so it does not belong in the tool palette. `FreezeZoneCommand.HasWork` gates it: a document with no
scatter or companion layers already has nothing to freeze, so the chord lands the status-strip note
"Nothing to freeze: the zone has no scatter or companion layers." instead of a phantom undo entry, the same
no-op idiom `DuplicateSelectionChord` uses over an empty selection.

Where `BakeRegionCommand` freezes one scatter layer over one dragged rect and leaves that layer alive
behind a covering exclusion, `FreezeZoneCommand` is the terminal form: it bakes EVERY scatter layer and
companion layer across the whole document bounds, then removes all scatter layers, companion layers,
exclusions, AND scatter overrides. No covering exclusion is added, because once no scatter layer survives
there is nothing left to re-scatter over the frozen props. Use it to convert a hybrid procedural document
into a fully authored, placements-only one, the terminal step before a zone ships with no runtime scatter
cost.

Each frozen prop becomes a `MapPlacement` with a document-unique `baked-<sourceLayer>-N` id, an explicit
frozen Y (so a later re-snap cannot drift it), and two tags: `baked` plus the source layer name, so a
reviewer can tell which layer produced a prop from its tags alone. Companion layers are baked from the same
host generation pass that produced their host scatter layer's placements, before the host layer is removed,
matching how the runtime rings companions per chunk.

The whole freeze is one undoable `FreezeZoneCommand`: it captures the baked placement list and the four
removed collections (scatter layers, companion layers, exclusions, scatter overrides) on the first `Apply`
and replays them verbatim on every redo, so an Apply/Revert/Apply cycle is byte-identical. `Revert` restores
all four collections exactly and removes the baked block. `MapEditorScene.FreezeZoneChord` reports the
outcome in the status strip: the placement count plus how many of each collection were removed.

## Renaming

The placement ID behavior below applies to analytic documents. Native placements use display labels as
described under Native document transactions.

The placement, spawn, player spawn, and region inspectors lead with an inline-editable Name row
(`MapEditorScene.AddNameRow`, shared by all four). Typing a new id or name and moving focus away routes the
edit through `RenamePlacementCommand`, `RenameSpawnCommand`, `RenamePlayerSpawnCommand`, or
`RenameRegionCommand`, rejecting a blank, unchanged, or colliding target before it touches the document, so a
rejected rename lands no undo step. Placements, spawns, and player spawns are keyed by id and regions by
name, so a rename must move the selection to the new key. An immediate
`Selection.Set` mid-keystroke would rebuild the inspector and drop the row's focus, so the re-select is
deferred until the Name row itself loses focus. A different selection made first, an outline click or a
viewport pick while the row is still focused, wins over the stale pending re-select and drops it.

Terrain features, exclusions, and scatter overrides carry an optional `Name` too (`MapFeature.Name` /
`MapExclusion.Name` / `MapScatterOverrideDoc.Name`, empty means unnamed), but they are selected by list
INDEX, not by name, so their Name row uses the separate `MapEditorScene.AddIndexNameRow` variant: a rename
routes through `RenameFeatureCommand` / `RenameExclusionCommand` / `RenameScatterOverrideCommand` (rejecting
an unchanged or colliding non-empty target the same way, but ALLOWING a blank target since Name is optional
there) and never touches the selection, since the index a rename targets never moves. The outline label
falls back to the index when Name is empty: `"[i] type"` for a feature, `"exclusion[i]"` for an exclusion,
`"override[i]"` for a scatter override. An exclusion's or a scatter override's label always carries a
trailing targeting hint from its `Layers` too, `" (all)"` for a null filter or `" (trees, groundcover)"`
style for an explicit one (`MapEditorScene.TargetingHint`), so the outline alone shows which scatter layers
it masks or retunes.

The exclusion and scatter override inspectors also get layer-targeting rows below their other rows
(`MapEditorScene.AddExclusionLayerRows` / `AddScatterOverrideLayerRows`, both routed through the shared
`AddLayerTargetingRows` helper): an "All layers" `BoolRow` bound to `Layers == null` (masks or retunes every
layer, including future ones), plus one `BoolRow` per document scatter layer while an explicit list is in
effect. Checking All ON collapses the list to null. Checking it OFF materializes the full explicit layer
list. The per-layer rows are hidden (not merely disabled, there is no live per-row enabled hook) while All is
on, reflowing into view the next chrome step once All goes off, through the same `SyncShapeInspector`
rebuild-on-mismatch idiom the shape-kind conversion uses. Manually re-checking every layer does NOT
auto-collapse back to null: only the All toggle itself produces null, so an explicit list stays explicit
even when it happens to name every layer. Every layer-row change routes through
`EditExclusionLayersCommand` or `EditScatterOverrideValuesCommand` (the whole-value path for a scatter
override), each `AffectsWorld` true (a targeting change affects what the streamed scatter draws).

## Procedural setup editing

The outline gains three categories alongside the existing seven roots (`RebuildOutline`): `Biomes` (a sibling
of `Terrain`, not nested under it), `Scatter Layers`, and `Companion Layers`. Each lists its elements as
selectable nodes plus a trailing synthetic `[+ add ...]` action node (`OutlineActionKind.AddBiomeBand` /
`AddScatterLayer` / `AddCompanionLayer`, `MapEditorScene.RunOutlineAction`): tapping it appends a
default-valued element, seals the gesture, and selects the new element immediately, the same
select-on-add idiom the placement/spawn/feature tools use. A new scatter or companion layer gets an
auto-generated name (`GenerateLayerName`, the smallest `"layer-N"` / `"companion-N"` not already live). A
new companion layer also defaults its `HostLayer` to the document's first scatter layer when one exists, so
it validates without an extra step (with none yet, `HostLayer` stays empty until the operator adds a layer
and picks it through the HostLayer chooser below).

**Biome bands** (`SelectionKind.BiomeBand`, index-keyed, no reorder command) select into an inspector with a
read-only "Affects" row stating what a band drives today (terrain shaping, the scatter rules keyed by that
biome and the default ground splat mix), then a `Biome` `ChoiceRow` over the `BiomeId` enum names, then
the nullable `Start`/`End` world-Z edges and the `BaseHeight`/`HillAmplitude` scalars (a band is a Z-axis
slice, not a height range, and its rows and descriptions say Z, not "height", now that the terminology has
been corrected). Each nullable edge is a `FloatRow` for the concrete value paired with an "<edge> open"
`BoolRow` that toggles the null state (open = null = unbounded), mirroring the exclusion "All layers"
null-gate: both rows are always present (no reflow), and editing the `FloatRow` closes an open edge to that
value. Every edit is a whole-value edit through `EditBiomeBandCommand` (clone the live band, change one
field, same-index merge coalesces a scrub). Bands carry no name and no authored shape, so there is no Name
row and no Visible row (visibility is a per-placed-shape concept, and a band is not independently
hideable). The selected band still draws its finite Start/End edges as full-width world-Z lines in the
viewport (`MapEditorScene.AddBandEdgeLine`, an always-on aid rather than a toggled overlay element): an
open edge draws nothing, and only the current selection draws since a band has no other viewport geometry
and its order is meaningless.

**Scatter layers** (`SelectionKind.ScatterLayer`, name-keyed like placements/spawns/regions) select into an
inspector with an inline-rename Name row, then the layer scalars (Seed, CellSize, Jitter, ScaleMin/ScaleMax,
a nullable MaxHeight via the same open-edge `BoolRow` idiom), then the per-rule surface: each rule in
`MapScatterLayer.Rules` gets a Biome `ChoiceRow`, a Density `FloatRow`, and a `TextRow` for Kinds as a
comma-separated `"id:weight"` list (`ParseKinds`/`FormatKinds`, the same convention `ke-mapedit` uses), plus
a `[- remove rule N]` action row, with a trailing `[+ add rule]` and a `[- remove layer]` action row. Every
scalar and rule edit is a whole-value edit through `EditScatterLayerCommand` (deep-clone the live layer so a
nested `Rules`/`Kinds` mutation never touches the captured old value), same-name merge coalesces a scrub. A
rule add or remove seals its own gesture and reflows the per-rule rows through the deferred
`_inspectorRuleCount` sync (never a rebuild mid grid-iteration, the same idiom as the staleness sync below).
Renaming a scatter layer routes through `RenameScatterLayerCommand`, which CASCADES the new name into every
companion layer's `HostLayer` and every exclusion/scatter-override explicit layer filter that names it, so a
rename never orphans a reference (a null "all layers" filter is untouched, since it names no layer). The
editor separately follows the rename with `EditorVisibility.RenameLayer` for the visibility key, since that
is view-only session state, not part of the document. `[- remove layer]` routes through
`RemoveScatterLayerCommand`, which REJECTS a removal that would orphan a companion host or an explicit layer
filter, throwing before it mutates anything (`RemoveScatterLayerFromInspector` catches the
`InvalidOperationException` and surfaces its message in the status strip, leaving the document untouched).

**Companion layers** (`SelectionKind.CompanionLayer`, name-keyed) select into an inspector with an
inline-rename Name row, a `HostLayer` `ChoiceRow` over the document's live scatter-layer names (falling back
to a `ReadOnlyRow` only when there are no scatter layers and no host set yet, so the dropdown never silently
drops an out-of-set value), the Seed/CountMin/CountMax/RadiusMin/RadiusMax/ScaleMin/ScaleMax scalars and a
nullable MaxHeight, `HostKinds` (a plain id list `TextRow`) and `Kinds` (an `"id:weight"` list `TextRow`,
same `ParseKinds` convention), then a `[- remove companion]` action row. Every edit is a whole-value edit
through `EditCompanionLayerCommand` (deep clone). Renaming a companion layer through
`RenameCompanionLayerCommand` does NOT cascade, unlike a scatter-layer rename: nothing else references a
companion layer by name, so it just renames the one layer. Removing one likewise needs no reject guard.

An empty or absent `HostKinds` list matches every placement in the host layer.
When the `HostLayer` changes and the current `HostKinds`
is non-empty and has zero intersection with the new host layer's placeable kit ids, that same edit also
clears `HostKinds` back to empty (match-all) and leaves a "host kinds cleared to match all hosts" note in the
status strip, so a host swap that would otherwise leave every companion silently orphaned is caught and
fixed in the SAME undo step (one undo restores both the old host and the old `HostKinds`). Independent of
that swap, whenever the inspector shows a companion with a non-empty `HostKinds` that has zero intersection
with its CURRENT host layer's kit ids, a read-only, warning-styled "Warning" row appears right under
`HostKinds` reading "HostKinds match no kind in the host layer" - a live-tracked mismatch (`UpdateChrome`
compares it every chrome step and reflows the row on a change from `HostKinds` edits, a host swap, or an
undo/redo of either), not a validator error, since a transient mismatch mid-edit must never block a save.

**Staleness triggers.** The exclusion inspector's layer-targeting rows (above) and the companion inspector's
`HostLayer` chooser both enumerate the document's live scatter-layer names at inspector-build time
(`_inspectorScatterNames`), so either would go stale if the scatter-layer set changed while that inspector
stayed selected. `UpdateChrome` compares the captured snapshot against the live set every chrome step and
rebuilds the inspector on a mismatch (add, remove, or rename of a scatter layer), the same deferred
rebuild-on-mismatch idiom `SyncShapeInspector` uses for a shape-kind conversion. The scatter-layer
inspector's own rule rows use the analogous `_inspectorRuleCount` check so a rule add/remove reflows without
a mid-iteration rebuild.

The add, edit, and remove commands above are `AffectsWorld` true. Same-topology edits refresh loaded chunks,
while add and remove change topology and use the full path. The two rename commands are deliberately `AffectsWorld` false,
since a rename is byte-identical to streamed output and requires no rebuild.

## `DocumentChanged` unsubscribe note for custom hosts

`MapEditorScene.OnEnter` subscribes to `EditorDocument.DocumentChanged` and `EditorSelection.Changed`
(rebuilding the outline / inspector), and `OnExit` unsubscribes both. If you build your own host around
`EditorDocument` directly (bypassing `MapEditorScene`, for example a headless batch tool or a custom
viewport), remember to unsubscribe any handler you attach to `DocumentChanged`/`Selection.Changed` yourself
when you tear the host down. `EditorDocument` outlives nothing on its own: a forgotten unsubscribe keeps
your handler (and whatever it closes over, such as a disposed `ViewportWorld`) reachable from the document
for as long as the document itself is referenced.

## Native rendering host

A resolver-2 viewport requires `MapEditorOptions.NativeRenderHost`, `NativeStyleId`, `NativeObserver`
and optional `NativeObserverSpaceId`. The host implements `IMapNativeRenderHost.Resolve` and returns a
verified `MapNativeRenderContext`, binding source, closure, extent proofs, render policy and lighting.
It must return the source's exact closure instance. Missing native host/observer input refuses explicitly.
`ViewportWorld` uses `NativeMapView` and `MapScene3DSink`. Accepted state remains visible while a
replacement is pending. A refused replacement retains the accepted witness and draws.

`MapEditorOptions.SessionLimits` says what the view may read and prepare. The view has higher limits than a game, because
an author looks at any place of the map, also at one that is not finished yet. The limits of the game stay as they are, so
a place that opens here can still refuse in the game. The defaults leave about half free on full ground, 64 by 64 cells of
1 m in every patch. A window needs there:

| Limit | On a corner, 4 patches | In the middle of a patch, 9 patches | In the middle, with a second floor in every patch | Default of the session |
| --- | --- | --- | --- | --- |
| `Query.MaxPageReads` | 34 | 36 | 78 | 224 |
| `Query.MaxRecordReads` | 16 | 17 | 38 | 128 |
| `Render.MaxPlanBytes`, also for `MaxPreparedBytes` | 44 MB | 85 MB | 94 MB | 201 MB |
| `MaxPreparedFaces` | 65,536 | 147,456 | 153,600 | 320,000 |
| `Render.MaxResidentCpuBytes` | 130 MB | 232 MB | 242 MB | 537 MB |

With the buildings of a small village on that ground and its second floor, a window needs 104 page reads and 50 record
reads.

Soft paint costs far more than plain ground, about 0.28 MB for each cell with a soft edge.
When a limit stops a window, the notice over the status strip names the place, the limit, the need and the allowance
(`mapeditor.view.refused.limit`).

`DriveEnvironment` controls application of host lighting. Native capture requests use the same policy,
view and snapshot contract documented by [MapDoc.Render3D](../KhaozEngine.MapDoc.Render3D/README.md).
R9 owns interactive authoring. R10 adds findings and tool parity. R8b retains optical, cave, cut and
appearance work. Native capture is not R11 importer acceptance or a game cutover gate.
Capture diagnostics preserve each effective light's ID-derived static key. The optional synchronous
`NativeMapSnapshot.Capture` callback observes actual submitted state before rendering, including
warm-up. It borrows the scene for the callback only. Native wire and snapshot GPU facts exercise this
path and foliage focus. Default CPU skips do not replace the exact-candidate three-backend gate.

## Command admission refusals

Identity and reference guards use `MapEditorCommandException`, catchable as `InvalidOperationException`.
The status strip keeps the same diagnostic text. Refused edits preserve document content and undo/redo history.

| Reason | Refused command rule | Identifiers |
| --- | --- | --- |
| `ReferenceMissing` | A missing placement, spawn, player spawn, region, scatter layer or companion layer | `DocumentId`, `SubjectKind`, `EntityId`, collection `FieldPath`, known `LayerId` |
| `IdentityDuplicate` | A repeated ID or name in a command's target namespace | `DocumentId`, `SubjectKind`, `EntityId`, collection `FieldPath`, known colliding `Index` or `LayerId` |
| `EditorScatterLayerReferenced` | Removing a scatter layer still named by a companion host or explicit layer filter | `DocumentId`, `LayerId`, `EntityId`, `SubjectKind`, `FieldPath`, owned read-only `SourceIds` |

`SourceIds` contains companion names, then exclusion paths such as `Exclusions[0]`, then override paths
such as `ScatterOverrides[0]`, each in document order. Index-addressed unnamed sources keep their path.
These identities come from the producer alongside its prose, without parsing a description.

Freeze-zone companion-host admission uses `MapDocumentException.ReferenceMissing` with `DocumentId`, the
companion `LayerId`, missing host `EntityId`, `SubjectKind` `scatter layer` and `FieldPath`
`CompanionLayers.HostLayer`. A host `MarkerAssets` callback returning no closure uses
`MapDocumentException.AssetClosureRequired`, `DocumentId` and `FieldPath` `MarkerAssets`.
Viewport companion construction carries those same host identifiers. Native placement transaction lookups use
`ReferenceMissing`, and placement identity admission selects `SchemaValueRequired` before `IdentityDuplicate`.
They carry `DocumentId`, `EntityId`, `SubjectKind` `placement` and `FieldPath` `Placements.Id`.

Native transaction guards and detached prefab sessions use `MapDocumentException` and the same public enum.
Validator adapters retain the first concrete reason and identifiers and the full ordered `Findings` snapshot.
Their joined diagnostic text and the first water-containment diagnostic stay unchanged.

| Reason | Refused transaction rule | Identifiers |
| --- | --- | --- |
| `CompleteDocumentRequired` | Native snapshot or staging over a partial document | `DocumentId`, `Operation` |
| `AssetClosureRequired` | Native or prefab work without its verified closure | `DocumentId`, `Operation`, known `CommandType` or `SubjectKind` |
| `OperationKindUnsupported` | A command without native atomic preparation support | `DocumentId`, `Operation`, `CommandType` |
| `EditorLegacySpawnEditProtected` | Legacy spawn changes outside the captured adoption transition | `DocumentId`, `ResolverVersion`, `Operation`, owned `SourceIds` |
| `EditorMarkerAssetsFailed` | A failed host marker-assets callback | `DocumentId`, callback `FieldPath`, `Operation`, original `InnerException` |
| `EditorPrefabSessionCancelled` | An operation on a cancelled local prefab session | `AssetId`, `Operation` |
| `ToolAssetRootRequired` | Detached prefab work without a manifest root | `AssetId`, `Operation` |
| `EditorRetainedReferenceRemoved` | Removing a child still referenced by a retained record | `DocumentId`, `RecordId`, `TargetId`, target `ChildKind`, reference `FieldPath` |
| `WaterContainmentUnverified` | A report without a concrete finding that cannot prove containment | Concrete producer findings take precedence |
