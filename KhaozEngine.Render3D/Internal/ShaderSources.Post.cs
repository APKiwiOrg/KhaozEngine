namespace KhaozEngine.Render3D.Internal
{
    /// <summary>GLSL overlay, outline and transition shaders and their shared fullscreen vertex stage.</summary>
    internal static partial class ShaderSources
    {

        // ---- Translucent unlit overlay mesh (collision proxies, nav/AoI/chunk-bounds later). Drawn INTO the model
        //      MRT (still bound) after the beams and before the post chain, with the depth test on (less-equal, no
        //      write) so a proxy is occluded by nearer scene geometry but still blends over farther geometry. Colour
        //      comes straight from the mesh's per-vertex ModelVertex.Color (unlit), alpha via the blend. ONE dynamic
        //      UBO per draw carries BOTH the frame ViewProj and the per-draw World (a single 128-byte slot selected
        //      by a dynamic offset). This deliberately does NOT split ViewProj/World into two UBO bindings: Veldrid/
        //      SPIRV-Cross on Metal mis-bound a SECOND uniform buffer in a set (it read the first buffer's bytes -
        //      the same trap the splat/model passes fold around by using one UBO), so both matrices ride in one
        //      buffer. The vertex layout declares the full ModelVertex (locations 0..4) so the same GPU vertex buffer
        //      the model pass uses binds unchanged, and only Position (0) and Color (2) carry any meaning here (the
        //      rest are held live by the sink below). Writes all 3 MRT targets so the SPIR-V output count matches
        //      the framebuffer. Only colour matters (attachments 1 and 2 use a PreserveDestination blend, so the
        //      meshes' normal/depth reach the edge pass untouched).
        //
        //      D3D11/FXC/WARP HAZARD (load-bearing sink below): with only Position and Color read for real,
        //      SPIRV-Cross dropped Normal (1), TexCoord (3) and Tangent (4) and emitted a HOLED vertex input
        //      signature, TEXCOORD0 then TEXCOORD2. FXC and WARP miscompile a holed TEXCOORD sequence SILENTLY,
        //      which is the class of defect that blanked the model and splat passes' colour (see the note above
        //      ShadowDepthVert) and blew the terrain to flat white (see ShaderSources.Terrain.cs). The FXC
        //      validation gate's first Windows run (cross-platform-gpu run 30798302196) caught this one before it
        //      could corrupt a frame. The `sink` reads every declared input with a negligible live weight, so
        //      SPIRV-Cross keeps a CONTIGUOUS TEXCOORD0..4 signature matching the declared vertex layout. Do NOT
        //      remove the sink or any of its reads. ----
        public const string OverlayUnlitVert = @"#version 450
layout(set=0, binding=0) uniform Draw { mat4 ViewProj; mat4 World; };
layout(location=0) in vec3 Position;
layout(location=1) in vec3 Normal;
layout(location=2) in vec4 Color;
layout(location=3) in vec2 TexCoord;
layout(location=4) in vec4 Tangent;
layout(location=0) out vec4 vColor;
void main() {
    vec4 world = World * vec4(Position, 1.0);
    // Negligible-but-live sink over the otherwise-unread per-vertex inputs, the same one ShadowDepthVert carries,
    // so SPIRV-Cross keeps the HLSL vertex-input signature gap-free (TEXCOORD0..4, no hole) and FXC/WARP cannot
    // miscompile it. The sink is the input SUM (NOT statically zero, so the optimizer cannot fold it away and drop
    // the inputs) scaled by 1e-30, numerically negligible in world space, and the projected position is unchanged
    // to the bit. See the hazard note above.
    float sink = Normal.x + TexCoord.x + Tangent.x;
    world.x += sink * 1e-30;
    gl_Position = ViewProj * world;
    vColor = Color;
}";

        public const string OverlayUnlitFrag = @"#version 450
layout(location=0) in vec4 vColor;
layout(location=0) out vec4 oColor;
layout(location=1) out vec4 oNormal;
layout(location=2) out vec4 oDepth;
void main() {
    oColor = vColor;       // alpha via the AlphaBlend attachment on target 0
    oNormal = vec4(0.0);   // discarded (PreserveDestination blend on attachment 1)
    oDepth  = vec4(0.0);   // discarded (PreserveDestination blend on attachment 2)
}";

        // ---- Shared fullscreen triangle ----
        public const string FullscreenVert = @"#version 450
layout(location=0) out vec2 vUv;
void main() {
    vec2 p = vec2((gl_VertexIndex << 1) & 2, gl_VertexIndex & 2);
    vUv = p;
    gl_Position = vec4(p * 2.0 - 1.0, 0.0, 1.0);
}";

        // ---- Depth/normal edge outline ----
        // Historical Bug B fix: sampling ColorTex, NormalTex, DepthTex in binding order kept the retired Veldrid
        // Metal binder aligned with SPIRV-Cross. The old Depth-before-Normal order swapped their inputs and made
        // the normal-edge term read depth data. Native Metal authors indices and needs no sample-order rule.
        // The source below retains the proven output and its existing hash.
        // Fix C: under perspective the stored z/w is non-linear, so a fixed threshold pops on zoom/distance.
        // Linearize to view-space eye distance (Thresh.zw = near/far) and compare a depth delta RELATIVE to view
        // depth. Orthographic (Texel.z == 0) keeps the original raw abs(d-d0) > Thresh.x test, byte-identical.
        // linearizeDepth mirrors OutlineMath.LinearizeDepth (keep in sync).
        public const string EdgeFrag = @"#version 450
layout(set=0, binding=0) uniform texture2D ColorTex;
layout(set=0, binding=1) uniform texture2D NormalTex;
layout(set=0, binding=2) uniform texture2D DepthTex;
layout(set=0, binding=3) uniform sampler Samp;
layout(set=0, binding=4) uniform Edge { vec4 OutlineColor; vec4 Texel; vec4 Thresh; vec4 Fade; };
// Texel.xy=1/size, .z=isPerspective, .w=distanceFadeOn; Thresh.x=depth, .y=normal, .z=near, .w=far;
// Fade.x=start, .y=end, .z=MRT-flip parity: the chain source (ColorTex or a ping) flips vertically once per
// preceding fullscreen pass, while NormalTex/DepthTex are raw MRT attachments that never do. When an odd
// number of chain passes ran before this one (Fade.z=1, computed CPU-side per mode), sample normal/depth at
// the V-flipped coordinate so the edge field stays aligned with the image it outlines.
layout(location=0) in vec2 vUv;
layout(location=0) out vec4 oColor;
float linearizeDepth(float d, float near, float far) { return (near * far) / (far - d * (far - near)); }
void main() {
    vec2 nuv = (Fade.z > 0.5) ? vec2(vUv.x, 1.0 - vUv.y) : vUv;
    // Up-front, in binding order (Color, Normal, Depth) - see Bug B note above.
    vec4 baseSrc = texture(sampler2D(ColorTex, Samp), vUv);
    vec3 base = baseSrc.rgb;
    vec3 n0 = texture(sampler2D(NormalTex, Samp), nuv).rgb * 2.0 - 1.0;
    float d0 = texture(sampler2D(DepthTex, Samp), nuv).r;

    bool persp = Texel.z > 0.5;
    float near = Thresh.z, far = Thresh.w;
    vec2 ex = vec2(Texel.x, 0.0), ey = vec2(0.0, Texel.y);

    // Four-neighbour samples (binding order preserved: Normal first, then Depth).
    vec3 nL = texture(sampler2D(NormalTex, Samp), nuv - ex).rgb * 2.0 - 1.0;
    vec3 nR = texture(sampler2D(NormalTex, Samp), nuv + ex).rgb * 2.0 - 1.0;
    vec3 nU = texture(sampler2D(NormalTex, Samp), nuv + ey).rgb * 2.0 - 1.0;
    vec3 nD = texture(sampler2D(NormalTex, Samp), nuv - ey).rgb * 2.0 - 1.0;
    float dL = texture(sampler2D(DepthTex, Samp), nuv - ex).r;
    float dR = texture(sampler2D(DepthTex, Samp), nuv + ex).r;
    float dU = texture(sampler2D(DepthTex, Samp), nuv + ey).r;
    float dD = texture(sampler2D(DepthTex, Samp), nuv - ey).r;

    float edge = 0.0;
    // Normal-crease edge: fire if ANY neighbour's geometric normal turns by more than the threshold. Flat
    // surfaces (constant normal) never fire. This catches interior creases the depth term misses.
    if ((1.0 - dot(nL, n0)) > Thresh.y || (1.0 - dot(nR, n0)) > Thresh.y ||
        (1.0 - dot(nU, n0)) > Thresh.y || (1.0 - dot(nD, n0)) > Thresh.y) edge = 1.0;

    float lin0 = persp ? linearizeDepth(d0, near, far) : d0;
    if (persp) {
        // Perspective depth edge: a SECOND difference (Laplacian) of view-space depth, relative to depth. It is
        // ~0 on smooth surfaces - including a steep grazing ground plane (constant slope => zero curvature), which
        // a first difference floods - and spikes at silhouettes / occlusion steps. Stable at any zoom.
        float lL = linearizeDepth(dL, near, far), lR = linearizeDepth(dR, near, far);
        float lU = linearizeDepth(dU, near, far), lD = linearizeDepth(dD, near, far);
        float lap = max(abs(lL + lR - 2.0 * lin0), abs(lU + lD - 2.0 * lin0));
        if (lap > Thresh.x * lin0) edge = 1.0;
        if (Texel.w > 0.5) edge *= 1.0 - smoothstep(Fade.x, Fade.y, lin0);   // optional distance fade (default off)
    } else {
        // Ortho: raw linear z/w, per-neighbour first difference (UNCHANGED, byte-identical to the original loop).
        if (abs(dL - d0) > Thresh.x || abs(dR - d0) > Thresh.x ||
            abs(dU - d0) > Thresh.x || abs(dD - d0) > Thresh.x) edge = 1.0;
    }

    oColor = vec4(mix(base, OutlineColor.rgb, edge), baseSrc.a); // preserve background alpha marker
}";

        // ---- Teleport transition: solid fullscreen fill (HardBlink) ----
        // A fullscreen quad of Fill.rgb at opacity Fill.a, drawn OVER the final image with standard src-alpha blend
        // (so result = fill*a + dst*(1-a)). Orientation-independent (no texture sample). Only ever drawn when a
        // transition is active with Cover > 0, so a frame with no active transition is byte-identical to before.
        public const string TransitionSolidFrag = @"#version 450
layout(set=0, binding=0) uniform Fill { vec4 ColorAlpha; }; // rgb = fill colour, a = opacity (the transition's Cover)
layout(location=0) in vec2 vUv;
layout(location=0) out vec4 oColor;
void main() { oColor = ColorAlpha; }";

        // ---- Teleport transition: frozen-frame crossfade (CameraDissolve) ----
        // Samples the captured pre-teleport frame (a raw copy of the resolved ColorTex) and draws it OVER the live
        // final image at opacity Params.x (the frozen weight = Cover), with src-alpha blend: result = frozen*Cover +
        // live*(1-Cover). The V flip is constant: the frozen texture is a ColorTex copy, and a fullscreen pass reading
        // ColorTex needs the same single flip the final blit applies to a ColorTex source so it lands upright.
        public const string TransitionCrossfadeFrag = @"#version 450
layout(set=0, binding=0) uniform texture2D Src;
layout(set=0, binding=1) uniform sampler Samp;
layout(set=0, binding=2) uniform Params { vec4 P; }; // P.x = frozen-frame opacity (the transition's Cover)
layout(location=0) in vec2 vUv;
layout(location=0) out vec4 oColor;
void main() {
    vec2 suv = vec2(vUv.x, 1.0 - vUv.y);   // match the blit's ColorTex flip so the frozen frame aligns with the target
    vec4 s = texture(sampler2D(Src, Samp), suv);
    oColor = vec4(s.rgb, P.x);
}";
    }
}
