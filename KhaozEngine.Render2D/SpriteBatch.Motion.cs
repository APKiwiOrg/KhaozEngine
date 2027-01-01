using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Render2D;

public sealed partial class SpriteBatch
{
    private CanvasRows? _motionRows;
    private CanvasPassSpace _motionSpace;
    private int _motionStart;

    internal bool BeginMotion(Rect bounds, Vector2 offsetPixels, float strength)
    {
        if (_motionRows is not null) return false;
        if (!_runs.AllItems.IsEmpty) FlushCore();
        var rows = OpenCanvas(out _motionSpace);
        if (rows is null || !_motionSpace.Transform.IsIdentity) return false;
        _motionRows = rows;
        _motionStart = rows.Written.Length;
        Vector2 origin = MotionPoint(new(bounds.X, bounds.Y)), size = new Vector2(bounds.Width, bounds.Height) * _motionSpace.Scale;
        rows.BeginLayer(new(origin.X, origin.Y, size.X, size.Y), strength,
            Matrix3x2.CreateTranslation(MathF.Round(offsetPixels.X), MathF.Round(offsetPixels.Y)), atRest: true);
        return true;
    }

    internal bool EndMotion()
    {
        if (_motionRows is not { } rows) return false;
        _motionRows = null;
        var target = ((IGpuCommandListNativeRecording)_cl).FramebufferForNativeRecording!;
        rows.FitMotionLayer(_motionStart, new(target.Width, target.Height));
        rows.EndLayer();
        return true;
    }

    internal void CancelMotion()
    {
        if (_motionRows is not { } rows) return;
        rows.DropLayerStart(_motionStart);
        _motionRows = null;
    }

    private Vector2 MotionPoint(Vector2 at) => at * _motionSpace.Scale + _motionSpace.Offset;

    private bool MotionSprite(Texture2D texture, Vector2 tl, Vector2 tr, Vector2 br, Vector2 bl, Vector4 uv,
        Vector4 top, Vector4 bottom, Vector2 mode)
    {
        CanvasRows rows = _motionRows!;
        if (mode == Vector2.Zero && top == bottom && _blend == BlendMode.Alpha &&
            tl.X == bl.X && tr.X == br.X && tl.Y == tr.Y && bl.Y == br.Y && br.X >= tl.X && br.Y >= tl.Y &&
            Vector4.Max(top, Vector4.One) == Vector4.One && Vector4.Clamp(uv, Vector4.Zero, Vector4.One) == uv &&
            NativeCanvas.Token(texture.Handle) != 0)
        {
            // Hardware triangle coverage rounds to the same pixel centres as the sprite pass.
            uint picture = rows.Tables.Picture(texture.Handle, _sampler == _linearSampler);
            CanvasVertex a = new(MotionPoint(tl), new(uv.X, uv.Y), top), b = new(MotionPoint(tr), new(uv.Z, uv.Y), top);
            CanvasVertex c = new(MotionPoint(br), new(uv.Z, uv.W), top), d = new(MotionPoint(bl), new(uv.X, uv.W), top);
            rows.Triangle(a, b, c, picture);
            rows.Triangle(a, c, d, picture);
            _stats.Quads++;
            return true;
        }
        CancelMotion();
        return false;
    }
}
