using System.Collections.Generic;
using System.Numerics;
using System.Text;

namespace KhaozEngine.Windowing
{
    /// <summary>
    /// The raw-event to snapshot state machine behind <see cref="AppWindow"/>. It owns the edge-tracking input
    /// state (which keys and buttons are held, which went down, up, or auto-repeated this frame, the accumulated
    /// wheel delta, the last cursor position, and OS focus) and folds it into an immutable
    /// <see cref="InputState"/> once per frame.
    ///
    /// <para><b>Why it is its own type.</b> <see cref="AppWindow"/> is the only class allowed to touch the
    /// Silk.NET/GLFW input statics, and it keeps that wiring plus the raw-to-engine translation. Everything
    /// downstream of the translation lives here: one method per raw OS event, then <see cref="Snapshot"/> to
    /// publish the frame. Nothing in this type touches an OS API and it needs no window, so the accumulation
    /// model that used to be untestable window internals is now plain headless-testable code.</para>
    ///
    /// <para><b>Threading.</b> The Silk and GLFW callbacks run on the GLFW/main thread during the frame poll, and
    /// <see cref="Snapshot"/> runs on that same thread inside the render callback, so the sets need no locking.
    /// Do not drive one instance from more than one thread.</para>
    /// </summary>
    public sealed class InputAccumulator
    {
        // Edge-tracking input state. The OS fires key/button down, up, repeat and scroll events on its event
        // pump, we accumulate them into per-frame sets, and Snapshot publishes plus clears them once per frame.
        readonly HashSet<Key> _keysDown = new();
        readonly HashSet<Key> _pressed = new();
        readonly HashSet<Key> _released = new();
        // Keys that fired an OS auto-repeat tick this frame (held past the OS repeat delay). Snapshotted and
        // cleared per frame like _pressed, and never folded into it: a held key repeats without re-pressing.
        readonly HashSet<Key> _repeated = new();
        readonly HashSet<MouseButton> _mouseDown = new();
        readonly HashSet<MouseButton> _mousePressed = new();
        readonly HashSet<MouseButton> _mouseReleased = new();
        Vector2 _lastMouse;
        Vector2 _lastMousePoints;
        // False until the first snapshot that actually sampled a cursor. Frame 1's delta is reported as zero
        // rather than as (cursor - origin), which would otherwise hand a mouse-look camera a full-screen snap on
        // its very first frame. This is a bool and not a "_lastMouse == position" test on purpose: a cursor
        // genuinely sitting at (0,0) would make that test lie and reintroduce the same spike.
        bool _cursorSampled;
        // The capture state the previous snapshot reported. A frame on which it changes reports a zero delta. The
        // end zero covers a real jump: GLFW restores the cursor when capture ends, a jump by the virtual drift.
        // GLFW does not jump the cursor when capture starts, so the start zero is only a safety net for untested
        // platforms, and it drops one frame of real movement.
        bool _lastCaptured;
        // The framebuffer position where the current capture started, recorded on the capture-start frame. A
        // captured snapshot reports it as the position, so a hidden cursor never hovers, selects or blocks.
        Vector2 _captureAnchor;
        float _wheelAccum;
        float _horizontalWheelAccum;
        readonly PointerGestureAccumulator _gestures = new();
        bool _pointerGesturesAvailable;
        bool _focused = true;   // windows open focused, and OnFocusChanged keeps this in sync.
        readonly StringBuilder _textInput = new();
        bool _textInputAvailable;

        /// <summary>
        /// True while the window owning this accumulator has OS input focus. Stamped onto every snapshot as
        /// <see cref="InputState.WindowFocused"/>, and read directly by the frame loop to decide the background
        /// throttle plan. Starts <c>true</c> because windows open focused.
        /// </summary>
        public bool IsFocused => _focused;

        /// <summary>Record a key going down. The press edge fires only on a real transition, so an OS auto-repeat
        /// that arrives as another down (rather than as <see cref="OnKeyRepeat"/>) never re-fires it.</summary>
        public void OnKeyDown(Key key)
        {
            if (key == Key.None) return;
            if (_keysDown.Add(key)) _pressed.Add(key);
        }

        /// <summary>Record a key going up. The release edge fires only if the key was actually held, so a
        /// duplicate or stale up (one arriving after focus loss already released it) is a no-op.</summary>
        public void OnKeyUp(Key key)
        {
            if (_keysDown.Remove(key)) _released.Add(key);
        }

