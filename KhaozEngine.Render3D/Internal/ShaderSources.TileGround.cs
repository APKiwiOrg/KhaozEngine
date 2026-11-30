namespace KhaozEngine.Render3D.Internal
{
    /// <summary>
    /// The tile-world ground pass (2 of the renderer's shader sources).
    /// Part of the <see cref="ShaderSources"/> partial: see ShaderSources.cs for the shared contract
    /// (GLSL #version 450, cross-compiled at load via the GPU seam's SPIR-V path).
    /// </summary>
    internal static partial class ShaderSources
    {

        // Relief and hex use the tile-ground mesh's packed ModelVertex fields.
        //        Color     = the four blend weights over the tile's four corner material slots
        //        Uv.xy     = corner slots 0 and 1, as floats holding integers, CONSTANT across a triangle
        //        Tangent.x = corner slot 2, Tangent.y = corner slot 3
        //        Tangent.z = the per-vertex brightness jitter, Tangent.w = optional overlay slot + 1 (0 keeps the hard four-layer path)
        //        Normal    = the lattice normal, as today. No normal maps in R5, so the fragment lights off it.
        //      The mesher emits per-triangle vertices, so the four slots are the same at all three corners and
        //      interpolation cannot smear them. The fragment reads each back as int(x + 0.5), the same way the splat
        //      pass reads its packed values.
        //
        //      THE SHARED FRAME BLOCK AT SET 0 BINDING 0 is the only uniform buffer this stage reads, and it is the
        //      same buffer the model pass binds.
        //
        //      HISTORY, because the shape it replaced outlived the backend that needed it. The per-material params
        //      used to be APPENDED to this same block (vec4 TintTiling[64] then vec4 Misc, at offset 1008), so the
        //      whole pipeline bound exactly one uniform buffer. The retired Veldrid Metal backend numbered a
        //      pipeline's buffers by per-kind DECLARATION ORDER, so a stage referencing fewer of them than the
        //      declared array put before it read an index nothing had written: the per-layer tint came back zero
        //      and the ground rendered black. That backend went in 18.0.0, #604 unfolded the splat and skinned
        //      passes, and this one followed as the last combined frame-plus-params buffer in the tree
        //      (https://github.com/APKiwiOrg/KhaozEngine/issues/727). The params are their own fragment-only block
        //      at set 1 now, so nothing per-material is declared here at all.
        //
        //      INTERPOLANT LAYOUT, and it is load-bearing on D3D11 (the FXC rule the terrain pass paid for): the
        //      fragment reads EVERY output this vertex declares, so the pixel-input semantics are gap-free from
        //      location 0 by construction and there is no declared-but-unused output for SPIRV-Cross to drop.
        //        0 vWorldPos, 1 vNormalW, 2 vWeights, 3 vSlots, 4 vJitter, 5 vTint, 6 vEmissive, 7 vOverlaySlot
        //      Do NOT add an output here that the fragment does not read: a hole in that block miscompiles on
        //      FXC/WARP (the highest live interpolant reads garbage and blew the whole terrain to flat white, while
        //      Metal and Vulkan tolerated it). The VERTEX INPUT signature has the same rule from the other side, so
        //      every declared input below is read: locations 11..13 (ISpecParams, IDynamic, IDissolve) are left
        //      undeclared rather than declared and sunk, which leaves them TRAILING unused inputs on the shared
        //      instance layout and is valid on all three backends. ----
        public const string TileGroundVert = @"#version 450
layout(set=0, binding=0) uniform U {
    mat4 ViewProj;
    vec4 LightDir; vec4 LightColor; vec4 Ambient; vec4 Params;
    vec4 FillDir; vec4 FillColor; vec4 CameraPos;
    vec4 PointPosRadius[16];
    vec4 PointColorIntensity[16];
    mat4 ShadowMat[4];     // cascaded shadow tail (offset 688): per-cascade world->light-clip
    vec4 ShadowParams;     // x=cascadeCount, y=strength (0 => shadows off), z=constBias, w=slopeBias
    vec4 ShadowParams2;    // x=texelStep(1/perCascadeRes), y=maxDistance, z=borderFrac, w=cascadeBlendFrac
    vec4 ShadowNormalOffsets; // per-cascade normal-offset world size (texelWorld_i * ShadowNormalOffset): x=c0..w=c3
    vec4 RenderOrigin;     // camera-relative rendering: add to a render-frame position for the ABSOLUTE world one
    vec4 PointShadowParams[16];  // per point light: x = atlas row or -1 for none, y = bias, z = slope bias, w = transient row or -1
    vec4 PointShadowAtlas;       // xy = one atlas texel in UV, z = rows (lights), w = face columns (6)
    vec4 PointShadowFilter;      // x = filter mode (0 hard, 1 soft), y = light size m, z = max penumbra texels, w = face resolution
    vec4 PointShadowTransientAtlas;
    vec4 ClusterDepth;            // x=near, y=far, z=log(far/near), w=1 perspective, 0 orthographic, -1 invalid
    vec4 ClusterCamera;           // xyz = camera forward in the render frame
    vec4 InteriorCutWindow; vec4 InteriorCutHeights;
};
layout(location=0) in vec3 Position;
layout(location=1) in vec3 Normal;
layout(location=2) in vec4 Color;      // the four corner weights
layout(location=3) in vec2 TexCoord;   // corner slots 0, 1
layout(location=4) in vec4 Tangent;    // x,y = corner slots 2 and 3, then z = jitter and w = optional overlay slot + 1
layout(location=5) in vec4 IModel0;
layout(location=6) in vec4 IModel1;
layout(location=7) in vec4 IModel2;
layout(location=8) in vec4 IModel3;
layout(location=9) in vec4 ITint;
layout(location=10) in vec4 IEmissive;
layout(location=0) out vec3 vWorldPos;
layout(location=1) out vec3 vNormalW;
layout(location=2) out vec4 vWeights;
layout(location=3) out vec4 vSlots;
layout(location=4) out float vJitter;
layout(location=5) out vec4 vTint;
layout(location=6) out vec4 vEmissive;
layout(location=7) out float vOverlaySlot;
void main() {
    mat4 Model = mat4(IModel0, IModel1, IModel2, IModel3);
    vec4 world = Model * vec4(Position, 1.0);
    gl_Position = ViewProj * world;
    vWorldPos = world.xyz;
    vNormalW = normalize(mat3(Model) * Normal);
    vWeights = Color;
    vSlots = vec4(TexCoord.x, TexCoord.y, Tangent.x, Tangent.y);
    vJitter = Tangent.z;
    vTint = ITint;
    vEmissive = IEmissive;
    vOverlaySlot = Tangent.w;
}";

    }
}
