# KhaozEngine.Platform

Game-agnostic native platform interop. Pure BCL P/Invoke.

## Application icon (macOS Dock)

`ApplicationIcon.TrySetMacDockIcon(byte[] pngBytes)` sets the running app's macOS **Dock / Cmd-Tab** icon at
runtime from PNG bytes, via `NSApplication.setApplicationIconImage:`. This matters because GLFW cannot set the
Cocoa Dock icon (so `KhaozEngine.Windowing.AppWindow.SetIcon` is a no-op on macOS) and an app launched via
`dotnet run` has no `.app` bundle `.icns` to supply one - so without this it shows the generic document icon.

```csharp
using KhaozEngine.Platform;

bool ok = ApplicationIcon.TrySetMacDockIcon(File.ReadAllBytes("assets/icon.png"));
```

Returns `false` (never throws) off macOS, on null/empty input, or on any Cocoa failure. Call once at startup,
after the window (hence the shared `NSApplication`) exists. Most games never call it directly: `GameApp` does it
automatically from `GameAppOptions.WindowIconPath`, and `AppWindow.SetMacDockIcon` is the windowing-layer wrapper.
Interop is self-contained (its own libobjc `objc_msgSend` + autorelease pool), so it never destabilises the
clipboard path. Windows/Linux have no equivalent runtime Dock icon (their taskbar icon is the window class icon -
see below - and the Windows Explorer icon is `<ApplicationIcon>`), so this is a no-op there.

## Windows taskbar button icon (window class icon)

`WindowsWindowIcon.TrySyncTaskbarIconFromWindow(nint hwnd)` makes the running app's **taskbar button** show the app
icon instead of the generic default. On Windows a top-level window has two independent icon slots and the taskbar
reads the one GLFW never sets: `WM_SETICON` (ICON_BIG/ICON_SMALL), which is all `glfwSetWindowIcon` (behind
`AppWindow.SetIcon`) touches, drives the **title bar and Alt-Tab**, while the **taskbar button** is resolved from
the window **class** icon (`GCLP_HICON`/`GCLP_HICONSM`). GLFW registers its window class with the generic
`IDI_APPLICATION` unless the exe carries a resource literally named `GLFW_ICON` - and a .NET `<ApplicationIcon>` is
embedded under a different name, so GLFW never picks it up. That is the split every consumer saw: correct title-bar
icon, generic taskbar icon (the 9.19.0 AppUserModelID + born-hidden attempt targeted the `WM_SETICON` slot and did
nothing for the taskbar). This copies the window's live `WM_SETICON` handle (via `WM_GETICON`) onto its class icon
(`SetClassLongPtrW`), so the taskbar button matches - reusing the HICON GLFW already built, no rebuild from pixels.

```csharp
using KhaozEngine.Platform;

// Call right AFTER the window icon is set, while the window is still hidden, so the taskbar button (created on
// first show) is born with the icon:
bool ok = WindowsWindowIcon.TrySyncTaskbarIconFromWindow(hwnd);
```

Returns `false` (never throws) off Windows, on a zero handle, or when the window has no icon to copy. Most games
never call it directly: `AppWindow.SetIcon` calls it automatically on Windows right after setting the window icon,
and `GameApp` sets the icon while the window is hidden then reveals it with `Show()`. macOS/Linux have no
window-class icon, so it is a no-op there.

## Windows taskbar identity (AppUserModelID)

`WindowsAppId.TrySetProcessAppUserModelId(string? appId)` sets the running process's explicit Windows
**AppUserModelID** via shell32's `SetCurrentProcessExplicitAppUserModelID`. This is the Windows counterpart to the
macOS Dock icon above: on Windows 10/11 the taskbar **groups and pins** a running window by the process's explicit
AUMID, and a .NET apphost that never sets one gets an unstable process-derived identity. It is about taskbar
*identity* (grouping/pinning), not the button's icon - the icon is fixed by the class-icon sync above; set both for
a correct, well-grouped taskbar button.

```csharp
using KhaozEngine.Platform;

// Call ONCE at startup, BEFORE the first window is created:
bool ok = WindowsAppId.TrySetProcessAppUserModelId("APKiwi.Nullwake"); // dotted CompanyName.ProductName
```

Returns `false` (never throws) off Windows, on a null/empty id, or on a failed shell call. Must run before the
process creates its first window. Most games never call it directly: set `GameAppOptions.AppUserModelId` and
`GameApp` calls `AppWindow.TrySetProcessAppUserModelId` (a windowing-layer forwarder) before creating the window.
macOS/Linux have no equivalent taskbar-identity call, so it is a no-op there.

## Windows console attach (`WinExe` support)

`WindowsConsole.EnsureParentConsoleAttached(bool enable = true)` makes a Windows `WinExe` (Windows-subsystem) game
head keep its developer-visible console output. A game head built as `<OutputType>WinExe</OutputType>` - the way to
stop a stray console window opening behind the game on Windows - has no console, so `Console.Write*` normally
vanishes when a developer launches it from a terminal (`dotnet run`, cmd, PowerShell). This attaches the process to
the **parent** process's console (kernel32 `AttachConsole(ATTACH_PARENT_PROCESS)`) and rewires `Console.Out` /
`Console.Error` to it, so stdout/stderr flow back to the launching terminal.

```csharp
using KhaozEngine.Platform;

// Call ONCE, as the very first thing, before anything writes:
WindowsConsole.EnsureParentConsoleAttached();
bool haveConsole = WindowsConsole.HasConsole; // true after a successful attach, or for a console-subsystem exe
```

