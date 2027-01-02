using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render2D.Internal;

internal sealed class SpriteBatchCanvas(IGpuDevice device) : IDisposable
{
    private readonly record struct Group(CanvasRows Rows, int BeforeRun);

    private readonly List<Group> _groups = [];
    private readonly CanvasRows _rows = new();
    private NativeCanvasLease? _canvas;
    private IGpuFramebuffer? _target;
    private int _count, _beforeRun, _vertexCount, _start, _scissors, _scissorRows;
    private bool _open, _transformed, _clipped;
    private Matrix3x2 _transform;

    internal int Count => _count;

    internal bool PushScissor((uint X, uint Y, uint Width, uint Height) region)
    {
        // Native scopes also hold widget clips, layers and transforms.
        if (!_open || _transformed || _scissors >= 8) return false;
        _rows.BeginClip(new(region.X, region.Y, region.Width, region.Height));
        _scissors++;
        _scissorRows++;
        return true;
    }

    internal bool PopScissors(int count)
    {
        if (!_open || count > _scissors) return false;
        for (int i = 0; i < count; i++) _rows.EndClip();
        _scissors -= count;
        _scissorRows += count;
        return true;
    }

    internal CanvasRows Open(IGpuFramebuffer target, in CanvasPassSpace space, int beforeRun, int vertexCount,
        (uint X, uint Y, uint Width, uint Height)? clip, out bool opened)
    {
        opened = !_open || _vertexCount != vertexCount;
        if (!opened) return _rows;

        Close();
        _target = target;
        _vertexCount = vertexCount;
        _beforeRun = beforeRun;
        _scissorRows = 0;
        _open = true;
        _clipped = clip.HasValue;
        _transform = space.Transform;
        _transformed = !_transform.IsIdentity;
        if (clip is { } region)
            _rows.BeginClip(new Vector4(region.X, region.Y, region.Width, region.Height));
        if (_transformed) _rows.BeginTransform(_transform);
        _start = _rows.Written.Length;
        return _rows;
    }

    internal void Close()
    {
        if (!_open) return;
        PopScissors(_scissors);
        _open = false;
        if (_rows.Written.Length == _start + _scissorRows)
        {
            _rows.Clear();
            return;
        }

        if (_transformed) EndMapping();
        if (_clipped) _rows.EndClip();
        if (_count == _groups.Count) _groups.Add(new(new CanvasRows(), _beforeRun));
        Group group = _groups[_count];
        _rows.Exchange(group.Rows);
        _groups[_count++] = group with { BeforeRun = _beforeRun };
    }

    private void EndMapping()
    {
        bool turns = _transform.M12 != 0 || _transform.M21 != 0 || _transform.M11 <= 0 || _transform.M22 <= 0;
        // Each axis is drawn at its own size, so the layer needs no more pixels than the target shows.
        Vector2 scale = turns
            ? new(TurnedScale(_transform.M11, _transform.M12), TurnedScale(_transform.M21, _transform.M22))
            : new(_transform.M11, _transform.M22);
        if (!_rows.TextRasterScale(_start, scale, out Vector2 rasterScale) || !turns && rasterScale == scale ||
            !Matrix3x2.Invert(_transform, out Matrix3x2 inverse))
        {
            _rows.EndTransform();
            return;
        }

        var motion = Matrix3x2.CreateScale(Vector2.One / rasterScale) * _transform;
        inverse *= Matrix3x2.CreateScale(rasterScale);
        Vector4 bounds = EnclosingTarget(inverse, _target!.Width, _target.Height);
        _rows.ReplaceTransformWithRestLayer(_start - 1, bounds, motion, rasterScale);
        _rows.EndLayer();
    }

    // In steps, because the length of a turning axis is never quite the same and each scale draws its own letters.
    private static float TurnedScale(float x, float y) =>
        MathF.Max(MathF.Round(new Vector2(x, y).Length() * 256), 1) / 256;

    private static Vector4 EnclosingTarget(Matrix3x2 inverse, uint width, uint height)
    {
        Vector2 origin = inverse.Translation;
        Vector2 right = Vector2.Transform(new(width, 0), inverse);
        Vector2 bottom = Vector2.Transform(new(0, height), inverse);
        Vector2 corner = Vector2.Transform(new(width, height), inverse);
        Vector2 start = Vector2.Min(Vector2.Min(origin, right), Vector2.Min(bottom, corner));
        Vector2 end = Vector2.Max(Vector2.Max(origin, right), Vector2.Max(bottom, corner));
        return new(start.X, start.Y, end.X - start.X, end.Y - start.Y);
    }

    internal int BeforeRun(int index) => _groups[index].BeforeRun;

    internal void Submit(int index, IGpuCommandList commands, IGpuCommandListNativeRecording state,
        (uint X, uint Y, uint Width, uint Height)? clip, Action<CanvasRows>? record)
    {
        IGpuFramebuffer target = _target!;
        try
        {
            if (record is null)
            {
                _canvas ??= NativeCanvasLease.Borrow(device, target.Outputs);
                _canvas.Canvas.Record(commands, target, _groups[index].Rows);
            }
            else
                record(_groups[index].Rows);
        }
        catch
        {
            try { Restore(); }
            catch (Exception) { }
            throw;
        }
        Restore();

        void Restore()
        {
            state.AfterNativeRecording();
            commands.SetFramebuffer(target);
            if (clip is { } region)
                commands.SetScissorRect(0, region.X, region.Y, region.Width, region.Height);
            else
                commands.SetFullScissorRects();
        }
    }

    internal void Reset()
    {
        _rows.Clear();
        for (int index = _count - 1; index >= 0; index--)
        {
            _rows.Exchange(_groups[index].Rows);
            _rows.Clear();
        }
        _count = 0;
        _scissors = 0;
        _open = false;
        _target = null;
    }

    internal void RequireOwnerThread() => _canvas?.RequireOwnerThread();

    public void Dispose()
    {
        _canvas?.Dispose();
        _canvas = null;
        foreach (Group group in _groups) group.Rows.Dispose();
        _rows.Dispose();
    }
}
