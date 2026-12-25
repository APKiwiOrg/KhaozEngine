using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    ulong _foliageKeys;

    void PrepareNativeFoliage(NativeSceneRenderer native)
    {
        foreach (var draw in _foliageDraws)
            if (FoliageDrawValid(draw)) native.Assets.LoadFoliage(draw.Batch);
    }
}
