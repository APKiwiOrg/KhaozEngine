using System;

namespace KhaozEngine.Render3D.Internal;

internal sealed partial class NativeSceneAssets
{
    sealed class StagedWaterField(NativeRendererHandle renderer) : StagedField(renderer)
    {
        protected override void Unpublish(ulong token) => Renderer.UnpublishWaterField(token);
        protected override void Read(ulong token, Span<byte> destination) => Renderer.ReadWaterField(token, destination);
    }
}
