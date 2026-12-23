using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    long _nativeAoBytes;

    int PacketColorAttachments
    {
        get
        {
            bool motion = TemporalActive;
            bool visibility = (motion || _requestLitVisibility) && _gd.Capabilities.MaxColorAttachments >= 5;
            return 3 + (motion ? 1 : 0) + (visibility ? 1 : 0);
        }
    }

    (int Width, int Height, int ColorAttachments) PacketAmbientOcclusionLayout() =>
        (_currentFrameView.Width, _currentFrameView.Height, PacketColorAttachments);

    // Read from the settings a view captures, so both packet writers answer alike whatever targets exist.
    AmbientOcclusionStatus PacketAmbientOcclusion()
    {
        var requested = RequestedAmbientOcclusion(Post.Hdr.Enabled, ResolvedMsaaSamples() > 1, PacketColorAttachments);
        return requested == AmbientOcclusionStatus.Active && _failedAoLayout == PacketAmbientOcclusionLayout()
            ? AmbientOcclusionStatus.ResourceUnavailable
            : requested;
    }

    khaoz_render_ambient_occlusion CaptureAmbientOcclusionPacket()
    {
        if (PacketAmbientOcclusion() != AmbientOcclusionStatus.Active) return default;
        var packed = new khaoz_render_ambient_occlusion
        {
            radius = Post.AmbientOcclusion.RadiusMeters,
            strength = Post.AmbientOcclusion.Strength,
        };
        if (!Matrix4x4.Invert(_currentFrameView.JitteredProjection, out var inverse)) return packed;
        packed.has_inverse_projection = 1;
        Put(packed.inverse_projection, inverse);
        return packed;
    }

    void ConfigureNativeAmbientOcclusion()
    {
        var status = PacketAmbientOcclusion();
        if (status != AmbientOcclusionStatus.ResourceUnavailable)
        {
            _failedAoLayout = null;
            AmbientOcclusionFailure = null;
        }
        EffectiveAmbientOcclusion = status;
        _nativeAoBytes = status == AmbientOcclusionStatus.Active
            ? OpaqueAmbientOcclusion.PayloadBytes(_currentFrameView.Width, _currentFrameView.Height) : 0;
    }

    void PublishNativeAmbientOcclusionRefusal(NativeSceneRenderer native)
    {
        if (EffectiveAmbientOcclusion != AmbientOcclusionStatus.Active ||
            native.ReadAmbientOcclusionFailure() is not { } failure) return;
        _failedAoLayout = PacketAmbientOcclusionLayout();
        AmbientOcclusionFailure = failure;
        EffectiveAmbientOcclusion = AmbientOcclusionStatus.ResourceUnavailable;
        _nativeAoBytes = 0;
        ReportAmbientOcclusionRefusal(failure);
    }
}
