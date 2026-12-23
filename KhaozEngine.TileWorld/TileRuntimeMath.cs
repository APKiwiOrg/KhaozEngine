using System.Numerics;
using System.Runtime.Intrinsics;

namespace KhaozEngine.TileWorld;

/// <summary>Which of its forms this .NET runtime takes in the managed clearance check, found by what they answer.</summary>
internal static class TileRuntimeMath
{
    /// <summary>Whether a vector multiply-add rounds once, which decides the bits of Vector3.Transform.</summary>
    internal static readonly bool FusedSteps =
        Vector128.MultiplyAddEstimate(Vector128.Create(1.0000001f), Vector128.Create(1.0000001f), Vector128.Create(-1.0000002f))
            .GetElement(0) != 0f;

    /// <summary>Whether Matrix4x4.Invert takes its SSE form. The other one leaves a negative zero here.</summary>
    internal static readonly bool SseInverse =
        Matrix4x4.Invert(Matrix4x4.Identity, out Matrix4x4 inverse) && !float.IsNegative(inverse.M12);
}
