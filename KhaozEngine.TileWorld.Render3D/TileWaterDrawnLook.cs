using KhaozEngine.Render3D;

namespace KhaozEngine.TileWorld;

/// <summary>The one look every authored water plane of a view is drawn in, with the wave width it needs a proof for.</summary>
internal sealed class TileWaterDrawnLook(ITileWorldWaterTriangleOpticsScene? scene)
{
    internal WaterLook? Drawn { get; private set; }

    /// <summary>The wave width of the drawn look. A field that was proven for less is not submitted.</summary>
    internal float Padding { get; private set; }

    internal bool Certified { get; private set; } = true;

    /// <summary>The scene's reason for an uncertified look.</summary>
    internal WaterOpticsSurfaceFailure Refusal { get; private set; }

    internal void Update(WaterLook? live)
    {
        Drawn = live;
        if (scene is null) return;
        Certified = scene.TryGetWaterOpticsPadding(live, out float padding, out WaterOpticsSurfaceFailure reason);
        Refusal = Certified ? default : reason;
        if (Certified) Padding = padding;
    }
}
