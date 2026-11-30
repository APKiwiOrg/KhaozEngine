namespace KhaozEngine.Render3D.Internal;

/// <summary>
/// The temporal variants of the two ground passes (TEMPORAL-FOUNDATIONS-DESIGN section 3). Ground never moves,
/// so its previous clip position is its world position under last frame's view-projection: camera-only motion. The
/// motion block sits at set 2, after the ground's frame and material sets. Part of the <see cref="ShaderSources"/> partial.
/// </summary>
internal static partial class ShaderSources
{
    /// <summary>TileGroundVert with motion, the pair after its eight outputs at 8 and 9.</summary>
    public static readonly string TileGroundMotionVert = ShaderText.BeforeEndOfMain(
        ShaderText.After(TileGroundVert, "layout(location=7) out float vOverlaySlot;", @"
layout(set=2, binding=0) uniform MotionFrame {" + MotionFrameMembersGlsl + @"};
layout(location=8) out vec4 vCurClip;
layout(location=9) out vec4 vPrevClip;"),
        @"    vCurClip = CurViewProj * world;
    vPrevClip = MotionParams.x > 0.5 ? PrevViewProj * world : vCurClip;
");

    /// <summary>TileGroundReliefFrag with motion, the pair at 8 and 9. It pairs with <see cref="TileGroundMotionVert"/>,
    /// because the relief fragment reads exactly the plain fragment's interpolants.</summary>
    public static readonly string TileGroundReliefMotionFrag = MotionFragment(TileGroundReliefFrag, 8);

    /// <summary>TileGroundReliefHexFrag with motion, the pair at 8 and 9, also with <see cref="TileGroundMotionVert"/>.</summary>
    public static readonly string TileGroundReliefHexMotionFrag = MotionFragment(TileGroundReliefHexFrag, 8);
}
