using System;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal readonly record struct CapsuleSweepSourceSample(Vector3 Centre, Vector3 Axis, bool IsResolved = true)
{
    internal static bool TryCreate(in InstalledSweepLeaf leaf, Vector3 centre, Vector3 delta,
        float fraction, out CapsuleSweepSourceSample sample)
    {
        sample = default;
        return leaf.SampleSource is { } source && source(leaf, centre, delta, fraction, out sample);
    }
}

internal static class CapsuleSweepSourceWitness
{
    internal static double? Find(in InstalledSweepLeaf leaf, Vector3 centre, float radius, float half,
        Vector3 delta, double length, in CapsuleSweepResult forward, ref CapsuleSweepWork work, CapsuleSweepProofScratch scratch,
        bool cylindricalSide = false)
    {
        if (!leaf.Map.IsExactlyRigid || forward.Status != CapsuleSweepStatus.Hit || forward.ImpactDistance is not float impact) return null;
        float upper = length == 0 ? 0 : (float)Math.Min(1, impact / length);
        float middle = length == 0 ? 0 : (float)Math.Min(1, ((double)forward.ClearThroughDistance + impact) / (2 * length));
        // The upper proposal, bracket midpoint and immediate entering neighbor are
        // existence witnesses only. The operational pass still proves every earlier cell.
        for (int candidate = 0; candidate < 3; candidate++)
        {
            float fraction = candidate == 0 ? upper : candidate == 1 ? middle : FloatUlp.Up(upper);
            if (fraction > 1 || (candidate > 0 && fraction == upper)) continue;
            if (!CapsuleSweepSourceSample.TryCreate(leaf, centre, delta, fraction, out var sample)) return null;
            for (int feature = 0; feature < (cylindricalSide ? 1 : leaf.Geometry.FeatureCount); feature++)
                for (int axis = 0; axis < 3; axis++)
                {
                    if (!work.Feature()) return null;
                    if (!CapsuleSweepFeatureDistance.TryBuild(leaf, feature, axis, centre, radius, half,
                        Vector3.Zero, scratch, out var regime, sample, cylindricalSide) || regime.Empty) continue;
                    if (CapsuleSweepFeaturePolynomial.TryFirstContact(regime, 0, 0, 1, ref work, scratch.Exact,
                        out _, out double? contact) && contact == 0) return fraction;
                    if (work.Exhausted) return null;
                }
            if (length == 0) break;
        }
        if (length == 0) return null;
        InstalledSweepLeaf forwardLeaf = leaf with { Operational = false };
        for (int feature = 0; feature < (cylindricalSide ? 1 : leaf.Geometry.FeatureCount); feature++)
            for (int axis = 0; axis < 3; axis++)
            {
                if (!work.Feature()) return null;
                if (!CapsuleSweepFeatureDistance.TryBuild(forwardLeaf, feature, axis, centre, radius, half,
                    delta, scratch, out var regime, cylindricalSide: cylindricalSide) || regime.Empty) continue;
                GeometryInterval a = scratch.Exact.Bounds(regime.A), b = scratch.Exact.Bounds(regime.B);
                if (!a.IsResolved || a.Lower <= 0) continue;
                // A quadratic minimum proposes a sample for an isolated tangency. Its
                // rounded quotient proves nothing until the actual source feature below
                // supplies a closed contact witness through the existing exact predicate.
                GeometryInterval quotient = b.Multiply(GeometryInterval.Exact(-1)).Divide(a.Multiply(GeometryInterval.Exact(2)));
                if (!quotient.IsResolved) continue;
                float fraction = (float)(quotient.Lower + (quotient.Upper - quotient.Lower) * 0.5);
                if (!CapsuleSweepSourceSample.TryCreate(leaf, centre, delta, fraction, out var sample)) continue;
                if (!work.Feature()) return null;
                if (CapsuleSweepFeatureDistance.TryBuild(leaf, feature, axis, centre, radius, half,
                    Vector3.Zero, scratch, out var source, sample, cylindricalSide) && !source.Empty &&
                    CapsuleSweepFeaturePolynomial.TryFirstContact(source, 0, 0, 1, ref work, scratch.Exact,
                        out _, out double? contact) && contact == 0) return fraction;
                if (work.Exhausted) return null;
            }
        return null;
    }
}
