namespace KhaozEngine.Render3D.Internal
{
    /// <summary>Shared GLSL fullscreen vertex stage for ambient occlusion, target outlines and temporal passes.</summary>
    internal static partial class ShaderSources
    {
        public const string FullscreenVert = @"#version 450
layout(location=0) out vec2 vUv;
void main() {
    vec2 p = vec2((gl_VertexIndex << 1) & 2, gl_VertexIndex & 2);
    vUv = p;
    gl_Position = vec4(p * 2.0 - 1.0, 0.0, 1.0);
}";
    }
}
