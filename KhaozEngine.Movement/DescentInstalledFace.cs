using System;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

/// <summary>The installed address a drifted capture authenticated, and an analytic face's authored triangle in represented order.</summary>
internal sealed class DescentInstalledFace(int leaf, int feature, PhysicsEvidencePoint[] authored)
{
    readonly PhysicsEvidencePoint[] _authored = authored;
    internal int Leaf { get; } = leaf;
    internal int Feature { get; } = feature;
    internal ReadOnlySpan<PhysicsEvidencePoint> Authored => _authored;
}
