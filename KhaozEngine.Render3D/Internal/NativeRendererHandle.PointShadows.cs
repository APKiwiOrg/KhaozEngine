using System;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal;

internal sealed unsafe partial class NativeRendererHandle
{
    internal khaoz_render_point_shadow_layout BeginPointShadows(khaoz_render_point_shadow_settings settings)
    {
        RequireAssetOwner();
        khaoz_render_point_shadow_layout layout;
        khaoz_render_refusal refusal;
        int status = KhaozNative.khaoz_render_begin_point_shadows(Token, &settings, &layout, &refusal);
        GC.KeepAlive(this);
        new NativeRenderFailure(status, refusal, Backend).ThrowIfFailed();
        return layout;
    }

    internal int CopyPointShadowAtlas(bool transient, Span<byte> destination)
    {
        RequireAssetOwner();
        uint size;
        khaoz_render_refusal refusal;
        int status;
        fixed (byte* bytes = destination)
            status = KhaozNative.khaoz_render_copy_point_shadow_atlas(
                Token, bytes, (uint)destination.Length, &size, transient ? 1u : 0u, &refusal);
        GC.KeepAlive(this);
        new NativeRenderFailure(status, refusal, Backend).ThrowIfFailed();
        return checked((int)size);
    }
}
