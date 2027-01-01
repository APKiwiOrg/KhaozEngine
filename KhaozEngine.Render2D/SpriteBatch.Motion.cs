using System;
using System.Numerics;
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
        rows.BeginLayer(MotionPixels(new(bounds.X, bounds.Y), new(bounds.Width, bounds.Height)), strength,
            Matrix3x2.CreateTranslation(MathF.Round(offsetPixels.X), MathF.Round(offsetPixels.Y)), atRest: true);
        return true;
    }

    internal bool EndMotion()
    {
        if (_motionRows is not { } rows) return false;
        _motionRows = null;
        rows.FitMotionLayer(_motionStart);
        rows.EndLayer();
        return true;
    }

    internal void CancelMotion()
    {
        if (_motionRows is not { } rows) return;
        rows.DropLayerStart(_motionStart);
        _motionRows = null;
    }

    private Vector4 MotionPixels(Vector2 at, Vector2 size)
    {
        at = at * _motionSpace.Scale + _motionSpace.Offset;
        size *= _motionSpace.Scale;
        return new(at.X, at.Y, size.X, size.Y);
    }

    private bool MotionSprite(Texture2D texture, Vector2 tl, Vector2 tr, Vector2 br, Vector2 bl, Vector4 uv,
        Vector4 top, Vector4 bottom, Vector2 mode)
    {
        CanvasRows rows = _motionRows!;
        if (mode == Vector2.Zero && top == bottom && _blend == BlendMode.Alpha &&
            tl.X == bl.X && tr.X == br.X && tl.Y == tr.Y && bl.Y == br.Y && br.X >= tl.X && br.Y >= tl.Y &&
            NativeCanvas.Token(texture.Handle) != 0)
        {
            rows.Picture(MotionPixels(tl, br - tl), uv, top, rows.Tables.Picture(texture.Handle, _sampler == _linearSampler));
            _stats.Quads++;
            return true;
        }
        CancelMotion();
        return false;
    }
}
