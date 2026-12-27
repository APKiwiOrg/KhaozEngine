using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using Silk.NET.GLFW;

namespace KhaozEngine.Windowing
{
    /// <summary>The launch placement of a window: its focus, its monitor and the two development overrides.</summary>
    public sealed partial class AppWindow
    {
        // Resolved once in the constructor, beside KE_MAX_FRAMES: the focus hints, the environment monitor override,
        // and whether there was one. _optionMonitor is the consumer's own request, set post-construction so it also
        // reaches a window built by a custom GameAppOptions.WindowFactory. The environment override outranks it.
        LaunchPlacement _launch;
        InitialMonitor _optionMonitor;
        bool _launchPlacementApplied;

        /// <summary>
        /// True when <c>KE_WINDOW_MONITOR</c> placed this window, so the placement on screen is a developer override
        /// rather than the player's own.
        /// <para><b>The contract a game is expected to honour:</b> while this is true, do NOT write the window
        /// position back to the player's settings. A harness or debug boot that lands the window on another monitor
        /// would otherwise persist that as the player's saved placement, and the next ordinary launch would restore
        /// it. Size, window mode and every other setting are unaffected. See <c>docs/USING-KHAOZENGINE.md</c>, "How a
        /// game remembers its window".</para>
        /// </summary>
        public bool PlacementOverridden => _launch.PlacementOverridden;

        /// <summary>
        /// Which monitor this window launches on. The default <see cref="InitialMonitor.Saved"/> moves nothing, so
        /// whatever the game restored from its own settings stands. Any other value is applied by
        /// <see cref="Run(System.Action{Frame})"/>, once, BEFORE the first frame and therefore AFTER the game's boot
        /// restore has run, so an explicit choice wins over a saved position.
        /// <para>Reading it back gives the EFFECTIVE request: <c>KE_WINDOW_MONITOR</c> outranks whatever was set
        /// here, and setting it while an override is active is recorded but never applied. Setting it after the frame
        /// loop has started is too late for this launch, which is what <see cref="MoveToMonitor"/> is for.</para>
        /// </summary>
        public InitialMonitor InitialMonitor
        {
            get => _launch.PlacementOverridden ? _launch.Monitor : _optionMonitor;
            set => _optionMonitor = value;
        }

        /// <summary>
        /// Apply the launch monitor now, once. <see cref="Run(System.Action{Frame})"/> calls this after
        /// <see cref="Show"/> and before the first frame, which on the <c>GameApp</c> path is after the game's
        /// <c>OnLoad</c> boot restore. Later calls no-op. A request that names no connected monitor (an unplugged
        /// display, a headless run with no monitors at all) moves nothing.
        /// </summary>
        public void ApplyLaunchPlacement()
        {
            if (_launchPlacementApplied) return;
            _launchPlacementApplied = true;

            InitialMonitor request = InitialMonitor;
            if (request.IsSaved) return;

            int index = request.Resolve(Monitors);
            if (index < 0) return;
            if (UsesNativeWindow) MoveNativeToMonitor(index, opens: true);
            else MoveToMonitor(index);
        }

        /// <summary>The index of the monitor a snapshot's fullscreen starts on, or -1 for the window's own.</summary>
        int FullscreenMonitorFor(in DisplaySettings settings, IReadOnlyList<MonitorInfo> monitors)
        {
            if (settings.WindowMode == WindowMode.Windowed || _windowMode != WindowMode.Windowed) return -1;
            // Only the compositor places a Wayland window.
            if (WindowHandleKind == GpuWindowKind.Wayland) return -1;
            // The launch placement runs after the boot restore, and an exclusive window cannot move by then.
            int launch = _launchPlacementApplied ? -1 : InitialMonitor.Resolve(monitors);
            return launch >= 0 ? launch : SnapshotBounds.MonitorFor(settings, _bounds.Size.X, _bounds.Size.Y, monitors);
        }

        /// <summary>Resolve the requested launch focus and monitor before creating the platform window.</summary>
        void ResolveLaunchPlacement(bool focusOnLaunch)
        {
            _launch = WindowLaunch.FromEnvironment(InitialMonitor.Saved, focusOnLaunch);
            if (_launch.UnrecognizedMonitorValue is { } badMonitor)
                Console.Error.WriteLine(WindowLaunch.UnrecognizedMonitorWarning(badMonitor));
            if (_launch.UnrecognizedFocusValue is { } badFocus)
                Console.Error.WriteLine(WindowLaunch.UnrecognizedFocusWarning(badFocus));

        }

        /// <summary>Writes the focus hints for a window on the Silk host.</summary>
        static void ApplyFocusHints(WindowCreationHints hints)
        {
            try
            {
                Glfw glfw = GlfwProvider.GLFW.Value;
                glfw.WindowHint(WindowHintBool.Focused, hints.Focused);
                glfw.WindowHint(WindowHintBool.FocusOnShow, hints.FocusOnShow);
            }
            catch
            {
                // A window that takes the focus is better than none.
            }
        }
    }
}
