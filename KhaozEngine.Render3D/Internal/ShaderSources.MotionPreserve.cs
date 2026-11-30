namespace KhaozEngine.Render3D.Internal;

/// <summary>GLSL silhouette fragment with a destination-preserving motion output.</summary>
internal static partial class ShaderSources
{
    static string PreservingMotion(string fragment) => ShaderText.BeforeEndOfMain(
        ShaderText.After(fragment, DepthOutputGlsl, "\nlayout(location=3) out vec4 oMotion;"),
        "    oMotion = vec4(0.0);   // discarded (PreserveDestination blend on attachment 3)\n");

    public static readonly string SilhouetteMotionFrag = PreservingMotion(SilhouetteFrag);
}
