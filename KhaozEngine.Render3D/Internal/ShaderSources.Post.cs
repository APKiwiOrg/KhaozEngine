namespace KhaozEngine.Render3D.Internal
{
    /// <summary>GLSL overlay and transition shaders and the shared legacy fullscreen vertex stage.</summary>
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
