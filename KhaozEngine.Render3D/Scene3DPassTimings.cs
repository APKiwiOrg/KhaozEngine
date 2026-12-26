namespace KhaozEngine.Render3D
{
    /// <summary>CPU milliseconds for the last successful timed view, excluding native record admission, frame target allocation and publication.</summary>
    public readonly struct Scene3DPassTimingsMs
    {
        /// <summary>CPU time in the key-light shadow depth pass, zero for a timed view without that pass.</summary>
        public float ShadowDepthMs { get; }

        /// <summary>CPU time for caustics, opaque lighting and geometry, blob shadows and their depth resolve, and native point shadows.</summary>
        public float ModelMs { get; }

        /// <summary>CPU time for later depth and color resolves, background, ground decals, water, translucent effects and display overlays.</summary>
        public float TransparentsMs { get; }

        /// <summary>Ocean sync stall from <see cref="WaterFrameStats.OceanStallMs"/> when the timed view draws water, zero for dry or native views.</summary>
        public float WaterSyncMs { get; }

        /// <summary>CPU time for temporal resolve, post effects and the scene output blit.</summary>
        public float PostMs { get; }

        internal Scene3DPassTimingsMs(float shadowDepthMs, float modelMs, float transparentsMs, float waterSyncMs, float postMs)
        {
            ShadowDepthMs = shadowDepthMs;
            ModelMs = modelMs;
            TransparentsMs = transparentsMs;
            WaterSyncMs = waterSyncMs;
            PostMs = postMs;
        }
    }
}
