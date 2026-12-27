# KhaozEngine.Game

A 2D game-loop facade for KhaozEngine. `GameApp` is an abstract base that owns the
per-frame composition + ordering so a game can't get it wrong:

```
OnLoad();
each frame:
  --- pre-record phase: the frame's command list is NOT open yet ---
  Clock.Update(dt)               // the frame's one tick: Clock.FrameCount is one id for update and draw
  Viewport.Update(window size)   -> OnResize on change
  Ui.Update(frame)
  input = overlays.Update(raw input)   // WithoutInteraction() when any overlay holds this frame
  Pointer.Update(input, Viewport); UiPointer.Update(input, Ui)
  OnResume(wallGap)              // only when the wall-clock gap exceeds the threshold (OS sleep/suspend/hang)
  OnUpdate(Dt)
  OnPrepareWorld(frame)          // empty by default. A subclass fills a world's queues here (e.g. a 3D scene)
  --- record phase: the frame's command list is open and cleared ---
  OnRenderWorld(frame)           // empty by default. A subclass records the world pass here
  Surface2D.NewFrame(frame); Batch.Begin(Viewport); OnDraw2D(Batch); Batch.End()
  Batch.Begin(Ui); OnDrawUi(Batch); Batch.End()
  Batch.Begin(Ui); overlays.DrawUi(Batch); Batch.End()   // only while an overlay is added
  diagnostics HUD
```

