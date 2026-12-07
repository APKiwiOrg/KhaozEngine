using System;
using System.Diagnostics;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

internal readonly record struct JoltRebaseWork(int FullPlacements, int InventoryLeaves);

public sealed partial class JoltPhysicsWorld
{
    private Vector3 _origin;

    public bool CanRebase => true;

    public Vector3 Origin
    {
        get
        {
            using var read = _gate.EnterRead();
            RequireLive();
            return _origin;
        }
    }

    public void Rebase(Vector3 newOrigin)
    {
        JoltRebaseProfile profile = default;
        RebaseCore(newOrigin, ref profile, out _);
    }

    internal JoltRebaseWork RebaseWithWorkForTests(Vector3 newOrigin)
    {
        JoltRebaseProfile profile = default;
        RebaseCore(newOrigin, ref profile, out var work);
        return work;
    }

    internal JoltRebaseProfile ProfileRebase(Vector3 newOrigin)
    {
        var profile = new JoltRebaseProfile { Started = Stopwatch.GetTimestamp() };
        RebaseCore(newOrigin, ref profile, out var work);
        profile.Work = work;
        return profile;
    }

    private unsafe void RebaseCore(Vector3 newOrigin, ref JoltRebaseProfile profile, out JoltRebaseWork work)
    {
        work = default;
        using var write = _gate.EnterWrite();
        RequireLive();
        Vector3 delta = _origin - newOrigin;
        if (!float.IsFinite(delta.X) || !float.IsFinite(delta.Y) || !float.IsFinite(delta.Z))
            throw new ArgumentOutOfRangeException(nameof(newOrigin), "The target frame must give a finite translation.");
        if (delta == Vector3.Zero)
            return;

        long generation = checked(_geometryGeneration + 1);
        if (!_proofEvidence.TryStageRebase(newOrigin, generation, ref profile, out var proof, out work))
            throw new PhysicsEvidencePublicationException(pendingTick: null, generation);
        profile.StagedEvidence = profile.Timestamp();
        _pendingReadback.Reserve(_evidence.Bodies.Length, _evidence.Contacts.Length);
        var bodies = _pendingReadback.Bodies.AsMemory(0, _evidence.Bodies.Length);
        var contacts = _pendingReadback.Contacts.AsMemory(0, _evidence.Contacts.Length);
        int status;
        fixed (khaoz_body_record* bodyRows = bodies.Span)
        fixed (khaoz_contact_record* contactRows = contacts.Span)
            status = KhaozNative.khaoz_physics_rebase_readback(_native.Token, PhysicsBatch.Vector(newOrigin),
                bodyRows, (uint)bodies.Length, contactRows, (uint)contacts.Length);
        GC.KeepAlive(_native);
        if (status != 0)
        {
            RefreshFaultState();
            PhysicsBatch.Check(status);
        }
        profile.CommittedNative = profile.Timestamp();

        _proofEvidence.Published(generation, proof);
        (_completedReadback, _pendingReadback) = (_pendingReadback, _completedReadback);
        _evidence = new TickEvidence(_evidence.Tick, bodies, contacts);
        _geometryGeneration = generation;
        _origin = newOrigin;
        profile.PublishedEvidence = profile.Timestamp();
    }
}
