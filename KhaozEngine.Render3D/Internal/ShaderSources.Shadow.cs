namespace KhaozEngine.Render3D.Internal
{
    /// <summary>GLSL cascade fragments shared by foliage and pulled coverage.</summary>
    internal static partial class ShaderSources
    {
        public const string ShadowDepthFrag = @"#version 450
layout(location=0) in float vLightDepth;
layout(location=0) out vec4 oDepth;               // single R32F target: .r carries the caster's light-space depth
void main() {
    // Per-fragment near-plane pancake: a caster up-light of the near plane records AT it (depth 0), which shadows
    // every receiver below it, instead of being clipped away. Keeps the atlas a [0,1] depth map, and is exact
    // (the varying carries the true interpolated depth, so only the clamped part is flattened).
    oDepth = vec4(max(vLightDepth, 0.0), 0.0, 0.0, 1.0);
}";

        const string ShadowDissolveFragPrologue = @"#version 450
layout(location=0) in float vLightDepth;
layout(location=1) in vec3 vNoisePos;
layout(location=2) in vec2 vDissolve;
layout(location=3) in float vDissolveComplement;
layout(location=0) out vec4 oDepth;
float dhash(vec3 p) { return fract(sin(dot(p, vec3(12.9898, 78.233, 37.719))) * 43758.5453); }
float dnoise(vec3 p) {
    vec3 i = floor(p); vec3 f = fract(p); f = f * f * (3.0 - 2.0 * f);
    float n000 = dhash(i + vec3(0,0,0)), n100 = dhash(i + vec3(1,0,0));
    float n010 = dhash(i + vec3(0,1,0)), n110 = dhash(i + vec3(1,1,0));
    float n001 = dhash(i + vec3(0,0,1)), n101 = dhash(i + vec3(1,0,1));
    float n011 = dhash(i + vec3(0,1,1)), n111 = dhash(i + vec3(1,1,1));
    return mix(mix(mix(n000, n100, f.x), mix(n010, n110, f.x), f.y),
               mix(mix(n001, n101, f.x), mix(n011, n111, f.x), f.y), f.z);
}
";

        public const string SkinnedShadowDepthDissolveFrag = ShadowDissolveFragPrologue + @"
void main() {
    // Gated exactly like ModelFrag: threshold 0 writes depth unconditionally, so an instance carrying no dissolve
    // records the same depth this pipeline's plain sibling would.
    if (vDissolve.x > 0.0 || vDissolveComplement > 0.5) {
        float threshold = clamp(vDissolve.x, 0.0, 1.0);
        float mask = dnoise(vNoisePos);
        bool keep = vDissolveComplement > 0.5 ? mask < threshold : mask >= threshold;
        if (!keep) discard;
    }
    oDepth = vec4(max(vLightDepth, 0.0), 0.0, 0.0, 1.0);   // near-plane pancake, as ShadowDepthFrag
}";

        public const string SkinnedShadowDepthDissolveInvertedFrag = ShadowDissolveFragPrologue + @"
void main() {
    if (vDissolve.x > 0.0) {
        float threshold = clamp(vDissolve.x, 0.0, 1.0);
        float mask = dnoise(vNoisePos);
        if (mask >= 1.0 - threshold) discard;     // keep the complement of the plain half's keep-set
    }
    oDepth = vec4(max(vLightDepth, 0.0), 0.0, 0.0, 1.0);   // near-plane pancake, as ShadowDepthFrag
}";
    }
}
