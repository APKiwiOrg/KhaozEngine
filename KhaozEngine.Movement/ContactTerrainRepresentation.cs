using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using KhaozEngine.Locomotion;
using KhaozEngine.Locomotion.Contacts;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

/// <summary>Requires the live installed geometry behind a certificate's frozen faces to equal the retained represented evidence in absolute coordinates.</summary>
internal sealed class ContactTerrainRepresentation(PhysicsNavDescentEvidence evidence, IReadOnlyCollection<int> projected)
{
    sealed record Frozen(int[] Faces, PhysicsEvidencePoint Minimum, PhysicsEvidencePoint Maximum);
    readonly record struct Live(PhysicsEvidenceFace Face, MovementSupportKey Owner, bool Analytic, PhysicsEvidencePoint[] Points);

    Frozen? _frozen;
    DescentRepresentationWitness? _read;

    /// <summary>Reads under its own world lease, because a movement lease cannot read the analytic statics its view excludes.</summary>
    internal bool Verify(OrdinaryMovementRegistration? registration, ref MovementRepresentationStamp? verified)
    {
        var provider = registration?.SourceWorld as IPhysicsStaticEvidence;
        // Exact evidence on a backend that never drifts keeps its unchanged trust and reads nothing.
        if (!evidence.Drifted && provider?.MayDriftFromAuthored != true) return true;
        if (provider is null || registration!.SourceWorld is not IPhysicsQueryLeaseSource leases) return false;
        using var lease = leases.AcquireQueryReadLease();
        var stamp = new MovementRepresentationStamp(lease);
        if (verified is { } prior && prior.Equals(stamp)) return true;
        if (!Witnessed(stamp))
        {
            if (!Read(provider, lease, registration)) return false;
            Volatile.Write(ref _read, new(lease));
        }
        verified = stamp;
        return true;
    }

    /// <summary>Whether the observed support came from the world state the last read verified.</summary>
    internal bool Agrees(in ContactSelectedSupport support, MovementRepresentationStamp? verified)
    {
        if (!evidence.Drifted && !support.RepresentationMayDrift) return true;
        var stamp = support.RepresentationStamp;
        return verified is { } read && read.Equals(stamp) || Witnessed(stamp);
    }

    // The capture read its own world state, and one later read serves every attempt until that state changes.
    bool Witnessed(in MovementRepresentationStamp stamp) =>
        evidence.Witness?.Matches(stamp) == true || Volatile.Read(ref _read)?.Matches(stamp) == true;

    bool Read(IPhysicsStaticEvidence provider, IPhysicsQueryLease lease, OrdinaryMovementRegistration registration)
    {
        var frozen = LazyInitializer.EnsureInitialized(ref _frozen, Freeze);
        if (frozen.Faces.Length == 0) return true;
        Vector3 origin = lease.Origin;
        var lower = new Vector3(Below(frozen.Minimum.X - origin.X), Below(frozen.Minimum.Y - origin.Y), Below(frozen.Minimum.Z - origin.Z));
        var upper = new Vector3(Above(frozen.Maximum.X - origin.X), Above(frozen.Maximum.Y - origin.Y), Above(frozen.Maximum.Z - origin.Z));
        if (!float.IsFinite(lower.X + lower.Y + lower.Z + upper.X + upper.Y + upper.Z)) return false;
        var live = new Dictionary<int, List<Live>>();
        bool bound = true;
        var status = provider.CaptureStaticEvidence(lease, lower, upper, evidence.Options.MaxLayerCells, Visit);
        if (status != PhysicsEvidenceStatus.Complete || !bound) return false;
        foreach (int index in frozen.Faces)
        {
            var face = evidence.Face(index);
            if (!live.TryGetValue(Hash(face.Kind, face.Points, face.Pose), out var rows)) return false;
            int match = rows.FindIndex(row => Same(face, row));
            if (match < 0) return false;
            rows.RemoveAt(match);
        }
        return true;

        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> vertices)
        {
            if (registration.BindCapturedFeature(lease, face.Static, face.Feature, out var owner, out bool analytic) != MovementAvailability.Known)
                return bound = false;
            var points = PhysicsNavDescentCapture.WorldPoints(face.Kind, vertices, origin);
            var absolute = face with { Pose = face.Pose with { Position = face.Pose.Position + origin } };
            int hash = Hash(face.Kind, points, absolute.Pose);
            if (!live.TryGetValue(hash, out var rows)) live.Add(hash, rows = []);
            rows.Add(new(absolute, owner, analytic, points));
            return true;
        }
    }

    Frozen Freeze()
    {
        var faces = new SortedSet<int>(projected);
        foreach (int face in projected)
            foreach (int member in evidence.SolidInterval(face).Members) faces.Add(member);
        double minX = double.PositiveInfinity, minY = minX, minZ = minX, maxX = double.NegativeInfinity, maxY = maxX, maxZ = maxX;
        foreach (int index in faces)
        {
            var face = evidence.Face(index);
            foreach (var p in face.Points) Include(p.X, p.Y, p.Z, 0);
            if (face.Points.Length == 0)
                Include(face.Pose.Position.X, face.Pose.Position.Y, face.Pose.Position.Z, (double)face.Radius + face.HalfLength);
        }
        return new([.. faces], new(minX, minY, minZ), new(maxX, maxY, maxZ));

        void Include(double x, double y, double z, double reach)
        {
            minX = Math.Min(minX, x - reach); minY = Math.Min(minY, y - reach); minZ = Math.Min(minZ, z - reach);
            maxX = Math.Max(maxX, x + reach); maxY = Math.Max(maxY, y + reach); maxZ = Math.Max(maxZ, z + reach);
        }
    }

    static float Below(double value) => FloatUlp.Down((float)value);
    static float Above(double value) => FloatUlp.Up((float)value);

    static int Hash(PhysicsEvidenceKind kind, ReadOnlySpan<PhysicsEvidencePoint> points, Pose pose)
    {
        var hash = new HashCode();
        hash.Add(kind);
        foreach (var p in points) { hash.Add(p.X); hash.Add(p.Y); hash.Add(p.Z); }
        if (points.Length == 0) hash.Add(pose.Position);
        return hash.ToHashCode();
    }

    static bool Same(DescentFace frozen, in Live live)
    {
        if (frozen.Kind != live.Face.Kind || frozen.Analytic != live.Analytic || frozen.Points.Length != live.Points.Length) return false;
        // Format four keeps no installed address, so exact evidence is matched on its geometry alone.
        if (frozen.Installed is { } installed && (frozen.Owner != live.Owner || installed.Leaf != live.Face.Leaf ||
            installed.Feature != live.Face.Feature || frozen.AuthoredDriftMetres != live.Face.AuthoredDriftMetres)) return false;
        for (int i = 0; i < live.Points.Length; i++)
            if (frozen.Points[i] != live.Points[i]) return false;
        return live.Points.Length != 0 || frozen.Pose == live.Face.Pose && frozen.Radius == live.Face.Radius &&
            frozen.HalfLength == live.Face.HalfLength;
    }
}
