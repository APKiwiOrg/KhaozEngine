using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Terrain;

internal static unsafe class TerrainNativeCover
{
    internal static khaoz_terrain_candidate CreateCandidate(int x, int z, int seed, float spacing)
    {
        khaoz_terrain_candidate candidate;
        TerrainNativeView.Check(khaoz_terrain_cover_candidate(x, z, seed, spacing, &candidate));
        GroundCoverCandidateEvaluator.CountChannels(0x03);
        return candidate;
    }

    internal static float Channel(int x, int z, int seed, int channel)
    {
        float value;
        TerrainNativeView.Check(khaoz_terrain_cover_channel(x, z, seed, channel, &value));
        GroundCoverCandidateEvaluator.CountChannels(1u << channel);
        return value;
    }

    internal static khaoz_terrain_cover_decision Decide(GroundCoverCandidateEvaluator settings,
        float[] modelWeights, float totalWeight, GroundCoverCandidate candidate, GroundCoverSample? sample)
    {
        var address = candidate.Describe();
        khaoz_terrain_cover_surface surface = default;
        if (sample is { } value)
        {
            surface.present = 1;
            surface.height = value.Height;
            surface.density = value.Density;
            surface.normal = TerrainNativeView.ToNative(value.Normal);
        }

        khaoz_terrain_cover_decision decision;
        fixed (float* weights = modelWeights)
        {
            var desc = new khaoz_terrain_cover_desc
            {
                byte_size = (uint)sizeof(khaoz_terrain_cover_desc),
                abi_version = KHAOZ_NATIVE_ABI_VERSION,
                scale_min = settings.ScaleMin,
                scale_max = settings.ScaleMax,
                root_offset = settings.RootOffset,
                total_weight = totalWeight,
                model_weights = weights,
                model_count = (uint)modelWeights.Length,
            };
            int status = khaoz_terrain_cover_decide(&desc, &address, &surface, &decision);
            if (status == (int)khaoz_status_code.KHAOZ_ERROR_INVALID_ARGUMENT)
                throw new System.ArgumentException("Ground cover surface samples require finite height, upward normal and density from 0 through 1.", nameof(sample));
            TerrainNativeView.Check(status);
        }
        GroundCoverCandidateEvaluator.CountChannels(decision.evaluated_channels);
        return decision;
    }
}
