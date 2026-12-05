using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using KhaozEngine.Movement;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;

namespace KhaozEngine.Tests.TileWorld.Physics.Fixtures;

// Frozen pre-index capture oracle for #1697. Kept in tests so production has one strategy.
internal static class ContactTerrainCaptureOracle
{
    sealed record Observed(StaticHandle Static, PhysicsEvidenceFace Address, PhysicsEvidencePoint[] Points,
        MovementSupportKey Owner, bool Analytic);

    internal static PhysicsNavDescentEvidence Capture(PhysicsNavBake bake)
    {
        var context = bake.Context;
        if (context.Physics is not IPhysicsStaticEvidence provider || context.Physics is not IPhysicsQueryLeaseSource leases ||
            context.MovementRegistration is not { } registration || registration.AnalyticSupport is not { } source ||
            !source.Matches(context.GroundHeight, context.GroundNormal, OrdinaryGroundSpace.World))
            throw Refuse(PhysicsNavDescentEvidenceReason.CapabilityUnavailable);
        using var lease = leases.AcquireQueryReadLease();
        if (bake.Basis is { } basis && (basis.GeometryGeneration != lease.GeometryGeneration || basis.Origin != lease.Origin))
            throw Refuse(PhysicsNavDescentEvidenceReason.BackendRefused);
        if (lease.Origin != bake.Origin) throw Refuse(PhysicsNavDescentEvidenceReason.BackendRefused);
        var options = bake.Options;
        var observed = new List<Observed>();
        var status = provider.CaptureStaticEvidence(lease,
            new Vector3(options.MinX, options.ProbeHeight - options.ProbeRange, options.MinZ) - lease.Origin,
            new Vector3(options.MaxX, options.ProbeHeight, options.MaxZ) - lease.Origin,
            options.MaxLayerCells, Visit);
        if (status != PhysicsEvidenceStatus.Complete)
            throw new PhysicsNavDescentEvidenceException(status == PhysicsEvidenceStatus.CapacityExceeded ?
                PhysicsNavDescentEvidenceReason.CapacityExceeded : PhysicsNavDescentEvidenceReason.BackendRefused, status);
        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> vertices)
        {
            if (registration.BindCapturedFeature(lease, face.Static, face.Feature, out var owner, out bool analytic) != MovementAvailability.Known)
                throw Refuse(PhysicsNavDescentEvidenceReason.IdentityUnavailable);
            var points = vertices.ToArray();
            for (int i = 0; i < points.Length; i++) points[i] = new(points[i].X + lease.Origin.X,
                points[i].Y + lease.Origin.Y, points[i].Z + lease.Origin.Z);
            if (face.Kind == PhysicsEvidenceKind.Triangle) Array.Reverse(points);
            observed.Add(new(face.Static, face with { Pose = face.Pose with { Position = face.Pose.Position + lease.Origin } }, points, owner, analytic));
            return true;
        }
        var faces = new DescentFace[observed.Count];
        bool drifted = observed.Any(o => o.Analytic && o.Address.AuthoredDriftMetres > 0);
        var owners = observed.GroupBy(o => o.Static).ToDictionary(g => g.Key, g => Digest(g));
        for (int i = 0; i < faces.Length; i++)
        {
            var input = observed[i];
            MovementSurfaceFeatureKey key;
            MovementSupportKey canonicalOwner = input.Owner;
            if (input.Analytic && drifted)
            {
                if (!DescentAnalyticIdentity.TryResolve(source, input.Owner, input.Address.Feature,
                    input.Points, input.Address.AuthoredDriftMetres, out var resolved))
                    throw Refuse(PhysicsNavDescentEvidenceReason.IdentityUnavailable);
                key = resolved.Key;
                canonicalOwner = resolved.Owner;
            }
            else if (input.Analytic)
            {
                if (input.Address.AuthoredDriftMetres != 0 ||
                    !DescentAnalyticIdentity.TryDescribeExact(source, input.Points, out var feature))
                    throw Refuse(PhysicsNavDescentEvidenceReason.IdentityUnavailable);
                key = feature.Key;
                canonicalOwner = feature.Owner;
            }
            else key = new("installed/" + registration.CaptureProvenance + "/" + input.Owner.LocalId + "/" + owners[input.Static],
                input.Address.Leaf, input.Address.Feature);
            faces[i] = new(key, input.Owner, input.Analytic, input.Address.Kind, input.Points,
                input.Address.Pose, input.Address.Radius, input.Address.HalfLength, canonicalOwner)
            { AuthoredDriftMetres = input.Address.AuthoredDriftMetres };
        }
        int width = bake.Columns.Width, height = bake.Columns.Height;
        var starts = new int[checked(width * height + 1)];
        var coverage = new DescentCoverage[width * height];
        var refs = new List<DescentColumnFace>();
        var raw = new List<DescentRawBinding>();
        var observer = new PhysicsColumnEvidenceProbe(context.Physics, lease);
        var probe = new PhysicsColumnProbe(observer)
        {
            ProbeHeight = options.ProbeHeight - lease.Origin.Y,
            ProbeRange = options.ProbeRange,
            MaxSlopeRadians = options.MaxSlopeRadians,
            GroundMobility = QueryMobility.Statics
        };
        var output = new ColumnSurface[options.MaxSurfacesPerColumn + 1];
        for (int z = 0; z < height; z++)
            for (int x = 0; x < width; x++)
            {
                int cell = z * width + x;
                starts[cell] = refs.Count;
                double left = options.MinX + x * (double)options.CellSize, bottom = options.MinZ + z * (double)options.CellSize;
                if (left + options.CellSize > options.MaxX || bottom + options.CellSize > options.MaxZ)
                { coverage[cell] = DescentCoverage.OutOfBounds; continue; }
                coverage[cell] = DescentCoverage.Complete;
                for (int f = 0; f < faces.Length; f++)
                {
                    var face = faces[f];
                    if (face.Points.Length < 3)
                    {
                        double extent = face.Radius + face.HalfLength;
                        if (face.Pose.Position.X + extent >= left && face.Pose.Position.X - extent <= left + options.CellSize &&
                            face.Pose.Position.Z + extent >= bottom && face.Pose.Position.Z - extent <= bottom + options.CellSize)
                            refs.Add(new(f, bake.Classifier(face.Pose.Position)));
                        continue;
                    }
                    var clipped = DescentGeometry.Cell(face.Points, left, bottom, options.CellSize);
                    if (DescentGeometry.Area2(clipped).Sign == 0)
                    {
                        double minX = double.PositiveInfinity, maxX = double.NegativeInfinity, minZ = minX, maxZ = maxX;
                        foreach (var p in face.Points) { minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X); minZ = Math.Min(minZ, p.Z); maxZ = Math.Max(maxZ, p.Z); }
                        if (!face.Analytic && minX <= left + options.CellSize && maxX >= left && minZ <= bottom + options.CellSize && maxZ >= bottom)
                            refs.Add(new(f, bake.Classifier(new((float)face.Points[0].X, (float)face.Points[0].Y, (float)face.Points[0].Z))));
                        continue;
                    }
                    var point = clipped[0];
                    if (face.Normal.Y != 0)
                    {
                        DescentNumber cx = default, cz = default;
                        foreach (var p in clipped) { cx += p.X; cz += p.Z; }
                        point = new(cx / new DescentNumber(clipped.Count), cz / new DescentNumber(clipped.Count));
                    }
                    double y = face.Normal.Y == 0 ? face.Points[0].Y : DescentGeometry.Height(face.Points, point).Value;
                    refs.Add(new(f, bake.Classifier(new((float)point.X.Value, (float)y, (float)point.Z.Value))));
                    if (refs.Count > options.MaxLayerCells) throw Refuse(PhysicsNavDescentEvidenceReason.CapacityExceeded);
                }
                if (refs.Count > options.MaxLayerCells) throw Refuse(PhysicsNavDescentEvidenceReason.CapacityExceeded);
                if (refs.Count == starts[cell]) coverage[cell] = DescentCoverage.KnownEmpty;
                observer.Hits.Clear();
                float ax = options.MinX + (x + 0.5f) * options.CellSize, az = options.MinZ + (z + 0.5f) * options.CellSize;
                int count = probe.Sample(ax - lease.Origin.X, az - lease.Origin.Z, output);
                var originals = bake.Columns.GetColumn(x, z);
                if (count != originals.Length) throw Refuse(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous);
                for (int ordinal = 0; ordinal < count; ordinal++)
                {
                    int bits = BitConverter.SingleToInt32Bits(originals[ordinal].Height);
                    if (bits != BitConverter.SingleToInt32Bits(output[ordinal].Height + lease.Origin.Y))
                        throw Refuse(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous);
                    var hits = observer.Hits.Where(h => BitConverter.SingleToInt32Bits(h.Result.Point.Y + lease.Origin.Y) == bits && h.Result.Distance > 0).ToArray();
                    if (hits.Length != 1 || hits[0].Result.Body is not { } body) throw Refuse(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous);
                    var hit = hits[0];
                    int selected = -1;
                    for (int f = 0; f < faces.Length; f++)
                    {
                        if (observed[f].Static != body || observed[f].Address.Leaf != hit.Leaf ||
                            faces[f].Kind is not (PhysicsEvidenceKind.Sphere or PhysicsEvidenceKind.Capsule or PhysicsEvidenceKind.Cylinder)) continue;
                        if (selected >= 0) throw Refuse(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous);
                        selected = f;
                    }
                    if (selected >= 0)
                    {
                        raw.Add(new(x, z, ordinal, bits, selected));
                        continue;
                    }
                    DescentNumber highest = default;
                    var axis = !drifted ? new Vector2(ax, az) :
                        new(hit.Result.Point.X + lease.Origin.X, hit.Result.Point.Z + lease.Origin.Z);
                    for (int f = 0; f < faces.Length; f++)
                    {
                        var face = faces[f];
                        if (drifted && hit.Feature >= 0)
                        {
                            var address = observed[f].Address;
                            if (address.Static != body || address.Leaf != hit.Leaf || address.Feature != hit.Feature ||
                                face.Kind != PhysicsEvidenceKind.Triangle || face.Normal.Y <= 0) continue;
                            if (selected >= 0) throw Refuse(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous);
                            selected = f;
                            highest = DescentGeometry.Height(face.Points, new(axis.X, axis.Y));
                            continue;
                        }
                        if (observed[f].Static != body || hit.Leaf >= 0 && observed[f].Address.Leaf != hit.Leaf ||
                            face.Normal.Y <= 0 || !DescentGeometry.Contains(face.Points, axis.X, axis.Y)) continue;
                        var y = DescentGeometry.Height(face.Points, new(axis.X, axis.Y));
                        if (y > new DescentNumber(hit.Origin.Y + lease.Origin.Y)) continue;
                        if (!drifted && selected >= 0 && y.CompareTo(highest) == 0 && face.Key != faces[selected].Key &&
                            !(face.Analytic && faces[selected].Analytic && source.AreAdjacent(face.Key, faces[selected].Key)))
                            throw Refuse(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous);
                        if (selected < 0 || y > highest) { selected = f; highest = y; }
                    }
                    if (selected < 0) throw Refuse(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous);
                    if (drifted && faces[selected].Analytic)
                    {
                        if (source.Describe(axis, out var canonicalFeature) != MovementAvailability.Known ||
                            !DescentGeometry.Contains(DescentAnalyticIdentity.AuthoredPoints(canonicalFeature), axis.X, axis.Y))
                            throw Refuse(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous);
                        int canonical = -1;
                        for (int f = 0; f < faces.Length; f++)
                        {
                            if (faces[f].Key != canonicalFeature.Key || faces[f].CanonicalOwner != canonicalFeature.Owner) continue;
                            if (canonical >= 0) throw Refuse(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous);
                            canonical = f;
                        }
                        if (canonical < 0) throw Refuse(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous);
                        var canonicalFace = faces[canonical];
                        bool witnessed = canonical == selected || canonicalFace.Normal.Y > 0 &&
                            DescentGeometry.Contains(canonicalFace.Points, axis.X, axis.Y) &&
                            DescentGeometry.Height(canonicalFace.Points, new(axis.X, axis.Y)).Equals(highest);
                        raw.Add(new(x, z, ordinal, bits, witnessed ? canonical : selected)
                            { CanonicalKey = witnessed ? null : canonicalFace.Key });
                        continue;
                    }
                    for (int f = 0; f < faces.Length; f++)
                    {
                        if (f == selected || faces[f].Normal.Y <= 0 || !DescentGeometry.Contains(faces[f].Points, ax, az)) continue;
                        var sameHeight = DescentGeometry.Height(faces[f].Points, new(ax, az));
                        if (sameHeight.CompareTo(highest) != 0) continue;
                        var overlap = DescentGeometry.Overlap(DescentGeometry.Project(faces[f].Points), DescentGeometry.Project(faces[selected].Points));
                        if (DescentGeometry.Area2(overlap).Sign > 0)
                            throw Refuse(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous);
                        if (!(faces[f].Analytic && faces[selected].Analytic && source.AreAdjacent(faces[f].Key, faces[selected].Key)) &&
                            observed[f].Static != observed[selected].Static)
                            throw Refuse(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous);
                    }
                    // Shared triangle edges use the analytic field's own deterministic selection.
                    if (faces[selected].Analytic && source.Describe(new(ax, az), out var named) == MovementAvailability.Known)
                        for (int f = 0; f < faces.Length; f++) if (faces[f].Key == named.Key) { selected = f; break; }
                    raw.Add(new(x, z, ordinal, bits, selected));
                }
            }
        starts[^1] = refs.Count;
        var joins = new int[faces.Length][];
        for (int i = 0; i < faces.Length; i++)
        {
            var row = new List<int>();
            if (faces[i].Analytic)
                for (int j = 0; j < faces.Length; j++)
                    if (i != j && faces[j].Analytic && source.AreAdjacent(faces[i].Key, faces[j].Key)) row.Add(j);
            joins[i] = row.ToArray();
        }
        lease.AssertCurrent();
        return new(options, width, height, faces, starts, refs.ToArray(), coverage, raw.ToArray(), joins);
    }

    static string Digest(IEnumerable<Observed> rows)
    {
        using var bytes = new MemoryStream();
        using (var writer = new BinaryWriter(bytes, System.Text.Encoding.UTF8, true))
            foreach (var row in rows.OrderBy(r => r.Address.Leaf).ThenBy(r => r.Address.Feature))
            {
                writer.Write((byte)row.Address.Kind); writer.Write(row.Address.Leaf); writer.Write(row.Address.Feature);
                foreach (var p in row.Points) { writer.Write(p.X); writer.Write(p.Y); writer.Write(p.Z); }
                writer.Write(row.Address.Pose.Position.X); writer.Write(row.Address.Pose.Position.Y); writer.Write(row.Address.Pose.Position.Z);
                writer.Write(row.Address.Pose.Orientation.X); writer.Write(row.Address.Pose.Orientation.Y);
                writer.Write(row.Address.Pose.Orientation.Z); writer.Write(row.Address.Pose.Orientation.W);
                writer.Write(row.Address.Radius); writer.Write(row.Address.HalfLength);
            }
        return Convert.ToHexString(SHA256.HashData(bytes.ToArray()));
    }
    static PhysicsNavDescentEvidenceException Refuse(PhysicsNavDescentEvidenceReason reason) => new(reason, PhysicsEvidenceStatus.Unavailable);
}
