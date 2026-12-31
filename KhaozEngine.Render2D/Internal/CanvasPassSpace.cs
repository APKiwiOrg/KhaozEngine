using System;
using System.Numerics;
using KhaozEngine.Primitives;

namespace KhaozEngine.Render2D.Internal;

internal enum CanvasPassRefusal
{
    NonAffineProjection,
}

internal sealed class CanvasPassException(CanvasPassRefusal reason)
    : InvalidOperationException("The canvas requires a finite affine SpriteBatch projection.")
{
    internal CanvasPassRefusal Reason { get; } = reason;
}

internal readonly record struct CanvasPassSpace(Vector2 Scale, Vector2 Offset, Matrix3x2 Transform)
{
    internal static CanvasPassSpace FromProjection(Matrix4x4 projection, IDesignViewport? viewport, uint width, uint height)
    {
        if (projection.M14 != 0 || projection.M24 != 0 || projection.M34 != 0 || projection.M44 != 1)
            throw new CanvasPassException(CanvasPassRefusal.NonAffineProjection);

        float halfWidth = width * 0.5f, halfHeight = height * 0.5f;
        Matrix3x2 device = new(projection.M11 * halfWidth, -projection.M12 * halfHeight,
            projection.M21 * halfWidth, -projection.M22 * halfHeight,
            (projection.M41 + 1) * halfWidth, (1 - projection.M42) * halfHeight);
        Vector2 scale = viewport is null ? Vector2.One : new(viewport.ScaleX, viewport.ScaleY);
        Vector2 offset = viewport is null ? Vector2.Zero : new(viewport.OffsetX, viewport.OffsetY);
        var basis = Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(offset);
        if (!Matrix3x2.Invert(basis, out Matrix3x2 inverse) ||
            !float.IsFinite(device.M11) || !float.IsFinite(device.M12) ||
            !float.IsFinite(device.M21) || !float.IsFinite(device.M22) ||
            !float.IsFinite(device.M31) || !float.IsFinite(device.M32))
            throw new CanvasPassException(CanvasPassRefusal.NonAffineProjection);

        Matrix3x2 transform = inverse * device;
        // Suppress only the roundoff introduced by projecting a viewport to clip space and back.
        if (device.M12 == 0 && device.M21 == 0 &&
            Near(device.M11, scale.X) && Near(device.M22, scale.Y) &&
            Near(device.M31, offset.X, width) && Near(device.M32, offset.Y, height))
            transform = Matrix3x2.Identity;
        return new(scale, offset, transform);
    }

    private static bool Near(float first, float second, float extent = 1) =>
        MathF.Abs(first - second) <= MathF.Max(extent, MathF.Abs(second)) * 0.0000002f;
}
