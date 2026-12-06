using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

internal static class PhysicsNavDescentCapture
{
    sealed record Observed(StaticHandle Static, PhysicsEvidenceFace Address, PhysicsEvidencePoint[] Points,
        MovementSupportKey Owner, bool Analytic);

    internal static PhysicsNavDescentEvidence Capture(PhysicsNavBake bake) =>
        Capture(bake, bake.Context.Physics as IPhysicsStaticEvidence);

    internal static PhysicsNavDescentEvidence Capture(PhysicsNavBake bake, IPhysicsStaticEvidence? provider)
    {
        var context = bake.Context;
        if (provider is null || context.Physics is not IPhysicsQueryLeaseSource leases ||
            context.MovementRegistration is not { } registration || registration.AnalyticSupport is not { } source ||
            !source.Matches(context.GroundHeight, context.GroundNormal, OrdinaryGroundSpace.World))
            throw Refuse(PhysicsNavDescentEvidenceReason.CapabilityUnavailable);
        using var lease = leases.AcquireQueryReadLease();
        if (bake.Basis is { } basis && (basis.GeometryGeneration != lease.GeometryGeneration || basis.Origin != lease.Origin))
            throw Refuse(PhysicsNavDescentEvidenceReason.BackendRefused);
        if (lease.Origin != bake.Origin) throw Refuse(PhysicsNavDescentEvidenceReason.BackendRefused);
        var options = bake.Options;
        var observed = new List<Observed>();
        bool mixed = false;
        var minimum = new Vector3(options.MinX, options.ProbeHeight - options.ProbeRange, options.MinZ) - lease.Origin;
        var maximum = new Vector3(options.MaxX, options.ProbeHeight, options.MaxZ) - lease.Origin;
        var status = provider.CaptureStaticEvidence(lease, minimum, maximum, options.MaxLayerCells, Visit);
        RequireComplete(status);
        var hooks = ContactTerrainCaptureHooks.Current;
        hooks?.Progress?.Invoke(ContactTerrainCaptureStage.Geometry, observed.Count, observed.Count);
        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> vertices)
        {
            if (registration.BindCapturedFeature(lease, face.Static, face.Feature, out var owner, out bool analytic) != MovementAvailability.Known)
                throw Refuse(PhysicsNavDescentEvidenceReason.IdentityUnavailable);
            mixed |= analytic && face.AuthoredDriftMetres > 0;
            var points = WorldPoints(face.Kind, vertices, lease.Origin);
            observed.Add(new(face.Static, face with { Pose = face.Pose with { Position = face.Pose.Position + lease.Origin } }, points, owner, analytic));
            return true;
        }
        var budget = new DescentCaptureIndexBudget();
        var faces = new DescentFace[observed.Count];
        DescentAuthoredFace[]? authored = null;
        if (mixed)
        {
            budget.Reserve(faces.Length, System.Runtime.CompilerServices.Unsafe.SizeOf<DescentAuthoredFace>());
            authored = new DescentAuthoredFace[faces.Length];
        }
        double maximumAudit = 0;
        var owners = observed.GroupBy(o => o.Static).ToDictionary(g => g.Key, g => Digest(g));
        for (int i = 0; i < faces.Length; i++)
        {
            var input = observed[i];
            MovementSurfaceFeatureKey key;
            MovementSupportKey canonicalOwner = input.Owner;
            if (!input.Analytic)
                key = new("installed/" + registration.CaptureProvenance + "/" + input.Owner.LocalId + "/" + owners[input.Static],
                    input.Address.Leaf, input.Address.Feature);
            else if (authored is null)
            {
                if (input.Address.AuthoredDriftMetres != 0 ||
                    !DescentAnalyticIdentity.TryDescribeExact(source, input.Points, out var feature))
                    throw Refuse(PhysicsNavDescentEvidenceReason.IdentityUnavailable);
                key = feature.Key;
                canonicalOwner = feature.Owner;
            }
            else
            {
                if (!DescentAnalyticIdentity.TryResolve(source, input.Owner, input.Address.Feature,
                    input.Points, input.Address.AuthoredDriftMetres, out authored[i], budget))
                    throw Refuse(PhysicsNavDescentEvidenceReason.IdentityUnavailable);
                key = authored[i].Key;
                canonicalOwner = authored[i].Owner;
                maximumAudit = Math.Max(maximumAudit, input.Address.AuthoredDriftMetres);
            }
            faces[i] = new(key, input.Owner, input.Analytic, input.Address.Kind, input.Points,
                input.Address.Pose, input.Address.Radius, input.Address.HalfLength, canonicalOwner)
            {
                AuthoredDriftMetres = input.Address.AuthoredDriftMetres,
                Installed = authored is null ? null : new(input.Address.Leaf, input.Address.Feature,
                    input.Analytic ? authored[i].Points.ToArray() : []),
            };
        }
        int width = bake.Columns.Width, height = bake.Columns.Height;
        var index = new DescentFaceIndex(faces, budget);
        var rayAddresses = new Dictionary<(StaticHandle Static, int Leaf, int Feature), int>();
        budget.Reserve(faces.Length, 160);
        for (int f = 0; f < faces.Length; f++)
        {
            var address = observed[f].Address;
            int feature;
            if (faces[f].Kind is PhysicsEvidenceKind.Sphere or PhysicsEvidenceKind.Capsule or PhysicsEvidenceKind.Cylinder)
                feature = -1;
            else if (mixed && faces[f].Kind == PhysicsEvidenceKind.Triangle)
                feature = address.Feature;
            else continue;
            var key = (address.Static, address.Leaf, feature);
            if (!rayAddresses.TryAdd(key, f)) rayAddresses[key] = -1;
        }
        hooks?.Progress?.Invoke(ContactTerrainCaptureStage.Index, faces.Length, faces.Length);
        var starts = new int[checked(width * height + 1)];
        var coverage = new DescentCoverage[width * height];
        var refs = new List<DescentColumnFace>();
        var raw = new List<DescentRawBinding>();
        var incident = new List<int>();
        var paths = authored is null ? null : new DescentPathCandidateCapture(provider, lease, registration, source,
            minimum, maximum, options.MaxLayerCells, i => observed[i].Address);
        var observer = new PhysicsColumnEvidenceProbe(context.Physics, lease);
        var probe = new PhysicsColumnProbe(observer)
        {
            ProbeHeight = options.ProbeHeight - lease.Origin.Y,
            ProbeRange = options.ProbeRange,
            MaxSlopeRadians = options.MaxSlopeRadians,
            GroundMobility = QueryMobility.Statics
        };
        var output = new ColumnSurface[options.MaxSurfacesPerColumn + 1];
        void AddReference(int columnStart, int face, uint areas)
        {
            if (mixed)
            {
                if (!DescentReferenceBudget.Fits(options, refs.Count + 1L, refs.Count - columnStart + 1))
                    throw Refuse(PhysicsNavDescentEvidenceReason.CapacityExceeded);
                budget.ReserveReferences(1);
            }
            refs.Add(new(face, areas));
        }
        for (int z = 0; z < height; z++)
        {
            for (int x = 0; x < width; x++)
            {
                int cell = z * width + x;
                starts[cell] = refs.Count;
                double left = options.MinX + x * (double)options.CellSize, bottom = options.MinZ + z * (double)options.CellSize;
                if (left + options.CellSize > options.MaxX || bottom + options.CellSize > options.MaxZ)
                { coverage[cell] = DescentCoverage.OutOfBounds; continue; }
                coverage[cell] = DescentCoverage.Complete;
                ReadOnlySpan<int> candidates = index.Query(left, bottom, left + options.CellSize, bottom + options.CellSize);
                foreach (int f in candidates)
                {
                    var face = faces[f];
                    if (face.Points.Length < 3)
                    {
                        double extent = face.Radius + face.HalfLength;
                        if (face.Pose.Position.X + extent >= left && face.Pose.Position.X - extent <= left + options.CellSize &&
                            face.Pose.Position.Z + extent >= bottom && face.Pose.Position.Z - extent <= bottom + options.CellSize)
                            AddReference(starts[cell], f, bake.Classifier(face.Pose.Position));
                        continue;
                    }
                    var clipped = DescentGeometry.Cell(face.Points, left, bottom, options.CellSize);
                    if (DescentGeometry.Area2(clipped).Sign == 0)
                    {
                        double minX = double.PositiveInfinity, maxX = double.NegativeInfinity, minZ = minX, maxZ = maxX;
                        foreach (var p in face.Points) { minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X); minZ = Math.Min(minZ, p.Z); maxZ = Math.Max(maxZ, p.Z); }
                        if (!face.Analytic && minX <= left + options.CellSize && maxX >= left && minZ <= bottom + options.CellSize && maxZ >= bottom)
                            AddReference(starts[cell], f, bake.Classifier(new((float)face.Points[0].X, (float)face.Points[0].Y, (float)face.Points[0].Z)));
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
                    AddReference(starts[cell], f, bake.Classifier(new((float)point.X.Value, (float)y, (float)point.Z.Value)));
                    if (!mixed && refs.Count > options.MaxLayerCells) throw Refuse(PhysicsNavDescentEvidenceReason.CapacityExceeded);
                }
                if (!mixed && refs.Count > options.MaxLayerCells) throw Refuse(PhysicsNavDescentEvidenceReason.CapacityExceeded);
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
                    bool hasFeature = mixed && hit.Feature >= 0;
                    if (hasFeature && hit.Leaf < 0) throw Refuse(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous);
                    int selected = -1;
                    if (!hasFeature && rayAddresses.TryGetValue((body, hit.Leaf, -1), out int primitive))
                    {
                        if (primitive < 0) throw Refuse(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous);
                        raw.Add(new(x, z, ordinal, bits, primitive));
                        continue;
                    }
                    DescentNumber witnessHeight = default;
                    var axis = new Vector2(hit.Result.Point.X + lease.Origin.X, hit.Result.Point.Z + lease.Origin.Z);
                    // Float anchors can leave the double cell bounds, and rebasing can shift the returned ray axis.
                    candidates = index.Query(axis.X, axis.Y, axis.X, axis.Y);
                    if (hasFeature)
                    {
                        if (!rayAddresses.TryGetValue((body, hit.Leaf, hit.Feature), out selected) ||
                            selected < 0 || faces[selected].Normal.Y <= 0)
                            throw Refuse(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous);
                        witnessHeight = DescentGeometry.Height(faces[selected].Points, new(axis.X, axis.Y));
                    }
                    else
                    {
                        foreach (int f in candidates)
                        {
                            var face = faces[f];
                            if (observed[f].Static != body || hit.Leaf >= 0 && observed[f].Address.Leaf != hit.Leaf ||
                                face.Normal.Y <= 0 || !DescentGeometry.Contains(face.Points, axis.X, axis.Y)) continue;
                            var y = DescentGeometry.Height(face.Points, new(axis.X, axis.Y));
                            bool mixedTriangle = mixed && face.Kind == PhysicsEvidenceKind.Triangle;
                            if (mixedTriangle ? !InsideCast(hit, lease.Origin.Y, y) : y > new DescentNumber(hit.Origin.Y + lease.Origin.Y))
                                continue;
                            if (selected >= 0 && mixed && (mixedTriangle || faces[selected].Kind == PhysicsEvidenceKind.Triangle))
                                throw Refuse(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous);
                            if (selected < 0 || y > witnessHeight) { selected = f; witnessHeight = y; }
                        }
                        if (selected < 0) throw Refuse(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous);
                    }
                    incident.Clear();
                    foreach (int f in candidates)
                    {
                        if (faces[f].Normal.Y <= 0 || !DescentGeometry.Contains(faces[f].Points, axis.X, axis.Y)) continue;
                        var sameHeight = DescentGeometry.Height(faces[f].Points, new(axis.X, axis.Y));
                        if (sameHeight.CompareTo(witnessHeight) != 0) continue;
                        incident.Add(f);
                    }
                    // The backend can select a boundary triangle just outside exact containment at the rounded ray point.
                    if (hasFeature && !incident.Contains(selected)) incident.Add(selected);
                    MovementSurfaceFeatureKey? canonicalKey = null;
                    if (paths is not null && faces[selected].Analytic)
                    {
                        var (key, address) = paths.Select(faces, authored!, incident, axis, index, maximumAudit);
                        int canonical = incident.FindIndex(f => DescentPathCandidateCapture.SameAddress(observed[f].Address, address));
                        if (canonical >= 0) selected = incident[canonical];
                        else canonicalKey = key;
                    }
                    else selected = DescentIncidentFan.Select(faces, incident, source, axis);
                    raw.Add(new(x, z, ordinal, bits, selected) { CanonicalKey = canonicalKey });
                }
            }
            hooks?.Progress?.Invoke(ContactTerrainCaptureStage.Columns, z + 1, height);
        }
        starts[^1] = refs.Count;
        var joins = new DescentAdjacencyIndex(faces, source, budget).Build();
        var evidence = new PhysicsNavDescentEvidence(options, width, height, faces, starts, refs.ToArray(), coverage, raw.ToArray(), joins, budget,
            authored is not null, new(lease, registration));
        hooks?.IndexStorage?.Invoke(budget.UsedBytes);
        hooks?.Progress?.Invoke(ContactTerrainCaptureStage.Adjacency, faces.Length, faces.Length);
        lease.AssertCurrent();
        return evidence;
    }

    static bool InsideCast(PhysicsColumnEvidenceProbe.Hit hit, float originY, DescentNumber y)
    {
        // Leaf-only evidence supplies no error bound for the reported hit distance.
        var distance = new DescentNumber(hit.Origin.Y) + new DescentNumber(originY) - y;
        return distance.Sign >= 0 && distance <= new DescentNumber(hit.Range);
    }

    internal static PhysicsEvidencePoint[] WorldPoints(PhysicsEvidenceKind kind, ReadOnlySpan<PhysicsEvidencePoint> vertices, Vector3 origin)
    {
        var points = vertices.ToArray();
        for (int i = 0; i < points.Length; i++)
            points[i] = new(points[i].X + origin.X, points[i].Y + origin.Y, points[i].Z + origin.Z);
        if (kind == PhysicsEvidenceKind.Triangle) Array.Reverse(points);
        return points;
    }

    internal static void RequireComplete(PhysicsEvidenceStatus status)
    {
        if (status != PhysicsEvidenceStatus.Complete)
            throw new PhysicsNavDescentEvidenceException(status == PhysicsEvidenceStatus.CapacityExceeded ?
                PhysicsNavDescentEvidenceReason.CapacityExceeded : PhysicsNavDescentEvidenceReason.BackendRefused, status);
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
