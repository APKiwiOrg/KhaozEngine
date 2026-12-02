module "khaoz.sceneanchor";

import khaoz.motion;

public struct SceneAnchorParameters
{
    public float4 Relative;
    public float4 Absolute;
};

public float4x4 anchorViewProjection(float4x4 viewProjection, SceneAnchorParameters anchor)
{
    float4 translation = mul(viewProjection, float4(anchor.Relative.xyz, 1.0));
    viewProjection[0][3] = translation.x;
    viewProjection[1][3] = translation.y;
    viewProjection[2][3] = translation.z;
    viewProjection[3][3] = translation.w;
    return viewProjection;
}

public MotionFrameParameters anchorMotionFrame(MotionFrameParameters motion, SceneAnchorParameters anchor)
{
    motion.CurViewProj = anchorViewProjection(motion.CurViewProj, anchor);
    motion.PrevViewProj = anchorViewProjection(motion.PrevViewProj, anchor);
    return motion;
}
