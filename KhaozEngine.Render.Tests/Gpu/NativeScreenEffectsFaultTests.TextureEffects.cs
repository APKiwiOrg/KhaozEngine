using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    [NativeRendererFaultTheory]
    [InlineData(122)]
    public void RefusedTextureUploadLeavesItsSlotAvailableForRetry(byte fault)
    {
        using var gpu = OpenForOneRenderer();
        using var rig = new Rig(gpu, 48);
        var scene = rig.Scene;
        var previous = scene.LoadTexture([255, 255, 255, 255], 1, 1, TextureMipPolicy.None);
        var before = rig.Live();
        var pixels = NativeRendererTextureEffectsTests.SheetPixels();
        rig.Control(fault);
        var refusal = Assert.Throws<NativeRendererException>(() => scene.LoadTexture(pixels, 128, 128,
            TextureMipPolicy.AtlasGrid(4, 4)));
        Assert.Equal(NativeRendererRefusal.AssetGpuFailure, refusal.Reason);
        Assert.Equal(NativeRendererAssetKind.Texture, refusal.AssetKind);
        Assert.Equal(before, rig.Live());

        var retry = scene.LoadTexture(pixels, 128, 128, TextureMipPolicy.AtlasGrid(4, 4));
        Assert.Equal(previous.ListIndex + 1, retry.ListIndex);
        Assert.NotEqual(0ul, scene.NativeTextureToken(retry));
        scene.UnloadTexture(retry);
        rig.Record();
        rig.Close();
    }
}
