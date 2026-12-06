using System.Collections.Generic;
using KhaozEngine.Render3D.Internal;
using static KhaozEngine.Render3D.Internal.ShaderSources;

namespace KhaozEngine.Tests.Render3D;

/// <summary>Legacy GLSL pairs for the pinned SPIRV-Cross MSL archive.</summary>
internal static class HistoricalCoveragePrograms
{
    public static IEnumerable<object[]> Programs()
    {
        yield return ["main", CoverageModelVert, ShaderSources.SkinnedModelFrag];
        yield return ["dissolve", CoverageModelVert, ShaderSources.SkinnedModelDissolveFrag];
        yield return ["motion", CoverageModelMotionVert, ShaderSources.SkinnedModelMotionFrag];
        yield return ["motion-dissolve", CoverageModelMotionVert, ShaderSources.SkinnedModelDissolveMotionFrag];
        yield return ["cascade", CoverageCascadeVert, ShaderSources.ShadowDepthFrag];
        yield return ["cascade-dissolve", CoverageCascadeDissolveVert, ShaderSources.SkinnedShadowDepthDissolveFrag];
        yield return ["cascade-complement", CoverageCascadeDissolveVert, ShaderSources.SkinnedShadowDepthDissolveInvertedFrag];
        yield return ["point", CoveragePointVert, ShaderSources.PointShadowRigidFrag];
        yield return ["point-dissolve", CoveragePointDissolveVert, ShaderSources.PointShadowSkinnedDissolveFrag];
        yield return ["point-complement", CoveragePointDissolveVert, ShaderSources.PointShadowSkinnedDissolveInvertedFrag];
        yield return ["outline-full", CoverageOutlineVert, ShaderSources.TargetOutlineFullMaskFrag];
        yield return ["outline-visible", CoverageOutlineVert, ShaderSources.TargetOutlineVisibleMaskFrag];
    }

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


    // One header decision chooses both the table and payload. No input assembler attributes are declared.
    internal const string CoveragePulling = @"
layout(std430, set=2, binding=0) readonly buffer CoverageCurrent { uint coverageCurrent[]; };
layout(std430, set=2, binding=1) readonly buffer CoverageStatic { uint coverageStatic[]; };
layout(set=2, binding=2) uniform CoverageDraw { uvec4 coverageDraw; mat4 coveragePreviousModel; };
layout(std430, set=2, binding=3) readonly buffer CoveragePrevious { uint coveragePrevious[]; };
struct CoverageVertex { vec3 position; vec3 normal; vec4 color; vec2 uv; vec4 tangent; };
float coverageDot4(vec4 a, vec4 b) {
    precise float x = a.x * b.x;
    precise float y = a.y * b.y;
    precise float z = a.z * b.z;
    precise float w = a.w * b.w;
    precise float xy = x + y;
    precise float xyz = xy + z;
    precise float xyzw = xyz + w;
    return xyzw;
}
vec4 coverageTransform(mat4 m, vec4 v) {
    float x = coverageDot4(vec4(m[0][0], m[1][0], m[2][0], m[3][0]), v);
    float y = coverageDot4(vec4(m[0][1], m[1][1], m[2][1], m[3][1]), v);
    float z = coverageDot4(vec4(m[0][2], m[1][2], m[2][2], m[3][2]), v);
    float w = coverageDot4(vec4(m[0][3], m[1][3], m[2][3], m[3][3]), v);
    return vec4(x, y, z, w);
}
bool coverageSeedPrevious() { return coverageDraw.y != 0u; }
vec3 coveragePreviousPosition() {
    uint index = coverageStatic[uint(gl_VertexIndex) + coverageDraw.z];
    uint base = coverageDraw.w + index * 16u;
    return vec3(uintBitsToFloat(coveragePrevious[base]), uintBitsToFloat(coveragePrevious[base+1u]), uintBitsToFloat(coveragePrevious[base+2u]));
}
CoverageVertex coverageVertex() {
    uint index = coverageStatic[uint(gl_VertexIndex) + coverageDraw.z];
    uint base = coverageDraw.x + index * 16u;
    CoverageVertex v;
    v.position = vec3(uintBitsToFloat(coverageCurrent[base]), uintBitsToFloat(coverageCurrent[base+1u]), uintBitsToFloat(coverageCurrent[base+2u]));
    v.normal = vec3(uintBitsToFloat(coverageCurrent[base+3u]), uintBitsToFloat(coverageCurrent[base+4u]), uintBitsToFloat(coverageCurrent[base+5u]));
    v.color = vec4(uintBitsToFloat(coverageCurrent[base+6u]), uintBitsToFloat(coverageCurrent[base+7u]), uintBitsToFloat(coverageCurrent[base+8u]), uintBitsToFloat(coverageCurrent[base+9u]));
    v.uv = vec2(uintBitsToFloat(coverageCurrent[base+10u]), uintBitsToFloat(coverageCurrent[base+11u]));
    v.tangent = vec4(uintBitsToFloat(coverageCurrent[base+12u]), uintBitsToFloat(coverageCurrent[base+13u]), uintBitsToFloat(coverageCurrent[base+14u]), uintBitsToFloat(coverageCurrent[base+15u]));
    return v;
}
";

    static readonly string CoverageModelHeader = SkinnedModelVert[..SkinnedModelVert.IndexOf("// This CASTER", System.StringComparison.Ordinal)]
        + CoveragePulling + @"
layout(location=0) out vec3 vNormalW;
layout(location=1) out vec4 vColor;
layout(location=2) out vec3 vWorldPos;
layout(location=3) out vec2 vUv;
layout(location=4) out vec4 vTint;
layout(location=5) out vec4 vEmissive;
layout(location=6) out vec4 vSpecParams;
layout(location=7) out vec4 vTangent;
layout(location=8) out float vDynamic;
layout(location=9) out vec3 vDissolve;";

