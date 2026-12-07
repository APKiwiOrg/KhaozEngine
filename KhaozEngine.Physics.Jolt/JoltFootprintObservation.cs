using System;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal sealed record JoltFootprintObserver(
    Action<JoltPhysicsWorld.FootprintLoanIdentity, bool, JoltFootprintCompletion?> Observe,
    StaticHandle? Target = null, int LeafId = 0);

internal readonly record struct JoltFootprintCompletion(SupportTiltedCurvedObservation Tilted,
    SupportCurvedWorkObservation CurvedWork, int RetainedMembers, JoltFootprintPublication? Publication);

internal readonly record struct JoltFootprintPublication(long Generation, ulong PlacementVersion, long FormIdentity);
