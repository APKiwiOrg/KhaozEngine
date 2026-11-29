using System;
using System.Numerics;
using KhaozEngine.Physics.FloatSteps;

namespace KhaozEngine.Physics.Geometry;

internal static partial class PhysicsProofQueries
{
    static bool ReconstructProposals(PhysicsEvidenceSnapshot snapshot, ReadOnlySpan<int> candidates,
        in SupportFootprintRequest request, PhysicsAabb bounds, SupportFootprintProof scratch,
        CapsuleFeatureCaptureScratch geometry)
    {
        var axis = new DownwardProposal(request.AxisProposal);
        var foot = new DownwardProposal(request.FootProposal);
        var sweep = new CapsuleSweepProofScratch();
        var sweepWork = new CapsuleSweepWork();
        int work = candidates.Length;
        ReadOnlySpan<double> low = [bounds.Lower.X, bounds.Lower.Y, bounds.Lower.Z];
        ReadOnlySpan<double> high = [bounds.Upper.X, bounds.Upper.Y, bounds.Upper.Z];
        foreach (int candidate in candidates)
        {
            ref readonly var leaf = ref snapshot.Leaves[candidate];
            bool axisRelevant = axis.CanReach(leaf.Bounds);
            bool footRelevant = foot.CanReach(leaf.Bounds);
            if (!axisRelevant && !footRelevant) continue;
            geometry.Reset();
            scratch.RecycleProposalGeometry();
            if (CaptureSupport(leaf, geometry, scratch.PolygonPool, scratch.Polygons, scratch.Curves,
                low, high, 0, footprint: true, ref work) != CapsuleFeatureStatus.Complete)
                return false;
            if ((axisRelevant && !axis.Collect(leaf, scratch, sweep, ref sweepWork)) ||
                (footRelevant && !foot.Collect(leaf, scratch, sweep, ref sweepWork))) return false;
        }

        scratch.RecycleProposalGeometry();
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

        internal bool Collect(in AdmittedColliderLeaf leaf, SupportFootprintProof scratch,
            CapsuleSweepProofScratch sweep, ref CapsuleSweepWork work)
        {
            bool identityBox = leaf.Represented is BoxShape && IdentityBox(leaf);
            bool needsInitialContact = false, exactLeafStart = false, earlierLeafContact = false;
            if (_initial.Intersects(leaf.Bounds) &&
                !ClassifyStart(leaf, identityBox, sweep, ref work, out needsInitialContact)) return false;
            if (_invalidStart) return true;
            foreach (var polygon in scratch.Polygons)
            {
                if (!SupportRectangleContact.TryLowest(polygon, _proposal, out var sign, out var height))
                    sign = SupportFootprintProposalGeometry.Lowest(polygon, _proposal, out height, sourceHeight: true);
                if (!Include(sign, height, ref exactLeafStart, ref earlierLeafContact)) return false;
            }
            foreach (var curved in scratch.Curves)
                for (int part = 0; part < curved.Parts; part++)
                {
                    var sign = scratch.CurvedProposalHeight(curved, part, _proposal, out var height);
                    if (!Include(sign, height, ref exactLeafStart, ref earlierLeafContact)) return false;
                }
            _hasExactStart |= exactLeafStart;
            return !needsInitialContact || exactLeafStart && !earlierLeafContact;
        }

        bool ClassifyStart(in AdmittedColliderLeaf leaf, bool identityBox,
            CapsuleSweepProofScratch sweep, ref CapsuleSweepWork work, out bool needsInitialContact)
        {
            needsInitialContact = false;
            if (identityBox && leaf.Represented is BoxShape box)
            {
                var sign = ClosedBoxProposal.Classify(_proposal, leaf.Pose.Position, box.HalfExtents, 0);
                _invalidStart |= sign == GeometrySign.Negative;
                return sign != GeometrySign.Unresolved;
            }
            var dimensions = new CapsuleQueryDimensions(_proposal.Probe.Radius, _proposal.Probe.Length);
            var pose = _proposal.Start.Position;
            var filter = QueryFilter.StaticsOnly with { CullBackFaces = true };
            var stationary = SweepLeaf(leaf, dimensions, pose, Vector3.Zero, filter, ref work, sweep);
            if (stationary.Status == CapsuleSweepStatus.Clear) return true;
            if (stationary.Status == CapsuleSweepStatus.Unresolved) return false;
            var inner = new CapsuleQueryDimensions(FloatUlp.Down(dimensions.Radius), dimensions.Length);
            _invalidStart |= SweepLeaf(leaf, inner, pose, Vector3.Zero, filter, ref work, sweep).Status == CapsuleSweepStatus.Hit;
            // A same-radius hit alone can only establish closed contact. The forward strata must prove its endpoint.
            needsInitialContact = !_invalidStart;
            return true;
        }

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
