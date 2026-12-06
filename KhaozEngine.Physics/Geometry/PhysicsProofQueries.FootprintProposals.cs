using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Physics.FloatSteps;

namespace KhaozEngine.Physics.Geometry;

internal static partial class PhysicsProofQueries
{
    static bool ReconstructProposals(ReadOnlySpan<AdmittedColliderLeaf> leaves, ReadOnlySpan<int> candidates,
        in SupportFootprintRequest request, PhysicsAabb bounds, SupportFootprintProof scratch,
        CapsuleFeatureCaptureScratch geometry)
    {
        using var walk = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.RepresentedProposalWalk);
        SupportQueryDiagnostics.Record(SupportQueryCounter.Proposals, 2);
        var axis = new DownwardProposal(request.AxisProposal);
        var foot = new DownwardProposal(request.FootProposal);
        var sweepWork = new CapsuleSweepWork();
        int work = candidates.Length;
        int meshRemaining = UncachedFootprintFaces.MaximumMeshWork;
        ReadOnlySpan<double> low = [bounds.Lower.X, bounds.Lower.Y, bounds.Lower.Z];
        ReadOnlySpan<double> high = [bounds.Upper.X, bounds.Upper.Y, bounds.Upper.Z];
        for (int i = 0; i < candidates.Length; i++)
        {
            ref readonly var leaf = ref leaves[candidates[i]];
            bool axisRelevant = axis.CanReach(leaf.Bounds);
            bool footRelevant = foot.CanReach(leaf.Bounds);
            if (!axisRelevant && !footRelevant) continue;
            var form = StreamedFootprintForm(leaf, scratch);
            bool uncached = form?.UsesIndexedMesh ?? StreamsUncachedFaces(leaf, scratch);
            UncachedFootprintFaces faces = default;
            CapsuleFeatureStatus captured;
            if (uncached)
                captured = UncachedFootprintFaces.Prepare(leaf, scratch, geometry, bounds, ref meshRemaining, out faces);
            else if (form is not null) captured = form.Charge(ref work);
            else
            {
                if (!scratch.RepresentedWalk.ReusesGeometry) scratch.PolygonPool.Reset();
                captured = ReadFootprintSource(i, leaf, scratch, geometry, low, high, ref work);
            }
            if (captured != CapsuleFeatureStatus.Complete) return false;
            if ((axisRelevant && !axis.Collect(0, leaf, scratch, ref sweepWork, form, low, high, uncached, faces)) ||
                (footRelevant && !foot.Collect(1, leaf, scratch, ref sweepWork, form, low, high, uncached, faces))) return false;
        }

