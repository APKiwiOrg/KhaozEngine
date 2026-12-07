namespace KhaozEngine.Render3D.Internal;

internal static class FrozenTemporalUniformDeclarations
{
    internal const string Resolve = @"
    mat4 CurrentToPrevious;
    mat4 BackgroundToPrevious;
    mat4 PreviousProjection;
    vec4 Sizes;
    vec4 Jitter;
    vec4 CurrentDepth;
    vec4 Params;
";
    internal const string DepthStore = @"
    vec4 CurrentDepth;
";
    internal const string Visibility = "vec4 PreviousJitter;";
}