The two-phase split is the windowed loop's (`AppWindow.Run(onFrame, onPrepare)`), and the order a game sees is
unchanged by it: `OnUpdate` still precedes `OnPrepareWorld`, which still precedes `OnRenderWorld` and the 2D
passes. What it buys is a point in the frame where a world pass may still submit GPU work on a command list of its
**own** - which the GPU seam refuses by name if done while the frame's list is recording
([#429](https://github.com/APKiwiOrg/KhaozEngine/issues/429), kept rather than rolled back with the Veldrid leg it
was built for, [#690](https://github.com/APKiwiOrg/KhaozEngine/issues/690)). Do not record into `Frame.Commands` from
`OnPrepareWorld`. Draw in `OnRenderWorld`. Both seams are skipped on a render-suppressed (minimized) frame.

Subclass it and override `OnLoad` / `OnUpdate(dt)` / `OnDraw2D(batch)` / `OnResize(w, h)`; call
`Quit()` to close. Construct with `GameAppOptions.For(title, w, h)` (set `DesignWidth/Height`,
`ScaleMode`, `ClearColor` as needed).

Call `GameApp.Dispose()` on the window's UI owner thread after `Run()` ends. The window validates the
call and asks a backend that supports a bounded close drain to finish submitted GPU commands before
`OnDispose()` or facade cleanup. The window repeats an inconclusive drain or GPU close for up to two seconds, so
quitting does not throw because the GPU is a moment late. If the drain is still inconclusive then, the window
stays hidden, keeps all resources, and throws the backend's close exception directly. See
[retrying window disposal](../KhaozEngine.Windowing/README.md#retrying-window-disposal).

If a separate call is actively disposing the window, `GameApp.Dispose()` throws
`InvalidOperationException` before releasing game resources. An already closed window allows game
cleanup to proceed. `OnDispose()` and each facade cleanup step run once, even if a step throws.
The first saved error surfaces after the window is destroyed, with a terminal drain failure taking
precedence over later cleanup errors. A GPU close that stays inconclusive or a failed window destruction surfaces
immediately. Retry `Dispose()` on the same thread to finish closing the window and release the
single-instance lock.

`GameAppOptions.RendererInitializesSwapchain` is an explicit opt-in, default false even for raw or
default-constructed options. It forwards to `AppWindow` on both the default and a custom `WindowFactory` window.
When enabled, the host skips its initial output bind and clear. The renderer must initialize the entire output
in the frame's recording before 2D draws and capture taps on every rendered frame, including empty, loading and
menu frames. `GameApp3D` does not enable it automatically because subclasses can override `OnRenderWorld`.
The full-output 3D composition retains its final bind, clear and fullscreen overwrite.

Set `GameAppOptions.PresentMode` (`Vsync` default / `Immediate`), the frame cap, and `GameAppOptions.WindowMode`
(`Windowed` default) for the initial presentation (present mode since 9.23.0, window mode since 9.24.0). A positive
`GameAppOptions.FrameCapHz` is an explicit cap that paces the loop to a target Hz with a monotonic-clock limiter
independent of the swapchain's vsync - pin it to an integer multiple of a fixed network tick (e.g. 60/120 for 30 Hz)
to keep presentation phase-aligned. Frame cap, `FrameCap`, `BackgroundThrottle`, and window mode are applied on both
the default and a custom `WindowFactory` window. `PresentMode` selects the swapchain vsync at creation on the default
window (a custom factory must forward it, though it can be flipped live).

**Backend-aware cap + background throttle** (since 10.96.0): sensible pacing by default, so a game no longer free-runs
a whole core plus the GPU out of the box. `GameAppOptions.FrameCap` defaults to `FrameCap.Auto` - a real cap on Metal
+ vsync (the display refresh, else 120, where the CPU otherwise free-runs), uncapped on D3D11/Vulkan where vsync
throttles. A consumer-set value wins: `FrameCap.Uncapped` is the pre-10.96 free-run, `FrameCap.Hz(n)` a fixed cap, and
a positive `FrameCapHz` overrides `FrameCap`. `GameAppOptions.BackgroundThrottle` (default ON when `null`) idles a
minimized game (skips render + present, but `OnUpdate` keeps running so netcode/timers advance) and drops an
unfocused-but-visible one to a low cap. `BackgroundThrottlePolicy.Disabled` renders full-rate in the background. Both
are live-changeable via `GameApp.FrameCap` / `GameApp.BackgroundThrottle`.

**Auto-pause on focus loss** (`GameAppOptions.PauseOnFocusLoss`, default `false`): opt in and the frame loop pauses
`GameApp.Clock` while the window is backgrounded, off the frame snapshot's `Input.WindowFocused` bit, so an
unfocused frame reports a zero `Dt` and the clock's `Paused` / `Resumed` events fire on the transitions. It only
lifts a pause it took itself, so a game already paused when focus was lost (its own pause menu, or a zero
`TimeScale`) comes back still paused. Real time keeps running regardless. This is the SIMULATION switch, orthogonal
to `BackgroundThrottle`, which throttles rendering and leaves the clock alone.

**Runtime display settings** (since 9.24.0): change present mode, frame cap, window mode, and resolution live
mid-session (no crash, no leaked swapchain) via `GameApp.Display` (the cohesive `IDisplaySettings` surface) or the
`GameApp.PresentMode` / `FrameCapHz` / `WindowMode` pass-throughs. Read a `DisplaySettings` snapshot from
`Display.CurrentDisplay`, tweak it (`with`), and `Display.ApplyDisplay(...)` it back from a settings screen.
Since 9.26.0 `Display` also carries window placement - position + monitor (`WindowX` / `WindowY` / `MoveTo`,
`Monitors` / `CurrentMonitorIndex` / `MoveToMonitor`, `EnsureVisible`) and `X`/`Y` on the `DisplaySettings` snapshot -
so a game can persist + restore its full window placement across launches (the restore self-clamps on-screen).
`GameApp.Backend` exposes the active graphics backend for per-platform tuning. You no longer need to branch on it to
cap Metal - `FrameCap.Auto` (the default) does that. The engine warns once only if you explicitly force an uncapped
free-run with vsync on Metal.

**Launch placement** (since 18.14.0), the creation-time half of the above. `GameAppOptions.FocusOnLaunch` (a
`bool?`, null and true both mean focus) shows the window without activating it when false, so it appears without
stealing the keyboard. On macOS that holds for the keyboard, but the process can still become the active app on the
first window of a run, which macOS decides.
`GameAppOptions.InitialMonitor` (`Saved` by default and so no engine action, else `Primary` / `Rightmost` /
`Leftmost` / `At(index)`) is applied by `Run` after `OnLoad`, so an explicit choice beats a position the game
restored at boot, and it works on a custom `WindowFactory` window too. `KE_WINDOW_MONITOR` and `KE_WINDOW_FOCUS`
override both for a run, and while `KE_WINDOW_MONITOR` did, `GameApp.PlacementOverridden` is true and a game
that persists its window position MUST skip that write, or a harness boot becomes the player's saved placement.
See `docs/USING-KHAOZENGINE.md`, "How a game remembers its window".

Override `OnResume(TimeSpan wallGap)` to react to an OS sleep/suspend/hibernate (or a long hang): it fires once,
before `OnUpdate`, on the first frame whose wall-clock gap (`Clock.RealWallGapSeconds`, which survives a suspend
where the frame `dt` does not) exceeds `GameAppOptions.ResumeGapThresholdSeconds` (default 30s; 0 or negative
disables). Use it for offline/AFK catch-up, timer re-sync, or an auto-pause. The 0.1s sim-delta clamp and `Dt`
are unaffected.

Set `GameAppOptions.WindowIconPath` (a PNG) or `WindowIcons` (explicit decoded `ImageRgba`, multi-res,
wins over the path) for the runtime window/taskbar icon; `GameApp` decodes via `Render2D.ImageRgba`
and applies it through `AppWindow.SetIcon` while the window is still hidden, then shows it, so the Windows
taskbar button is born with the icon. Windows/Linux get the live title-bar/taskbar icon. On macOS
`SetIcon` is a no-op (a macOS window has no icon of its own), so when `WindowIconPath` is set `GameApp` also feeds that
PNG to `AppWindow.SetMacDockIcon` to set the Cocoa Dock / Cmd-Tab icon at runtime (fixes the generic document
icon on an unbundled `dotnet run`). The Windows `.exe` icon stays a per-game `<ApplicationIcon>`.

Set `GameAppOptions.AppUserModelId` (e.g. `"APKiwi.Nullwake"`, a dotted `CompanyName.ProductName`) so the
running app's **Windows taskbar button shows the app icon** instead of the generic `.exe` placeholder. `GameApp`
sets the process's explicit Windows AppUserModelID (via `AppWindow.TrySetProcessAppUserModelId`) before creating
the window, which also stabilises taskbar grouping/pinning. Null (the default) keeps the current behaviour;
no-op off Windows.

**Single-instance guard** (opt-in). Set `GameAppOptions.SingleInstance = true` to allow only one live
instance of the game to run at a time. `GameApp`'s constructor claims a named OS mutex (via
`KhaozEngine.App.SingleInstanceGuard`) at the very top, BEFORE any window or GPU device is created, keyed by
`GameAppOptions.SingleInstanceId` (falling back to `AppUserModelId` - setting `SingleInstance` with neither
set throws). If another instance already holds the key, this process asks it to come to the foreground, logs
one line, and exits cleanly (code 0) without ever constructing a window. The owning instance listens for that
foreground request on a background thread and drives the actual OS focus call (`AppWindow.RequestForeground`)
from inside its own `Run` frame loop, since a window takes calls only on the thread that owns it. See
`KhaozEngine.App`'s README ("SingleInstanceGuard") for how this composes with a forced `AppRelaunch.Restart`
and resolves the auto-updater's relaunch-stacking gap (`KhaozEngine.Updates`), so a post-update relaunch that
lands on a still-running sibling self-resolves instead of stacking a third window.

```csharp
var options = GameAppOptions.For("Nullwake", 440, 956);
options.AppUserModelId = "APKiwi.Nullwake";
options.SingleInstance = true;   // reuses AppUserModelId as the guard key
```

**Pointer capture** (since 20.17.0). The protected `SetPointerCaptured(bool)` forwards to
`AppWindow.SetPointerCaptured`, beside `Rumble`. Call it each frame with whatever wants the cursor hidden and held,
such as `FollowCameraController.WantsPointerCapture`. A scene cannot reach it, so an app forwards its active
scene's request itself. The capture rules are `KhaozEngine.Windowing`'s (see docs/USING-KHAOZENGINE.md).

**WinExe console attach.** Ship the Desktop head as `<OutputType>WinExe</OutputType>` (no stray console window on
Windows). Because a Windows-subsystem exe has no console, `GameApp` calls `AppWindow.TryAttachParentConsole()` as
its very first action, attaching the launching terminal's console so `Console.Write*` still shows under
`dotnet run` / cmd / PowerShell. It is a silent no-op off Windows, on an Explorer/Start launch, and when both output
streams are redirected. Redirection is preserved per stream, while absent or invalid native handles can attach.
Opt out with `GameAppOptions.SuppressParentConsoleAttach = true` (default off).

**Last-chance crash file.** `GameApp` arms `KhaozEngine.Diagnostics.CrashReport` for every head, so an unhandled
exception is written with its type, message, stack, the engine version and the graphics backend to a file in the
OS crash location (`~/Library/Logs/KhaozEngine/` on macOS, `%LOCALAPPDATA%\KhaozEngine\crash\` on Windows),
whether or not the game configured any logging and whether or not it has a console. A task exception nobody
awaited is recorded too, by default, but under its own `{title}-taskfault-` stem with its own retention, because
it comes from the finalizer thread at a collection and is not the process dying. Add your own facts with
`CrashReport.Note(key, value)`, opt out with `GameAppOptions.SuppressCrashReportFile = true` (default off), and
wire `KhaozEngine.Diagnostics.CrashHandler` for the richer `game.log` path. See
[docs/USING-KHAOZENGINE.md](../docs/USING-KHAOZENGINE.md) "Game head build settings".

**A start that fails.** When the window or the graphics device can't be created and the process ends because of it,
`GameApp` shows the player one error box of the operating system, after the crash file is written. The box says what is
wrong (the graphics driver, missing game files, or a general text), what helps and where the crash file is. The texts are
the `startup.failure.*` keys of `StartupFailureStrings`, resolved through `LocalizationContext.Catalog` with an English
fallback like `BootStrings`. Linux has its own keys for the graphics driver. A game that catches the failure and goes on,
a CI run, a run with `KE_MAX_FRAMES` or `KE_AUTOMATION=1`, a run without a desktop and a run whose output goes to a file, a pipe or a socket show
nothing. The box does not keep the lock of `SingleInstance`. `GameAppOptions.SuppressStartupFailureMessage = true` turns
it off (default off). See [docs/USING-KHAOZENGINE.md](../docs/USING-KHAOZENGINE.md) "When the window or the graphics can't
start" for each case and for Linux.

**Point-space UI pass** (since 10.12.0, for DPI-aware crisp UI): `GameApp` exposes a per-frame
point-space `Ui` (a `UiViewport`) and `UiPointer` (a `Pointer` mapped through it), plus a new virtual
`OnDrawUi(SpriteBatch batch)` that runs in a SECOND draw pass after `OnDraw2D` each frame, with the batch
already in `Begin(Ui)`. `OnDraw2D` stays the design-space (letterboxed) game field, `OnDrawUi` is the
DPI-aware UI layer: author text via `DpiFont.For(Ui.EffectiveScale)` and hit-test with `UiPointer`. Request
user UI scaling with `Ui.ScaleMultiplier`. The next frame applies it before mapping input, without changing
the game viewport or camera. Physical OS DPI remains available as `Ui.DpiScale`. `OnDrawUi`
is empty by default, so a game that only overrides `OnDraw2D` is completely unaffected.

Hand the manager its whole frame context in one call,
`SetFrameContext(input, pointer, viewport, uiViewport, uiPointer, frameWidth, frameHeight)`, rather than
assigning the seven properties individually. They are all settable one at a time, so a host that wires six and
forgets the seventh compiles and runs with that field at its default, silently. That is how `BootScreen` ends
up unable to read Enter/Escape (an unset `Input` stays `InputState.Empty`) or to register a click on its own
Retry/Quit buttons (an unset `UiPointer` falls back to a pointer nobody updates), on the one screen whose job
is to handle a failure.

`SceneManager` gains `UiViewport`, `UiPointer`, and `DrawUi(SpriteBatch)`, and `GameScene` gains a virtual
`OnDrawUi(SpriteBatch)`. A scene draws its DPI-aware UI in `OnDrawUi` and hit-tests via `Manager.UiPointer`.

**Turn-key diagnostics HUD** (default ON, F1): `GameApp` / `GameApp3D` wire a `Gui.DiagnosticsHud` automatically -
an F1-toggled panel showing fps / frame-ms / heap, the frame draw counters (`RenderFrameStats`: draw calls,
instances, triangles, upload bytes, 2D quads/flushes/tex-switches), for a 3D app per-pass CPU-encode
timings (`Scene3D.EnableTiming` is coupled to visibility, so it costs nothing while hidden), and a Build row naming
the app and its version (the entry assembly's product and informational version by default). Hidden by default,
so the only cost until F1 is the always-on counter increments. The built-in titles, row labels, and disconnected
status resolve through `Gui.DiagnosticsOverlayStrings` with English fallbacks. Dynamic pass names, values, and
units remain raw tokens. `GameAppOptions.DiagnosticsToggleKey` rebinds the
key (default `Key.F1`), `GameAppOptions.DiagnosticsVisibleAtBoot` starts it shown instead of hidden, and
`GameAppOptions.DisableDiagnosticsOverlay` turns it off. A subclass reaches it through
the protected `Diagnostics` property (e.g. `Diagnostics?.SetNetStatsSource(...)` for a Network section, or
`Diagnostics?.AddSection(() => ...)` for a section of the game's own, composed after the built-in five, or
`Diagnostics?.SetBuildIdentity(name, version)` for the game's own display version) and can
override `CollectFrameStats` / `SupportsPassTimings` (`GameApp3D` already adds the scene's `LastFrameStats` and
the pass-timing section). See `docs/USING-KHAOZENGINE.md` "Seeing where the frame goes".

**Engine overlays**: `AddOverlay(IGameOverlay)` and `RemoveOverlay` put an engine screen above whatever the game
shows, title, login, loading or gameplay alike, because `GameApp` is the one object those screens share. `Attach`
runs once inside `AddOverlay` with a `GameOverlayContext` (window, `Ui` viewport, 2D surface). Each frame every
overlay's `Update(input, realDt)` reads the raw input in add order after `Ui.Update` and before the pointers. When
any returns true the game, both pointers and the HUD see `InputState.WithoutInteraction()` for that frame: no key
or button sets, deltas, scroll, gestures, touches, gamepads or text. Seven fields are kept: width, height, window
focus, mouse position, framebuffer scale, pointer capture and text-input availability. So a hold does not release a
captured pointer. When the hold ends, every mouse button still down stays out of the game's input until it is
physically released, and every gamepad with a button down or a stick past `InputManager.StickThreshold` reads as
neutral until it is idle. Their release edges stay hidden too, so the game never sees a press or stick step that
began before or during the hold. Keys need no rule, because their press edge comes from the window.
`DrawUi(batch)` runs in add order in its own `Begin(Ui)` pass after `OnDrawUi` and before the HUD. A
render-suppressed frame skips both. An overlay that throws from either is logged once with `Log.Error` and removed,
and does not hold on that frame. Adding or removing from inside a pass is safe and takes effect next frame, except
that a removed overlay that has not run yet is skipped for the rest of the pass. Overlays are identified by
reference, and every call happens on the frame thread. An idle frame allocates nothing.

**Turn-key client-side job scheduler** (default ON): `GameApp.JobScheduler` lazily builds a shared
`KhaozEngine.Simulation.ThreadPoolJobScheduler` sized to `GameAppOptions.JobSchedulerDegreeOfParallelism` (or
`Math.Max(1, Environment.ProcessorCount - 1)`, leaving one core free for the render/main thread, when that
option is unset) - or, when `GameAppOptions.DisableJobScheduler` is set, the deterministic single-threaded
`SingleThreadedJobScheduler` instead, so the property is always non-null and safe to assign unconditionally.
Wire it into your own ECS world once, at load time, for turn-key multi-core `World.ParallelForEach`:

```csharp
protected override void OnLoad()
{
    _world.DefaultScheduler = JobScheduler;   // one line: every no-scheduler ParallelForEach now fans across cores
}
```

See `docs/USING-KHAOZENGINE.md` "Client-side parallel ECS" for the determinism note (per-row-pure actions
only) and more wiring examples.

**Boot / startup screen** (the `Boot/` folder): a turn-key instant-on startup experience. Push `BootScreen` as
the FIRST scene and it shows a progress bar in the first frames, then runs a staged `BootPipeline` while the bar
advances (update check + apply, server-status min-version gate, then the game's own asset-warm-up steps), and
replaces itself with the game's first scene on success. The heavy work is deferred into the pipeline, so no game
asset loading precedes the bar (process start + window creation still precede it - that is the honest floor). The
boot screen renders with only the engine-internal default font (as a DPI-aware `DpiFont`, so its text is
texel-crisp on HiDPI) + a 1x1 white texture, so it needs zero game assets.

- `IBootStep` (`Name`, `Weight`, `RunAsync(IBootProgress, CancellationToken)`) is the step seam. Steps run in
  order, each mapped onto its weighted slice of one overall bar, and may report a determinate fraction or mark
  their slice indeterminate. Build a game step from a delegate with `BootStep.Create`. Throw `BootStepException`
  (with a `LocalizedText`) to fail with a localized message.
- `BootPipeline` runs the async steps on a main-thread pump (`Start` + `Pump` per frame), so a step body and any
  game asset warm-up run on the render thread (GPU-safe) while awaited I/O runs off-thread and the bar keeps
  animating. `Snapshot()` gives an immutable `BootView` to render.
- Built-in steps (each optional): `UpdateBootStep` wraps `UpdateService.EnsureUpToDateAsync` (feed check +
  download + apply-and-restart). `ServerStatusBootStep` wraps `ServerStatusClient` + `ServerStatusEvaluator`
  (one blocking fetch, min-version gate). Both degrade gracefully when the feed / endpoint is unreachable.
- `BootScreen.Create(white, font, options, firstScene, onQuit)` assembles the pipeline from `BootOptions` and
  returns the scene. `font` is a DPI-aware `DpiFont` (build it with `Surface2D.LoadDefaultDpiFont(pointSize,
  cacheSlots: 4)` - still zero game assets): the screen bakes each label at its exact device-pixel size, so text
  is crisp on HiDPI. A fixed `SpriteFont` overload is kept for back-compat but is resampled by the theme scales.
  `BootScreenTheme` restyles it (colours, bar geometry, optional logo + custom-background hook) without forking.
  An indeterminate step shows the marquee over a bare track with no fraction fill under it, and `MarqueeColor`
  resolves to a lightened `BarFill` unless assigned, so restyling the fill carries the marquee with it.
  `BootStrings` holds the localized `boot.*` copy with an English fallback.

```csharp
protected override void OnLoad()
{
    var white = Surface2D.CreateTexture(new byte[] { 255, 255, 255, 255 }, 1, 1);
    var font = Surface2D.LoadDefaultDpiFont(28f, cacheSlots: 4);   // DPI-aware engine font, no game asset

    var options = new BootOptions
    {
        UpdateService = _updates,                                // optional: null skips the update step
        ServerStatusClient = _status, LocalClientVersion = "1.4.0", // optional: null skips server status
        GameSteps = new[]
        {
            BootStep.Create(MyStrings.LoadTextures, weight: 3f, async (progress, ct) =>
            {
                for (int i = 0; i <= total; i++) { LoadTexture(i); progress.Report(i / (float)total); await Task.Yield(); }
            }),
        },
    };

    _scenes.Push(BootScreen.Create(white, font, options, firstScene: () => new MainMenuScene(...), onQuit: Quit));
}
```

It sits above `KhaozEngine.Windowing` + `Render2D` + `Gui`, and (for the boot steps) `KhaozEngine.Updates` +
`KhaozEngine.ServerStatus` - **no 3D renderer dependency**, so a 2D game pulls no Render3D. For a 3D world pass,
use `KhaozEngine.Game.Render3D` (`GameApp3D`, plus the `IGameScene3D` scene hook and the `SceneManager.Draw3D`
extension). It is the optional convenience layer: a game with special needs can still drive `AppWindow.Run`
directly.

```csharp
sealed class Demo : GameApp
{
    public Demo() : base(GameAppOptions.For("Demo", 960, 540)) { }
    protected override void OnUpdate(float dt) { if (Input.WasPressed(Key.Escape)) Quit(); }
    protected override void OnDraw2D(SpriteBatch batch) { /* draw */ }
}

using var app = new Demo();
app.Run();
```
