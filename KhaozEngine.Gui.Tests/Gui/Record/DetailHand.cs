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

    internal void Press(Vector2 place) => Move(place, down: true, edge: true);

    internal void Release(Vector2 place) => Move(place, release: true);
}
