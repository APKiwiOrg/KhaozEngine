using System;
using System.Numerics;

namespace KhaozEngine.Tests.WorldData.TerrainOracle
{
    internal static class TerrainRaycast
    {
        const int BisectIterations = 24;
        public static bool Raycast(TerrainField field, Vector3 origin, Vector3 direction, float maxDistance,
            out Vector3 hit, float step = 0.25f, int bisectIterations = BisectIterations)
        {
            ArgumentNullException.ThrowIfNull(field);
            return Raycast(field.SampleHeight, origin, direction, maxDistance, out hit, step, bisectIterations);
        }
        public static bool Raycast(Func<float, float, float> heightAt, Vector3 origin, Vector3 direction,
            float maxDistance, out Vector3 hit, float step = 0.25f, int bisectIterations = BisectIterations)
        {
            ArgumentNullException.ThrowIfNull(heightAt);
            if (float.IsNaN(step)) throw new ArgumentOutOfRangeException(nameof(step), step, "step must not be NaN.");
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(step);
            if (float.IsNaN(maxDistance)) throw new ArgumentOutOfRangeException(nameof(maxDistance), maxDistance, "maxDistance must not be NaN.");
            ArgumentOutOfRangeException.ThrowIfNegative(bisectIterations);

            if (origin.Y - heightAt(origin.X, origin.Z) <= 0f)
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
                if (t <= prevT) t = maxDistance;
            }

            hit = default;
            return false;
        }
    }
}
