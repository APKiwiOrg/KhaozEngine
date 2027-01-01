using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Windowing;

namespace KhaozEngine.Tests.Gui;

/// <summary>A mouse and a keyboard that a detail case moves by itself.</summary>
internal sealed class DetailHand
{
    private readonly CanvasRecordScene _scene;

    internal DetailHand(CanvasRecordScene scene)
    {
        _scene = scene;
        State = scene.Input(new(-10));
        Away();
    }

    internal Pointer Pointer { get; } = new();
    internal InputManager Input { get; } = new();
    internal InputState State { get; private set; }

    internal void Away() => Move(new(-10));

    internal void Move(Vector2 place, bool down = false, bool edge = false, bool release = false, Key? key = null, float scroll = 0)
    {
        State = _scene.Input(place, down, edge, release, key, scroll);
        Pointer.Update(State);
        Input.Update(State);
    }

    internal void Swipe(Vector2 place, float travel, PointerGestureInputPhase phase)
    {
        HashSet<Key> keys = [];
        HashSet<MouseButton> buttons = [];
        var sample = new PointerGestureSample(PointerGestureKind.PreciseScroll, PointerGestureSource.Synthetic, phase, place, new(0, travel));
        State = new(new PointerGestureFrame([sample]), 0, Vector2.Zero, Vector2.One, keys, keys, keys, buttons, buttons, place, Vector2.Zero, 0, _scene.Width, _scene.Height);
        Pointer.Update(State);
        Input.Update(State);
    }

    internal void Press(Vector2 place) => Move(place, down: true, edge: true);

    internal void Release(Vector2 place) => Move(place, release: true);
}
