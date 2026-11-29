#version 450
layout(set=0, binding=0) uniform texture2D SceneDepth;
layout(set=0, binding=1) uniform texture2D MotionTex;
layout(set=0, binding=2) uniform sampler Samp;
// The member is TemporalDepthStoreUniforms.GlslMembers, documented on the struct's field.
layout(set=0, binding=3) uniform DepthStore {
    vec4 CurrentDepth;
};
layout(location=0) in vec2 vUv;
layout(location=0) out vec4 oDepth;

const float MotionSentinel = 60000.0;
const float BackgroundLinearDepth = 1.0e30;
// The largest finite half float. A history texel outside it is not finite, and a scene colour is held inside it before
// the luma weighting, where an infinity would become NaN.
const float HalfMax = 65504.0;
// View distance from NDC depth: perspective as OutlineMath.LinearizeDepth, orthographic linear between near and far.
// depthParams = (1 for perspective else 0, near, far, 0).
float temporalLinearDepth(float ndcDepth, vec4 depthParams) {
    return depthParams.x > 0.5
        ? (depthParams.y * depthParams.z) / (depthParams.z - ndcDepth * (depthParams.z - depthParams.y))
        : depthParams.y + ndcDepth * (depthParams.z - depthParams.y);
}
// A texel's view distance from its motion and its NDC depth. Background is read from the motion sentinel on the x
// channel alone, because the depth attachment is cleared to the background colour, not to the far plane. Both the
// resolve's and the depth store's uniforms name their depth parameters CurrentDepth.
float temporalViewDepth(vec2 motion, float ndcDepth) {
    return abs(motion.x) > MotionSentinel ? BackgroundLinearDepth : temporalLinearDepth(ndcDepth, CurrentDepth);
}

void main() {
    ivec2 texel = ivec2(gl_FragCoord.xy);
    float ndcDepth = texelFetch(sampler2D(SceneDepth, Samp), texel, 0).r;
    vec2 motion = texelFetch(sampler2D(MotionTex, Samp), texel, 0).rg;
    float viewDepth = temporalViewDepth(motion, ndcDepth);
    oDepth = vec4(viewDepth + vUv.x * 1.0e-30, 0.0, 0.0, 1.0);   // the vUv read changes no output
}