        return axis.Finish(0, scratch) && foot.Finish(1, scratch);
    }

    struct DownwardProposal
    {
        readonly SupportFootprintProposal _proposal;
        readonly GeometryInterval _startLowest;
        readonly double _radiusSquared;
        readonly PhysicsAabb _initial;
        GeometryInterval _firstHeight;
        bool _invalidStart, _hasExactStart;

        internal DownwardProposal(SupportFootprintProposal proposal)
        {
            _proposal = proposal;
            _startLowest = SupportFootprintProof.ProposalStartLowest(proposal);
            _radiusSquared = (double)proposal.Probe.Radius * proposal.Probe.Radius;
            if (CapsuleSweepAperture.TryCreate(proposal.Start.Position, proposal.Probe.Radius,
                proposal.Probe.Length * 0.5f, Vector3.Zero, out var min, out var max))
                _initial = new(min, max);
            else _initial = PhysicsAabb.AllFinite;
        }

        internal readonly bool CanReach(in PhysicsAabb bounds)
        {
            Vector3 p = _proposal.Start.Position;
            var dx = GeometryInterval.Exact(Math.Clamp((double)p.X, bounds.Lower.X, bounds.Upper.X))
                .Subtract(GeometryInterval.Exact(p.X));
            var dz = GeometryInterval.Exact(Math.Clamp((double)p.Z, bounds.Lower.Z, bounds.Upper.Z))
                .Subtract(GeometryInterval.Exact(p.Z));
            return bounds.Lower.Y <= _initial.Upper.Y &&
                bounds.Upper.Y >= _startLowest.Subtract(GeometryInterval.Exact(_proposal.Distance)).Lower &&
                dx.Square().Add(dz.Square()).Lower <= _radiusSquared;
        }

        internal bool Collect(int index, in AdmittedColliderLeaf leaf, SupportFootprintProof scratch,
            ref CapsuleSweepWork work, RepresentedSupportForm? form, ReadOnlySpan<double> low, ReadOnlySpan<double> high,
            bool uncached, scoped in UncachedFootprintFaces faces)
        {
            bool identityBox = leaf.Represented is BoxShape && IdentityBox(leaf);
            bool needsInitialContact = false, exactLeafStart = false, earlierLeafContact = false;
            if (_initial.Intersects(leaf.Bounds) &&
                !ClassifyStart(leaf, identityBox, scratch, ref work, out needsInitialContact)) return false;
            if (_invalidStart) return true;
            if (uncached)
            {
                var polygon = scratch.PolygonPool.Probe;
                for (int i = 0; i < faces.Count; i++)
                {
                    faces.Read(i, polygon);
                    var sign = SupportFootprintProof.ProposalHeight(polygon, _proposal, sourceHeight: true, out var height);
                    if (!Include(sign, height, ref exactLeafStart, ref earlierLeafContact)) return false;
                }
            }
            else if (form is null)
            {
                foreach (var polygon in scratch.Polygons)
                {
                    var sign = SupportFootprintProof.ProposalHeight(polygon, _proposal, sourceHeight: true, out var height);
                    if (!SupportReferenceEvaluation.Active) polygon.RememberProposalHeight(index, sign, height);
                    if (!Include(sign, height, ref exactLeafStart, ref earlierLeafContact)) return false;
                }
            }
            else
            {
                var owner = new StaticHandle(leaf.LogicalBodyId);
                foreach (var face in form.FacesIn(low, high))
                {
                    var polygon = scratch.PolygonPool.Probe;
                    polygon.BindRepresented(owner, face);
                    var sign = SupportFootprintProof.ProposalHeight(polygon, _proposal, sourceHeight: true, out var height);
                    if (!Include(sign, height, ref exactLeafStart, ref earlierLeafContact)) return false;
                }
            }
            ReadOnlySpan<SupportCurvedLeaf> curves = uncached ? [] :
                form is null ? CollectionsMarshal.AsSpan(scratch.Curves) : form.Curves;
            foreach (ref readonly var curved in curves)
                for (int part = 0; part < curved.Parts; part++)
                {
                    var sign = scratch.CurvedProposalHeight(curved, part, _proposal, out var height);
                    if (!Include(sign, height, ref exactLeafStart, ref earlierLeafContact)) return false;
                }
            _hasExactStart |= exactLeafStart;
            return !needsInitialContact || exactLeafStart && !earlierLeafContact;
        }

        bool ClassifyStart(in AdmittedColliderLeaf leaf, bool identityBox,
            SupportFootprintProof scratch, ref CapsuleSweepWork work, out bool needsInitialContact)
        {
            needsInitialContact = false;
            if (identityBox && leaf.Represented is BoxShape box)
            {
                var sign = ClosedBoxProposal.Classify(_proposal, leaf.Pose.Position, box.HalfExtents, 0);
                _invalidStart |= sign == GeometrySign.Negative;
                return sign != GeometrySign.Unresolved;
            }
            // Downward motion at exact radial tangency to a vertical cylinder cannot enter its side.
            if (leaf.Represented is CylinderShape cylinder && ClosedCylinderProposal.IsRadiallyTangent(_proposal, leaf, cylinder))
                return true;
            var dimensions = new CapsuleQueryDimensions(_proposal.Probe.Radius, _proposal.Probe.Length);
            var pose = _proposal.Start.Position;
            var filter = QueryFilter.StaticsOnly with { CullBackFaces = true };
            var sweep = scratch.ProposalSweep;
            var stationary = SweepInitial(leaf, dimensions, pose, filter, ref work, sweep);
            if (stationary.Status == CapsuleSweepStatus.Clear) return true;
            if (stationary.Status == CapsuleSweepStatus.Unresolved) return false;
            var inner = new CapsuleQueryDimensions(FloatUlp.Down(dimensions.Radius), dimensions.Length);
            _invalidStart |= SweepInitial(leaf, inner, pose, filter, ref work, sweep).Status == CapsuleSweepStatus.Hit;
            // A same-radius hit alone can only establish closed contact. The forward strata must prove its endpoint.
            needsInitialContact = !_invalidStart;
            return true;
        }

        static CapsuleSweepResult SweepInitial(in AdmittedColliderLeaf leaf, in CapsuleQueryDimensions capsule,
            Vector3 centre, QueryFilter filter, ref CapsuleSweepWork work, CapsuleSweepProofScratch scratch) =>
            leaf.Represented is SnapshotMeshShape mesh
                ? CapsuleLeafSweepProof.SweepStationaryMesh(leaf, mesh, capsule, centre, filter, ref work, scratch, out _,
                    excludeBackFaces: true)
                : SweepLeaf(leaf, capsule, centre, Vector3.Zero, filter, ref work, scratch);

        bool Include(GeometrySign sign, GeometryInterval height, ref bool exactLeafStart, ref bool earlierLeafContact)
        {
            if (sign == GeometrySign.Negative) return true;
            if (sign != GeometrySign.Positive || !height.IsResolved) return false;
            var distance = _startLowest.Subtract(height);
            if (distance.Upper < 0)
            {
                earlierLeafContact = true;
                return true;
            }
            if (distance.Lower > _proposal.Distance) return true;
            if (distance.Lower < 0 || distance.Upper > _proposal.Distance)
            {
                if (height.Lower != height.Upper) return false;
                var exact = FeatureNumber.Exact(_proposal.Start.Position.Y)
                    .Subtract(FeatureNumber.Exact(_proposal.Probe.Length * 0.5))
                    .Subtract(FeatureNumber.Exact(_proposal.Probe.Radius))
                    .Subtract(FeatureNumber.Exact(height.Lower));
                if (exact.Compare(FeatureNumber.Exact(0)) == GeometrySign.Zero)
                    exactLeafStart = true;
                else if (exact.Compare(FeatureNumber.Exact(_proposal.Distance)) != GeometrySign.Zero)
                    return false;
            }
            _firstHeight = _firstHeight.IsResolved
                ? GeometryInterval.Enclose(Math.Max(height.Lower, _firstHeight.Lower), Math.Max(height.Upper, _firstHeight.Upper))
                : height;
            return true;
        }

        internal readonly bool Finish(int index, SupportFootprintProof scratch)
        {
            if (_invalidStart)
                scratch.InvalidProposalStart(index, _startLowest);
            else if (_firstHeight.IsResolved)
            {
                var distance = _startLowest.Subtract(_firstHeight);
                float sample = _hasExactStart ? 0 : (float)(distance.Lower + (distance.Upper - distance.Lower) * 0.5);
                double centre = _proposal.Start.Position.Y - sample;
                double offset = (double)_proposal.Probe.Length * 0.5 + _proposal.Probe.Radius;
                if (Math.Max(Math.Abs(centre - offset - _firstHeight.Lower),
                    Math.Abs(centre - offset - _firstHeight.Upper)) > scratch.ProposalContactBand) return false;
                scratch.BeginProposalContact(index, sample, authenticated: true);
            }
            return true;
        }
    }
}
