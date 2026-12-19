using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal;

internal static class NativeShadowMath
{
    private static readonly uint FusedTransforms =
        Vector128.MultiplyAddEstimate(Vector128.Create(1.0000001f), Vector128.Create(1.0000001f),
            Vector128.Create(-1.0000002f)).GetElement(0) != 0 ? 1u : 0u;

    internal static void Write(ref khaoz_render_shadow_settings shadow, in Matrix4x4 viewProjection,
        Vector3 lightDirection)
    {
        shadow.fused_transforms = FusedTransforms;
        shadow.has_inverse_view_projection = Matrix4x4.Invert(viewProjection, out var inverseViewProjection) ? 1u : 0u;
        Put(shadow.inverse_view_projection, inverseViewProjection);

        Vector3 direction = lightDirection.LengthSquared() > 1e-8f ? Vector3.Normalize(lightDirection) : -Vector3.UnitY;
        Vector3 up = MathF.Abs(Vector3.Dot(direction, Vector3.UnitY)) > 0.98f ? Vector3.UnitZ : Vector3.UnitY;
        Matrix4x4 rotation = Matrix4x4.CreateLookAt(-direction, Vector3.Zero, up);
        Matrix4x4.Invert(rotation, out var inverseRotation);
        Put(shadow.light_direction, direction);
        Put(shadow.light_rotation, rotation);
        Put(shadow.inverse_light_rotation, inverseRotation);
    }

    private static void Put<T>(Span<float> target, in T value) where T : unmanaged =>
        MemoryMarshal.Write(MemoryMarshal.AsBytes(target), in value);
}
