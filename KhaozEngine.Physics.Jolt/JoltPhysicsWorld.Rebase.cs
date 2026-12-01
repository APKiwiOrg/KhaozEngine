using System;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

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
        using var write = _gate.EnterWrite();
        RequireLive();
        Vector3 delta = _origin - newOrigin;
        if (!float.IsFinite(delta.X) || !float.IsFinite(delta.Y) || !float.IsFinite(delta.Z))
            throw new ArgumentOutOfRangeException(nameof(newOrigin), "The target frame must give a finite translation.");
        if (delta == Vector3.Zero)
            return;

        long generation = checked(_geometryGeneration + 1);
        long staticGeneration = checked(_staticGeneration + 1);
        TickEvidence staged = TranslateEvidence(_evidence, delta, _pendingReadback);
        int status = KhaozNative.khaoz_physics_rebase(_native.Token, PhysicsBatch.Vector(newOrigin));
        GC.KeepAlive(_native);
        if (status != 0)
        {
            RefreshFaultState();
            PhysicsBatch.Check(status);
        }

        (_completedReadback, _pendingReadback) = (_pendingReadback, _completedReadback);
        _evidence = staged;
        _geometryGeneration = generation;
        _staticGeneration = staticGeneration;
        _origin = newOrigin;
    }

    private static TickEvidence TranslateEvidence(TickEvidence source, Vector3 delta, TickReadback scratch)
    {
        scratch.Reserve(source.Bodies.Length, source.Contacts.Length);
        var bodies = scratch.Bodies.AsMemory(0, source.Bodies.Length);
        var contacts = scratch.Contacts.AsMemory(0, source.Contacts.Length);
        source.Bodies.Span.CopyTo(bodies.Span);
        source.Contacts.Span.CopyTo(contacts.Span);
        foreach (ref khaoz_body_record row in bodies.Span)
            row.pose.position = Translate(row.pose.position, delta);
        foreach (ref khaoz_contact_record row in contacts.Span)
        {
            row.witness_a = Translate(row.witness_a, delta);
            row.witness_b = Translate(row.witness_b, delta);
        }
        return new TickEvidence(source.Tick, bodies, contacts);
    }

    private static khaoz_vec3 Translate(khaoz_vec3 point, Vector3 delta)
        => PhysicsBatch.Vector(Vector(point) + delta);
}