        /// <summary>Record an OS auto-repeat tick for a held key. Surfaced as
        /// <see cref="InputState.KeysRepeated"/> and deliberately kept out of the press set.</summary>
        public void OnKeyRepeat(Key key)
        {
            if (key == Key.None) return;
            _repeated.Add(key);
        }

        /// <summary>Mark a window as supplying OS committed text events, including frames with no text.</summary>
        public void EnableTextInput() => _textInputAvailable = true;

        /// <summary>Declare an authoritative pointer gesture producer for this accumulator's lifetime.</summary>
        public void EnablePointerGestures() => _pointerGesturesAvailable = true;

        /// <summary>Record one committed Unicode scalar value from the OS text callback.</summary>
        public void OnTextInput(uint codepoint)
        {
            if (_focused && Rune.TryCreate(codepoint, out Rune rune))
                _textInput.Append(rune.ToString());
        }

        /// <summary>Record a mouse button going down (press edge on the transition only).</summary>
        public void OnMouseDown(MouseButton button)
        {
            if (_mouseDown.Add(button)) _mousePressed.Add(button);
        }

        /// <summary>Record a mouse button going up. Mirrors <see cref="OnKeyUp"/>: the release edge fires only if
        /// the button was actually held, and lands in <see cref="InputState.MouseReleased"/>.</summary>
        public void OnMouseUp(MouseButton button)
        {
            if (_mouseDown.Remove(button)) _mouseReleased.Add(button);
        }

        /// <summary>Accumulate a wheel delta. Several ticks in one frame sum into a single
        /// <see cref="InputState.ScrollDelta"/>, which is cleared by <see cref="Snapshot"/>.</summary>
        public void OnScroll(float wheelDelta) => _wheelAccum += wheelDelta;

        /// <summary>Accumulate both legacy wheel axes independently of ordered gesture samples.</summary>
        public void OnScroll(Vector2 wheelDelta)
        {
            _horizontalWheelAccum += wheelDelta.X;
            _wheelAccum += wheelDelta.Y;
        }

        /// <summary>Record an event-time sample without changing legacy scroll totals.</summary>
        public void OnPointerGesture(PointerGestureSample sample)
        {
            EnablePointerGestures();
            if (_focused && !_lastCaptured) _gestures.Add(sample);
        }

        /// <summary>
        /// Record an OS focus change. On the transition to unfocused, everything currently held is moved into the
        /// released sets and the down sets are cleared, so a consumer sees one clean release edge for it.
        /// <para>Without that, a key or button whose up event the OS swallows while the window is in the
        /// background (Cmd-Tab mid-keypress, Mission Control, a global hotkey eating the release) reads as held
        /// forever once focus comes back, because no up event is ever delivered to clear it.</para>
        /// <para>Only a real value change does anything. A platform that re-reports the same focus state each
        /// poll cannot re-release a key the player pressed since.</para>
        /// </summary>
        public void OnFocusChanged(bool focused)
        {
            if (focused == _focused) return;
            _focused = focused;
            _gestures.Clear();
            if (focused) return;

            _textInput.Clear();

            foreach (Key key in _keysDown) _released.Add(key);
            _keysDown.Clear();
            foreach (MouseButton button in _mouseDown) _mouseReleased.Add(button);
            _mouseDown.Clear();
        }

        /// <summary>
        /// Publish this frame's immutable <see cref="InputState"/> and clear the per-frame edge sets, so each edge
        /// is visible for exactly one frame. The OS-read values come in as parameters, which is the seam: the
        /// caller does the platform reads and this type owns the state machine.
        /// </summary>
        /// <param name="cursorPosition">Cursor position ALREADY scaled into framebuffer pixels (not logical
        /// points). Ignored when <paramref name="hasMouse"/> is false.</param>
        /// <param name="hasMouse">Whether a mouse was present to read. When false the last known position is
        /// held and the delta is zero, rather than snapping the cursor to the origin.</param>
        /// <param name="width">Framebuffer width in pixels.</param>
        /// <param name="height">Framebuffer height in pixels.</param>
        /// <param name="gamepads">Connected gamepads this frame, or null for none.</param>
        /// <param name="pointerCaptured">Whether the window holds the pointer captured this frame. While captured
        /// the delta is divided by <paramref name="framebufferScale"/> into window points, and the reported
        /// position holds at the framebuffer position of the capture-start frame while the delta keeps following
        /// the virtual cursor. The frame capture ends reports the live position again. The frame this value
        /// changes, in either direction, reports a zero delta.</param>
        /// <param name="framebufferScale">Framebuffer pixels per window point on each axis. For the new scale
        /// metadata and points delta, each nonfinite or nonpositive component means 1. The legacy captured
        /// delta keeps its existing rule: a nonpositive or NaN component means 1. Positions stay in framebuffer
        /// pixels, and the uncaptured legacy delta is unchanged.</param>
        public InputState Snapshot(
            Vector2 cursorPosition, bool hasMouse, int width, int height,
            IReadOnlyList<GamepadState>? gamepads = null,
            bool pointerCaptured = false, Vector2 framebufferScale = default)
            => SnapshotWithPointerMotion(cursorPosition, hasMouse, width, height, gamepads, pointerCaptured, framebufferScale, null);

