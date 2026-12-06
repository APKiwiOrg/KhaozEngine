namespace KhaozEngine.Render3D.Internal
{
    /// <summary>GLSL point shadow sources shared by prepared foliage and pulled coverage.</summary>
    internal static partial class ShaderSources
    {
        const string PointShadowUniformBlockHead = @"layout(set=0, binding=0) uniform U {
    mat4 LightVp;             // world (render space) -> this face's atlas cell, clip-corrected by the caller
    vec4 LightPosRadius;      // xyz = light position in render space, w = light radius (the far plane)
    vec4 Noise;               // x = this light's dissolve noise scale, yzw = this frame's render origin
";

        const string PointShadowCasterUniformBlock = PointShadowUniformBlockHead + @"    vec4 Near;                // x = the light's near radius in metres (0 = nothing cleared), yzw unused
    vec4 ExclusionMin;        // xyz = low corner of the exclusion box in render space, w unused
    vec4 ExclusionMax;        // xyz = high corner. Low past high (the packed default) is the EMPTY box
};
";

        public const string PointShadowRigidVert = @"#version 450
" + PointShadowCasterUniformBlock + @"layout(location=0) in vec3 Position;
layout(location=1) in vec3 Normal;
layout(location=2) in vec4 Color;
layout(location=3) in vec2 TexCoord;
layout(location=4) in vec4 Tangent;
layout(location=5) in vec4 IModel0;
layout(location=6) in vec4 IModel1;
layout(location=7) in vec4 IModel2;
layout(location=8) in vec4 IModel3;
layout(location=9) in vec4 ITint;
layout(location=10) in vec4 IEmissive;
layout(location=11) in vec4 ISpecParams;
layout(location=0) out vec3 vWorldPos;
void main() {
    mat4 Model = mat4(IModel0, IModel1, IModel2, IModel3);
    vec4 world = Model * vec4(Position, 1.0);
    // Negligible-but-live sink over the otherwise-unread inputs, so SPIRV-Cross keeps the HLSL vertex-input
    // signature gap-free (TEXCOORD0..11, no hole) - see the note above and ShaderSources.Shadow.cs.
    float sink = Normal.x + Color.x + TexCoord.x + Tangent.x + ITint.x + IEmissive.x + ISpecParams.x;
    world.x += sink * 1e-30;
    vWorldPos = world.xyz;
    gl_Position = LightVp * world;
}";

        const string PointShadowDistanceWrite =
            @"    float toLight = length(vWorldPos - LightPosRadius.xyz);
    if (toLight < Near.x) discard;
    if (all(greaterThanEqual(vWorldPos, ExclusionMin.xyz)) && all(lessThanEqual(vWorldPos, ExclusionMax.xyz)))
        discard;
    float dist = toLight / max(LightPosRadius.w, 1e-4);
    oDist = vec4(clamp(dist, 0.0, 1.0), 0.0, 0.0, 1.0);";

        public const string PointShadowRigidFrag = @"#version 450
" + PointShadowCasterUniformBlock + @"layout(location=0) in vec3 vWorldPos;
layout(location=0) out vec4 oDist;            // single R32F target: .r carries distance / radius
void main() {
" + PointShadowDistanceWrite + @"
}";

        const string PointShadowDissolveInputs = @"layout(location=0) in vec3 vWorldPos;
layout(location=1) in vec3 vNoisePos;
layout(location=2) in vec2 vDissolve;
layout(location=3) in float vDissolveComplement;
layout(location=0) out vec4 oDist;
float pdhash(vec3 p) { return fract(sin(dot(p, vec3(12.9898, 78.233, 37.719))) * 43758.5453); }
float pdnoise(vec3 p) {
    vec3 i = floor(p); vec3 f = fract(p); f = f * f * (3.0 - 2.0 * f);
    float n000 = pdhash(i + vec3(0,0,0)), n100 = pdhash(i + vec3(1,0,0));
    float n010 = pdhash(i + vec3(0,1,0)), n110 = pdhash(i + vec3(1,1,0));
    float n001 = pdhash(i + vec3(0,0,1)), n101 = pdhash(i + vec3(1,0,1));
    float n011 = pdhash(i + vec3(0,1,1)), n111 = pdhash(i + vec3(1,1,1));
    return mix(mix(mix(n000, n100, f.x), mix(n010, n110, f.x), f.y),
               mix(mix(n001, n101, f.x), mix(n011, n111, f.x), f.y), f.z);
}
";

        const string PointShadowDissolveFragPrologue = @"#version 450
" + PointShadowCasterUniformBlock + PointShadowDissolveInputs;

        public const string PointShadowSkinnedDissolveFrag = PointShadowDissolveFragPrologue + @"
void main() {
    // Gated exactly like ModelFrag: threshold 0 writes unconditionally, so an instance carrying no dissolve
    // records the same distance this pipeline's plain sibling would.
    if (vDissolve.x > 0.0 || vDissolveComplement > 0.5) {
        float threshold = clamp(vDissolve.x, 0.0, 1.0);
        float mask = pdnoise(vNoisePos);
        bool keep = vDissolveComplement > 0.5 ? mask < threshold : mask >= threshold;
        if (!keep) discard;
    }
" + PointShadowDistanceWrite + @"
}";

        public const string PointShadowSkinnedDissolveInvertedFrag = PointShadowDissolveFragPrologue + @"
void main() {
    if (vDissolve.x > 0.0) {
        float threshold = clamp(vDissolve.x, 0.0, 1.0);
        float mask = pdnoise(vNoisePos);
        if (mask >= 1.0 - threshold) discard;     // keep the complement of the plain half's keep-set
    }
" + PointShadowDistanceWrite + @"
}";
    }
}
