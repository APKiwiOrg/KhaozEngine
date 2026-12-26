using System;
using System.Numerics;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Tells when the renderer asks for the direction, and when it returns the origin the camera had before a view was prepared.</summary>
internal sealed class HandedBackCamera(IIsoCamera3D inner) : IIsoCamera3D, IRenderOriginAware
{
    readonly IRenderOriginAware _aware = (IRenderOriginAware)inner;
    Vector3 _origin;

    internal Action? HandedBack { get; set; }
    internal Action? DirectionRead { get; set; }

    public Vector3 RenderOrigin
    {
        get => _origin;
        set
        {
            bool returned = value == Vector3.Zero && _origin != value;
            _origin = _aware.RenderOrigin = value;
            if (returned) HandedBack?.Invoke();
        }
    }

    public Matrix4x4 View => inner.View;
    public Matrix4x4 Projection => inner.Projection;
    public Matrix4x4 ViewProjection => inner.ViewProjection;
    public Matrix4x4 AbsoluteViewProjection => _aware.AbsoluteViewProjection;
    public Vector3 Eye => inner.Eye;
    public Vector3 Forward
    {
        get
        {
            DirectionRead?.Invoke();
            return inner.Forward;
        }
    }

    public bool WorldToScreen(Vector3 world, int width, int height, out Vector2 pixel) =>
        inner.WorldToScreen(world, width, height, out pixel);
}