    const string CoverageModelBody = @"
void main() {
    CoverageVertex v = coverageVertex();
    vec4 world = coverageTransform(Model, vec4(v.position, 1.0));
    vec4 clip = coverageTransform(ViewProj, world);
    gl_Position = clip;
    vNormalW = normalize(mat3(Model) * v.normal);
    vColor = v.color; vWorldPos = world.xyz; vUv = v.uv;
    vTint = P[0]; vEmissive = P[1]; vSpecParams = P[2];
    vTangent = vec4(mat3(Model) * v.tangent.xyz, v.tangent.w);
    vDynamic = P[3].x;
    vDissolve = vec3(P[3].z, P[3].w, P[3].y);
";

    internal static readonly string CoverageModelVert = CoverageModelHeader + CoverageModelBody + "}";

    internal const string CoverageOutlineVert = @"#version 450
layout(set=0, binding=0) uniform Draw { mat4 ViewProj; mat4 World; vec4 Params; vec4 RenderOrigin; };
" + CoveragePulling + @"
layout(location=0) out vec2 vUv;
layout(location=1) out vec3 vWorldPos;
void main() {
    CoverageVertex v = coverageVertex();
    vec4 world = coverageTransform(World, vec4(v.position, 1.0));
    vec4 clip = coverageTransform(ViewProj, world);
    gl_Position = clip;
    vUv = v.uv;
    vWorldPos = world.xyz + RenderOrigin.xyz;
}";
    internal static readonly string CoverageCascadeVert = @"#version 450
layout(set=0, binding=0) uniform VBlock {
    mat4 LightMvp; mat4 Model; vec4 RenderOrigin; vec4 DissolveParams;
};
" + CoveragePulling.Replace("set=2", "set=1", System.StringComparison.Ordinal) + @"
layout(location=0) out float vLightDepth;
void main() {
    CoverageVertex v = coverageVertex();
    vec4 clip = coverageTransform(LightMvp, vec4(v.position, 1.0));
    vLightDepth = clip.z / clip.w;
    clip.z = max(clip.z, 0.0);
    gl_Position = clip;
}";

    internal static readonly string CoverageCascadeDissolveVert = @"#version 450
layout(set=0, binding=0) uniform VBlock {
    mat4 LightMvp; mat4 Model; vec4 RenderOrigin; vec4 DissolveParams;
};
" + CoveragePulling.Replace("set=2", "set=1", System.StringComparison.Ordinal) + @"
layout(location=0) out float vLightDepth;
layout(location=1) out vec3 vNoisePos;
layout(location=2) out vec2 vDissolve;
layout(location=3) out float vDissolveComplement;
void main() {
    CoverageVertex v = coverageVertex();
    vec4 local = vec4(v.position, 1.0);
    vec4 clip = coverageTransform(LightMvp, local);
    vLightDepth = clip.z / clip.w;
    clip.z = max(clip.z, 0.0);
    gl_Position = clip;
    vec4 world = coverageTransform(Model, local);
    vNoisePos = (world.xyz + RenderOrigin.xyz) * DissolveParams.x;
    vDissolve = vec2(DissolveParams.y, 0.0);
    vDissolveComplement = DissolveParams.z;
}";

    internal const string CoveragePointVert = @"#version 450
" + PointShadowCasterUniformBlock + @"
layout(set=1, binding=0) uniform Caster { mat4 Model; vec4 Dissolve; };
" + CoveragePulling + @"
layout(location=0) out vec3 vWorldPos;
void main() {
    CoverageVertex v = coverageVertex();
    vec4 world = coverageTransform(Model, vec4(v.position, 1.0));
    gl_Position = coverageTransform(LightVp, world);
    vWorldPos = world.xyz;
}";

    internal const string CoveragePointDissolveVert = @"#version 450
" + PointShadowCasterUniformBlock + @"
layout(set=1, binding=0) uniform Caster { mat4 Model; vec4 Dissolve; };
" + CoveragePulling + @"
layout(location=0) out vec3 vWorldPos;
layout(location=1) out vec3 vNoisePos;
layout(location=2) out vec2 vDissolve;
layout(location=3) out float vDissolveComplement;
void main() {
    CoverageVertex v = coverageVertex();
    vec4 world = coverageTransform(Model, vec4(v.position, 1.0));
    gl_Position = coverageTransform(LightVp, world);
    vWorldPos = world.xyz;
    vNoisePos = (world.xyz + Noise.yzw) * Noise.x;
    vDissolve = vec2(Dissolve.x, 0.0);
    vDissolveComplement = Dissolve.y;
}";

    internal static readonly string CoverageModelMotionVert = CoverageModelHeader + @"
layout(set=3, binding=0) uniform MotionFrame {" + MotionFrameMembersGlsl + @"};
layout(location=10) out vec4 vCurClip;
layout(location=11) out vec4 vPrevClip;" + CoverageModelBody + @"
    mat4 previousModel = coverageSeedPrevious() ? Model : coveragePreviousModel;
    vec4 previousWorld = coverageTransform(previousModel, vec4(coveragePreviousPosition(), 1.0));
    vCurClip = coverageTransform(CurViewProj, world);
    vPrevClip = MotionParams.x > 0.5 ? coverageTransform(PrevViewProj, previousWorld) : vCurClip;
}";
}
