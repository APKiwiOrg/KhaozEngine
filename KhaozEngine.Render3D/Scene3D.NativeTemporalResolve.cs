using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Internal;
using static KhaozEngine.Native.Interop.khaoz_render_temporal_entry;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    khaoz_render_temporal_resolve_settings? CaptureTemporalResolvePacket(int width, int height)
    {
        if (!_frameResolves) return null;
        var packet = new khaoz_render_temporal_resolve_settings { internal_bloom = InternalBloomWanted ? 1u : 0u };
        if (!_resolveThisRender) return packet;
        var bias = TemporalMipBias.For(true, _frameViewLatchedThisFrame ? _frameDisplayOverInternal : DisplayOverInternalRatio,
            Post.Temporal.MipBiasOffset);
        packet.entry = (uint)(ChooseTemporalEntry() == TemporalResolveEntry.Fused
            ? KHAOZ_RENDER_TEMPORAL_ENTRY_FUSED : KHAOZ_RENDER_TEMPORAL_ENTRY_SPLIT);
        packet.sharpness = Post.Temporal.ResolvedSharpness;
        packet.mip_bias = bias.X;
        packet.mip_scale = bias.Y;
        packet.camera_travel = _historyView is { } last
            ? TemporalResolveMath.CameraTravel(_currentFrameView.View, last.RebasedTo(_currentFrameView.RenderOrigin).View)
            : 0f;
        packet.counts_requested = _temporalCountsRequested && width > 0 && height > 0 ? 1u : 0u;
        return packet;
    }
}
