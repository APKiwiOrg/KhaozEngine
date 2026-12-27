using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    // The cut that the draws of the view were tested against. A camera is caller code and can set another one meanwhile.
    InteriorHeightField? _viewInteriorCut;

    khaoz_render_interior_cut CaptureInteriorCutPacket()
    {
        if (_viewInteriorCut is not { } field) return default;
        var (window, heights) = InteriorCutUniforms.From(field, _currentFrameView.RenderOrigin);
        var packet = new khaoz_render_interior_cut
        {
            field_key = NativeSceneAssets.InteriorFieldKey(field),
            inverse_cell_size = window.Z,
            base_height = heights.X,
            inverse_height_step = heights.Y,
        };
        Put(packet.window_min, new Vector2(window.X, window.Y));
        return packet;
    }

    internal IGpuTexture ManagedInteriorField => ManagedOnly()._model.InteriorResources.Texture;

    internal bool ReadNativeInteriorField(Span<byte> destination) =>
        _nativeRenderer?.Assets.ReadInteriorField(destination) ?? false;
}