        internal InputState SnapshotWithPointerMotion(
            Vector2 cursorPosition, bool hasMouse, int width, int height,
            IReadOnlyList<GamepadState>? gamepads, bool pointerCaptured, Vector2 framebufferScale,
            PointerMotion? motion)
        {
            Vector2 live = hasMouse ? cursorPosition : _lastMouse;
            // First sample reports no movement. See _cursorSampled for why this is not a position comparison.
            Vector2 delta = _cursorSampled ? live - _lastMouse : Vector2.Zero;
            if (pointerCaptured != _lastCaptured) delta = Vector2.Zero;
            else if (pointerCaptured) delta /= PointsScale(framebufferScale);
            Vector2 scale = PointerMotionScale.Normalize(framebufferScale);
            Vector2 points = hasMouse ? live / scale : _lastMousePoints;
            Vector2 pointsDelta = hasMouse && _cursorSampled && pointerCaptured == _lastCaptured
                ? points - _lastMousePoints : Vector2.Zero;
            bool captureChanged = pointerCaptured != _lastCaptured;
            if (captureChanged && pointerCaptured) _captureAnchor = live;
            if (motion is { } native)
            {
                captureChanged |= native.Reset;
                if (captureChanged) delta = pointsDelta = Vector2.Zero;
                else if (_cursorSampled)
                {
                    pointsDelta = native.RelativePoints;
                    delta = pointerCaptured ? native.RelativePoints : native.RelativePixels;
                }
            }
            Vector2 position = pointerCaptured ? motion?.AnchorPixels ?? _captureAnchor : live;
            if (!_focused || pointerCaptured || captureChanged) _gestures.Clear();

            var input = new InputState(
                _pointerGesturesAvailable ? _gestures.Snapshot() : PointerGestureFrame.Unavailable,
                _horizontalWheelAccum, pointsDelta, scale,
                new HashSet<Key>(_keysDown), new HashSet<Key>(_pressed), new HashSet<Key>(_released),
                new HashSet<MouseButton>(_mouseDown), new HashSet<MouseButton>(_mousePressed),
                position, delta, _wheelAccum, width, height,
                gamepads, windowFocused: _focused,
                repeated: new HashSet<Key>(_repeated),
                mouseReleased: new HashSet<MouseButton>(_mouseReleased),
                textInput: _textInput.ToString(), textInputAvailable: _textInputAvailable,
                pointerCaptured: pointerCaptured);

            _pressed.Clear();
            _released.Clear();
            _repeated.Clear();
            _mousePressed.Clear();
            _mouseReleased.Clear();
            _textInput.Clear();
            _lastMouse = live;     // the live position, so captured deltas keep following the virtual cursor
            _lastMousePoints = points;
            _lastCaptured = pointerCaptured;
            // Only a frame that actually read a cursor primes the delta. A window that opens with no mouse
            // attached must still report a zero delta on the first frame one shows up.
            if (hasMouse) _cursorSampled = true;
            _wheelAccum = 0f;
            _horizontalWheelAccum = 0f;
            return input;
        }

        internal readonly record struct PointerMotion(
            Vector2 RelativePoints, Vector2 RelativePixels, Vector2? AnchorPixels, bool Reset);

        // Framebuffer pixels per window point, with a default or non-positive component read as 1 so a delta
        // never divides by zero.
        static Vector2 PointsScale(Vector2 scale) =>
            new(scale.X > 0f ? scale.X : 1f, scale.Y > 0f ? scale.Y : 1f);
    }
}
