using System.Runtime.Intrinsics;

namespace KhaozEngine.Render3D.Internal;

internal static class NativeFrameMath
{
    internal static readonly uint FusedTransforms =
        Vector128.MultiplyAddEstimate(Vector128.Create(1.0000001f), Vector128.Create(1.0000001f),
            Vector128.Create(-1.0000002f)).GetElement(0) != 0 ? 1u : 0u;
}
