using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Rendering;
using static KhaozEngine.Native.Interop.khaoz_render_point_light_flags;

namespace KhaozEngine.Render3D.Internal;

internal static class NativePointLightPacket
{
    internal static void Write(Span<byte> bytes, ReadOnlySpan<ModelRenderer.PointLightData> lights)
    {
        var rows = MemoryMarshal.Cast<byte, khaoz_render_point_light>(bytes);
        for (int i = 0; i < rows.Length; i++)
            rows[i] = Pack(in lights[i]);
    }

    static khaoz_render_point_light Pack(in ModelRenderer.PointLightData light)
    {
        bool anchored = light.Anchor.HasValue;
        var anchor = light.Anchor.GetValueOrDefault();
        var shadow = anchored ? light.LocalShadow : light.Shadow;
        var row = new khaoz_render_point_light
        {
            anchor_x = anchor.X,
            anchor_y = anchor.Y,
            anchor_z = anchor.Z,
            shadow_key = shadow.Key,
            near_radius = shadow.NearRadius,
            flags = anchored ? (uint)KHAOZ_RENDER_POINT_LIGHT_ANCHORED : 0u,
            shadow_mode = (uint)shadow.Mode,
        };
        var position = anchored ? new Vector4(light.LocalPosition, light.PosRadius.W) : light.PosRadius;
        Write(row.position_radius, position);
        Write(row.color_intensity, light.ColorIntensity);
        Write(row.exclusion_min, shadow.ExclusionMin);
        Write(row.exclusion_max, shadow.ExclusionMax);
        return row;
    }

    static void Write<T>(Span<float> lanes, in T value) where T : unmanaged =>
        MemoryMarshal.Write(MemoryMarshal.AsBytes(lanes), in value);
}