It is idempotent (attempts once per process) and never throws. A no-op returning `false`: off Windows, for a
console-subsystem exe (which already owns a console), on a normal Explorer/Start launch (no parent console), when
disabled via `enable`, and when both stdout and stderr are already redirected (a pipe, a `> out.txt`, or a
CI/test-runner capture is respected - only the non-redirected streams are rewired). Missing or invalid native
handles are eligible for attachment even when `Console.IsOutputRedirected` or `Console.IsErrorRedirected`
reports true. Real file, pipe and non-console device handles are preserved independently across attachment,
including redirected input. The exit newline goes only to an attached console stream. Most games never call it
directly: `GameApp` calls `AppWindow.TryAttachParentConsole` (a windowing-layer forwarder) as its first action,
and a bare `AppWindow` host gets it from the constructor. Opt out with `GameAppOptions.SuppressParentConsoleAttach`.
`HasConsole` returns `true` off Windows (there is no Windows-subsystem/no-console case to guard there).

## Process control (self-relaunch seam)

`IProcessControl` is the fakeable OS-process seam behind `KhaozEngine.App.AppRelaunch`'s cooperative self-restart.
It exposes just what a relaunch needs: the running process's own identity, a detached spawn, and a wait for a
process to exit.

```csharp
using KhaozEngine.Platform;

IProcessControl pc = ProcessControl.System;

string? exe = pc.CurrentExecutablePath;                 // Environment.ProcessPath (null if unresolvable)
int pid     = pc.CurrentProcessId;                      // Environment.ProcessId
var args    = pc.CurrentCommandLineArguments;           // launch args, excluding the executable
string? dll = pc.CurrentManagedEntryPath;               // GetCommandLineArgs()[0], the managed entry (17.23.0)

pc.StartDetached(new ProcessStartRequest                // fire-and-forget: the child outlives this process
{
    FileName = exe!,
    Arguments = new[] { "--profile", "dev" },           // each a separate argv entry, no shell quoting
});

bool gone = pc.WaitForProcessExit(pid, timeoutMilliseconds: 15000);  // true = exited (or already gone)
```

`CurrentManagedEntryPath` (17.23.0) matters for exactly one deployment shape. It is the app's `.dll` in both,
but under a self-contained apphost `CurrentExecutablePath` already names the app, while under
`dotnet <app>.dll` that path is the shared dotnet MUXER and the dll is the only thing saying which app to run.
It has a default implementation returning null, so an existing external `IProcessControl` keeps compiling.

`ProcessControl.System` is the real implementation (`Environment` + `System.Diagnostics.Process`); pass any
`IProcessControl` to `AppRelaunch` to fake the whole flow in a test. This is the generalized parent-pid-wait
pattern the desktop auto-updater (`KhaozEngine.Updates`) uses to keep a freshly-started successor from racing a
file the predecessor still holds; the updater keeps its own tuned environment seam, so the two share the pattern,
not the code. See `KhaozEngine.App`'s README for the `AppRelaunch` orchestration on top.

## Clipboard

`Clipboard` is a cross-platform clipboard facade. Each call tries the platform backends in order and
returns a best-effort result; nothing throws.

```csharp
using KhaozEngine.Platform;

string pasted = Clipboard.TryGetClipboardText();        // "" if nothing / unavailable
bool ok       = Clipboard.TrySetClipboardText("hello"); // false if it could not be set

// Images:
Clipboard.TrySetClipboardImagePng(pngBytes);                 // macOS + mobile
Clipboard.TrySetClipboardImageRgba32(w, h, rgbaPixels);      // Windows (CF_DIB)
```

Backend dispatch:

- **Text get/set:** a registered window/GLFW text provider first, then a macOS `NSPasteboard` fallback,
  then the mobile bridge on Android/iOS. `KhaozEngine.Windowing.AppWindow` registers the GLFW provider at
  startup, so a windowed game has a working text clipboard on Windows, Linux, and macOS. A windowless or
  headless consumer registers no provider: on macOS it still falls back to `NSPasteboard`, but on
  Windows/Linux text get/set returns the empty/`false` result. (The inherited SDL2 text path was removed:
  it needed an `SDL_Init` the GLFW host never calls, so it did nothing on the shipped runtime.)
- **PNG image:** macOS `NSPasteboard` and the mobile bridge. Windows is intentionally not attempted for
  PNG (no reliable image-paste path), so it returns `false`.
- **RGBA32 image:** Windows only, written as a bottom-up `CF_DIB`. Other platforms return `false`.

`RegisterTextProvider(read, write)` replaces the active text provider. A `null` read result, a `false`
write result, or a provider exception allows the platform fallbacks to run.

The `user32` / `kernel32` / `libobjc` entry points are resolved at runtime by the host process. When a
backend (or the GLFW provider) is missing the call falls through and ultimately returns the empty/`false`
result rather than throwing.

### Mobile bridge (Android / iOS)

The mobile backends live in the platform head projects (which reference the OS SDKs), not in this
package. `Clipboard` resolves them by reflection. Point it at your bridge type once at startup:

```csharp
Clipboard.MobileBridgeTypeName = "MyGame.Platform.MobileClipboardBridge";
```

The named type must expose these static methods (public or non-public):

```csharp
static bool TryGetClipboardText(out string text);
static bool TrySetClipboardText(string text);
static bool TrySetClipboardImagePng(byte[] pngBytes);
```

It is resolved across all loaded assemblies on first use and cached. Setting `MobileBridgeTypeName`
again clears the cache so a later assignment is picked up. Leave it `null`/empty (the default) and the
mobile fallbacks are simply skipped.
