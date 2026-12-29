using KhaozEngine.Render3D;

namespace KhaozEngine.TileWorld;

/// <summary>The one look every authored water plane of a view is drawn in. A look with wider waves than the drawn
/// fields were proven for becomes the target, and the view changes to it in one frame once all of them cover it.</summary>
internal sealed class TileWaterDrawnLook(ITileWorldWaterTriangleOpticsScene? scene)
{
    // The effective look the view last drew and the one it moves to. Swapped, never written while planes carry it.
    WaterLook _held = new(), _next = new();

    internal WaterLook? Drawn { get; private set; }

    /// <summary>The wave width of the drawn look. A field that was proven for less is not submitted.</summary>
    internal float Padding { get; private set; }

    /// <summary>The wave width the drawn fields are being proven for, null when the live look is drawn.</summary>
    internal float? Target { get; private set; }

    /// <summary>The wave width of every proof that is captured now.</summary>
    internal float ProofPadding => Target ?? Padding;

    internal bool Certified { get; private set; } = true;

    /// <summary>The scene's reason for an uncertified look.</summary>
    internal WaterOpticsSurfaceFailure Refusal { get; private set; }

    /// <summary>Takes the live look when <paramref name="covered"/>, the narrowest proof in use, allows it.
    /// <paramref name="retarget"/> drops an unfinished target for the live look.</summary>
    internal void Update(WaterLook? live, float covered, bool retarget)
    {
        if (scene is null)
        {
            Drawn = live;
            return;
        }
        Certified = scene.TryGetWaterOpticsPadding(live, out float padding, out WaterOpticsSurfaceFailure reason);
        Refusal = Certified ? default : reason;
        if (!Certified)
        {
            Drawn = live;
            Target = null;
            return;
        }
        if (padding > covered)
        {
            if (Target is { } reached && reached <= covered)
            {
                (_held, _next) = (_next, _held);
                Padding = reached;
                Target = null;
            }
            Drawn = _held;
            if (Target is not null && !retarget) return;
            Target = padding;
            // A scene that cannot state its look has given none to keep either.
            if (scene.TryResolveWaterLook(live, _next)) return;
        }
        Drawn = live;
        Padding = padding;
        Target = null;
        scene.TryResolveWaterLook(live, _held);
    }
}
