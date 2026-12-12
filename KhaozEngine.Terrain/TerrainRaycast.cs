using System;
using System.Numerics;

namespace KhaozEngine.Terrain
{
    /// <summary>Intersects terrain by fixed-step ray marching and bisection refinement.</summary>
    public static class TerrainRaycast
    {
        const int BisectIterations = 24;

        /// <summary>Marches from the origin toward the terrain up to the given distance in ray units.</summary>
        public static bool Raycast(TerrainField field, Vector3 origin, Vector3 direction, float maxDistance,
            out Vector3 hit, float step = 0.25f, int bisectIterations = BisectIterations)
        {
            ArgumentNullException.ThrowIfNull(field);
            Validate(maxDistance, step, bisectIterations);
            using var read = field.View.Read();
            if (!read.RequiresManaged)
                return read.Raycast(origin, direction, maxDistance, out hit, step, bisectIterations);

            float originHeight = TerrainManagedExtensions.SampleHeight(in read, read.Sculpt, origin.X, origin.Z);
            return RaycastCore(field.SampleHeight, origin, direction, maxDistance, out hit, step, bisectIterations,
                originHeight);
        }

        /// <summary>Marches and refines against a caller-supplied height function.</summary>
        public static bool Raycast(Func<float, float, float> heightAt, Vector3 origin, Vector3 direction,
            float maxDistance, out Vector3 hit, float step = 0.25f, int bisectIterations = BisectIterations)
        {
            ArgumentNullException.ThrowIfNull(heightAt);
            Validate(maxDistance, step, bisectIterations);
            return RaycastCore(heightAt, origin, direction, maxDistance, out hit, step, bisectIterations);
        }

        private static bool RaycastCore(Func<float, float, float> heightAt, Vector3 origin, Vector3 direction,
            float maxDistance, out Vector3 hit, float step, int bisectIterations, float? originHeight = null)
        {
            if (origin.Y - (originHeight ?? heightAt(origin.X, origin.Z)) <= 0f)
            {
                hit = origin;
                return true;
            }

            float prevT = 0f;
            float t = step;

            while (prevT < maxDistance)
            {
                if (t > maxDistance) t = maxDistance;

                Vector3 pos = origin + direction * t;
                float diff = pos.Y - heightAt(pos.X, pos.Z);

                if (diff <= 0f)
                {
                    float lo = prevT, hi = t;
                    for (int i = 0; i < bisectIterations; i++)
                    {
                        float mid = 0.5f * (lo + hi);
                        Vector3 midPos = origin + direction * mid;
                        float midDiff = midPos.Y - heightAt(midPos.X, midPos.Z);
                        if (midDiff <= 0f) hi = mid; else lo = mid;
                    }

                    Vector3 result = origin + direction * hi;
                    result.Y = heightAt(result.X, result.Z);
                    hit = result;
                    return true;
                }

                prevT = t;
                t += step;

                // Float accumulation can stall once t is huge relative to step (t + step == t).
                // Jump straight to the final sample so the march always terminates.
                if (t <= prevT) t = maxDistance;
            }

            hit = default;
            return false;
        }

        private static void Validate(float maxDistance, float step, int bisectIterations)
        {
            if (float.IsNaN(step)) throw new ArgumentOutOfRangeException(nameof(step), step, "step must not be NaN.");
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(step);
            if (float.IsNaN(maxDistance)) throw new ArgumentOutOfRangeException(nameof(maxDistance), maxDistance, "maxDistance must not be NaN.");
            ArgumentOutOfRangeException.ThrowIfNegative(bisectIterations);
        }
    }
}
