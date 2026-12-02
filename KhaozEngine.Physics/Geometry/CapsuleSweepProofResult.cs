using System;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

/// <summary>Combines complete leaf sweep proofs into a bound on the earliest contact.</summary>
internal struct CapsuleSweepProofResult(double length)
{
    internal static double Length(Vector3 displacement) => Math.Sqrt((double)displacement.X * displacement.X +
        (double)displacement.Y * displacement.Y + (double)displacement.Z * displacement.Z);
    bool _hit;
    float _lower = float.PositiveInfinity, _upper = float.PositiveInfinity, _error;

    internal bool IsResolved => float.IsFinite((float)length);

    internal bool Add(in CapsuleSweepResult leaf)
    {
        if (!leaf.IsComplete || leaf.CertifiedErrorMetres > CapsuleGeneralSweepPolicy.MaximumErrorMetres) return false;
        _error = MathF.Max(_error, leaf.CertifiedErrorMetres);
        if (leaf.Status == CapsuleSweepStatus.Clear) return leaf.ClearThroughDistance == (float)length;
        if (leaf.ImpactDistance is not float impact || impact > length || leaf.ClearThroughDistance > length) return false;
        _hit = true;
        _lower = MathF.Min(_lower, leaf.ClearThroughDistance);
        _upper = MathF.Min(_upper, impact);
        return true;
    }

    internal CapsuleSweepResult Publish() => _hit ? new(CapsuleSweepStatus.Hit, _lower, _upper, _error)
        : new(CapsuleSweepStatus.Clear, (float)length, null, _error);
}
