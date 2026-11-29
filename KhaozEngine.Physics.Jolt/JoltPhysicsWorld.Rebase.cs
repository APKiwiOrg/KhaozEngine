using System;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

internal sealed partial class JoltPhysicsWorld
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
        using var write = _gate.EnterWrite();
        RequireLive();
        Vector3 delta = _origin - newOrigin;
        if (!float.IsFinite(delta.X) || !float.IsFinite(delta.Y) || !float.IsFinite(delta.Z))
            throw new ArgumentOutOfRangeException(nameof(newOrigin), "The target frame must give a finite translation.");
        if (delta == Vector3.Zero)
            return;

        long generation = checked(_geometryGeneration + 1);
        long staticGeneration = checked(_staticGeneration + 1);
        if (!_proofEvidence.TryStageRebase(newOrigin, generation, out var proof))
            throw new PhysicsEvidencePublicationException(pendingTick: null, generation);
        TickEvidence staged = TranslateEvidence(_evidence, delta);
        int status = KhaozNative.khaoz_physics_rebase(_native.Token, PhysicsBatch.Vector(newOrigin));
        GC.KeepAlive(_native);
        if (status != 0)
        {
            RefreshFaultState();
            PhysicsBatch.Check(status);
        }

        _proofEvidence.Published(generation, proof);
        _evidence = staged;
        _geometryGeneration = generation;
        _staticGeneration = staticGeneration;
        _origin = newOrigin;
    }

    private static TickEvidence TranslateEvidence(TickEvidence source, Vector3 delta)
    {
        var bodies = (khaoz_body_record[])source.Bodies.Clone();
        var contacts = (khaoz_contact_record[])source.Contacts.Clone();
        foreach (ref khaoz_body_record row in bodies.AsSpan())
            row.pose.position = Translate(row.pose.position, delta);
        foreach (ref khaoz_contact_record row in contacts.AsSpan())
        {
            row.witness_a = Translate(row.witness_a, delta);
            row.witness_b = Translate(row.witness_b, delta);
        }
        return new TickEvidence(source.Tick, bodies, contacts);
    }

    private static khaoz_vec3 Translate(khaoz_vec3 point, Vector3 delta)
        => PhysicsBatch.Vector(Vector(point) + delta);
}
