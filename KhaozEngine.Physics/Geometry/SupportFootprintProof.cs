using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Physics;
using StaticHandle = KhaozEngine.Physics.StaticHandle;

namespace KhaozEngine.Physics.Geometry;

/// <summary>Collects bounded footprint members and their proposal contexts before publishing joins.</summary>
internal partial class SupportFootprintProof
{
    readonly record struct Member(SupportPolygon? Polygon, SupportCurvedLeaf Curved, int Part, SupportFootprintMember Value);
    readonly Member[] _members = new Member[SupportFootprintResult.MaximumElements];
    readonly ulong[] _matrix = new ulong[1024];
    readonly SupportSourceIncidence _incidence = new();
    readonly SupportPolygon?[] _sourceMembers = new SupportPolygon?[SupportFootprintResult.MaximumElements];
    internal readonly SupportPolygonPool PolygonPool = new();
    internal readonly SupportSegmentPolygon Kernel = new();
    internal readonly List<SupportCurvedLeaf> Curves = [];
    readonly SupportFootprintCurved _curvedKernel;
    readonly SupportCurvedWork _curvedWork;
    CapsuleSweepProofScratch? _proposalSweep;
    internal CapsuleSweepProofScratch ProposalSweep => _proposalSweep ??= new();
    internal bool WorkFailed => _curvedWork.Failed;
    internal SupportCurvedWorkObservation CurvedWork => _curvedWork.Snapshot;

    public SupportFootprintProof() : this(SupportCurvedWork.MaximumWork) { }

    internal SupportFootprintProof(int curvedWorkLimit = SupportCurvedWork.MaximumWork)
    {
        _curvedWork = new(curvedWorkLimit);
        _curvedKernel = new(_curvedWork);
    }
    readonly SupportTangentKernel _contactKernel = new();
    internal readonly List<SupportPolygon> Polygons = [];
    private RepresentedFootprintWalk? _representedWalk;
    internal RepresentedFootprintWalk RepresentedWalk => _representedWalk ??= new();
    readonly SupportProposalVerdict[] _verdicts = new SupportProposalVerdict[2];
    readonly FeaturePoint[] _contactStarts = new FeaturePoint[2], _contactEnds = new FeaturePoint[2],
        _contactDirections = new FeaturePoint[2];
    readonly bool[] _authenticated = new bool[2];
    readonly double[] _contactLow = new double[2], _contactHigh = new double[2];
    readonly bool[] _hasContactGeometry = new bool[2];
    SupportFootprintRequest _request;
    internal SupportFootprintBounds Bounds { get; private set; }
    double _columnBottom, _columnTop;
    int _count;

    /// <summary>Lets JoinedEdgeContinuityTests and LiveJoins publish the same admitted polygon members directly.</summary>
    internal void SeedMembersForTests(ReadOnlySpan<(SupportPolygon Polygon, SupportFootprintMember Value)> admitted)
    {
        for (int i = 0; i < admitted.Length; i++)
            _members[i] = new(admitted[i].Polygon, default, 0, admitted[i].Value);
        _count = admitted.Length;
    }

    /// <summary>Injects uncertain polygon geometry and returns copied observations.</summary>
    internal SupportPolygonUncertaintyObservation[] InjectPolygonUncertaintyForTests(StaticHandle owner, int elementId,
        ReadOnlySpan<FeaturePoint> vertices, FeaturePoint normal)
    {
        List<SupportPolygonUncertaintyObservation> observations = [];
        foreach (SupportPolygon polygon in Polygons)
            if (polygon.Static == owner && polygon.ElementId == elementId)
            {
                polygon.Begin(polygon.Static, polygon.ElementId, vertices.Length);
                for (int i = 0; i < vertices.Length; i++)
                    polygon.Set(i, vertices[i], FeaturePoint.Subtract(vertices[(i + 1) % vertices.Length], vertices[i]));
                polygon.Finish(normal);
                observations.Add(new(polygon.Static, polygon.ElementId, polygon.Vertices.ToArray(),
                    polygon.Normal, polygon.HasSource));
            }
        return observations.ToArray();
    }

    /// <summary>Copies tilted proof counters and refusal flags without lending the retained proof storage.</summary>
    internal SupportTiltedCurvedObservation TiltedObservationForTests => _curvedKernel.TiltedObservationForTests;

    /// <summary>Lets CurvedWork inject an exhausted work account before publication.</summary>
    internal SupportCurvedWork CurvedWorkForTests => _curvedWork;

    /// <summary>Lets CurvedWork verify that admission retained a member before injecting a refusal.</summary>
    internal int MemberCountForTests => _count;
    internal int MemberCount => _count;
    private int[]? _uncachedFaceIndices;
    internal Span<int> UncachedFaceIndices(int capacity)
    {
        if (_uncachedFaceIndices is null || _uncachedFaceIndices.Length < capacity)
            _uncachedFaceIndices = new int[capacity];
        return _uncachedFaceIndices.AsSpan(0, capacity);
    }

    /// <summary>Lets CurvedWork verify the below-band pass used by its late-refusal regression.</summary>
    internal bool BelowBandPassForTests => _belowBandPass;

    internal bool Begin(in SupportFootprintRequest request)
    {
        _curvedWork.Begin();
        _request = request;
        _count = 0;
        _belowBandPass = _hasBelowBand = false;
        _primaryCount = 0;
        _curvedKernel.ResetStatistics();
        PolygonPool.Reset();
        Array.Clear(_verdicts);
        Array.Clear(_authenticated);
        Array.Clear(_hasContactGeometry);
        using var phase = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.SupportColumnSetup);
        bool boundsKnown = SupportFootprintBounds.TryCreate(request, out var bounds);
        Bounds = bounds;
        return boundsKnown && SupportFootprintBounds.TryColumn(request, out _columnBottom, out _columnTop);
    }

    internal float ProposalContactBand => _request.ContactBand;

    internal GeometrySign CurvedProposalHeight(in SupportCurvedLeaf leaf, int part,
        in SupportFootprintProposal proposal, out GeometryInterval height) =>
        _curvedKernel.Lowest(leaf, part, proposal, _request.BandLower, _request.BandUpper, out height);

    internal static GeometryInterval ProposalStartLowest(in SupportFootprintProposal proposal) =>
        GeometryInterval.Exact(proposal.Start.Position.Y)
            .Subtract(GeometryInterval.Exact(proposal.Probe.Length).Multiply(GeometryInterval.Exact(0.5)))
            .Subtract(GeometryInterval.Exact(proposal.Probe.Radius));

    internal void InvalidProposalStart(int index, GeometryInterval startLowest) =>
        _verdicts[index] = new(SupportProposalStatus.InvalidStart, startLowest.Lower, startLowest.Upper);

    internal void Proposal(int index, SweepHit? hit) =>
        Proposal(index, hit.HasValue, hit.GetValueOrDefault());

    internal void Proposal(int index, bool hit, in SweepHit contact)
    {
        if (!hit) return;
        var proposal = index == 0 ? _request.AxisProposal : _request.FootProposal;
        if (contact.Distance == 0 && contact.Normal == Vector3.Zero)
            InvalidProposalStart(index, ProposalStartLowest(proposal));
        else BeginProposalContact(index, contact.Distance, contact.Body.HasValue);
    }

    internal void BeginProposalContact(int index, float distance, bool authenticated)
    {
        var proposal = index == 0 ? _request.AxisProposal : _request.FootProposal;
        _authenticated[index] = authenticated;
        _verdicts[index] = new(SupportProposalStatus.Contact, 0, 0);
        FeaturePoint centre = FeaturePoint.Exact(new(proposal.Start.Position.X,
            proposal.Start.Position.Y - distance, proposal.Start.Position.Z));
        FeatureNumber half = FeatureNumber.Exact(proposal.Probe.Length).Multiply(FeatureNumber.Exact(0.5));
        _contactStarts[index] = new(centre.X, centre.Y.Subtract(half), centre.Z);
        _contactEnds[index] = new(centre.X, centre.Y.Add(half), centre.Z);
        _contactDirections[index] = FeaturePoint.Subtract(_contactEnds[index], _contactStarts[index]);
    }

    /// <summary>The retained contact segment of proposal <paramref name="index"/>, as the kernel receives it.</summary>
    internal (FeaturePoint Start, FeaturePoint Direction) ContactSegment(int index) =>
        (_contactStarts[index], _contactDirections[index]);

    // A certified separation decides Negative before the kernel only where the kernel's verdict is a resolved
    // Negative, and the rectangle certificate only the kernel's own resolved verdict. The reference evaluator always
    // runs the kernel.
    internal GeometrySign ContactMember(SupportPolygon polygon, int index)
    {
        SupportFootprintProposal proposal = index == 0 ? _request.AxisProposal : _request.FootProposal;
        if (!SupportReferenceEvaluation.Active && SupportContactPrefilter.Separated(polygon, _contactStarts[index],
            _contactDirections[index], proposal.Probe.Radius, _request.ContactBand))
        {
            SupportQueryDiagnostics.Record(SupportQueryCounter.PrefilterRejects);
            return GeometrySign.Negative;
        }
        if (SupportPlanarProposal.Contact(polygon, _contactStarts[index], _contactDirections[index],
            proposal.Probe.Radius, _request.ContactBand))
        {
            using var phase = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.SupportPlanarContact);
            return GeometrySign.Positive;
        }
        GeometrySign neighbour = SupportPlanarNeighbour.Contact(polygon, _contactStarts[index], _contactDirections[index],
            proposal.Probe.Radius, _request.ContactBand);
        if (neighbour != GeometrySign.Unresolved) return neighbour;
        GeometrySign rectangle = SupportRectangleContact.Sign(polygon, _contactStarts[index], _contactDirections[index],
            proposal.Probe.Radius, _request.ContactBand);
        if (rectangle != GeometrySign.Unresolved) return rectangle;
        SupportDistance distance = Kernel.MeasureFootprintContact(_contactStarts[index], _contactDirections[index],
            polygon, _request.ContactBand);
        if (!distance.IsResolved) return GeometrySign.Unresolved;
        GeometryInterval separation = GeometryInterval.Enclose(distance.Lower, distance.Upper)
            .Subtract(GeometryInterval.Exact(proposal.Probe.Radius));
        if (!separation.IsResolved) return GeometrySign.Unresolved;
        return separation.Lower <= _request.ContactBand && distance.Front ? GeometrySign.Positive : GeometrySign.Negative;
    }

    bool ContactHeight(SupportPolygon polygon, int index, bool sourceHeight = false)
    {
        SupportFootprintProposal proposal = index == 0 ? _request.AxisProposal : _request.FootProposal;
        if (!sourceHeight || !polygon.TryProposalHeight(index, out var height, out var bounds))
            height = ProposalHeight(polygon, proposal, sourceHeight, out bounds);
        if (height == GeometrySign.Unresolved) return false;
        if (height != GeometrySign.Positive) return true;
        _contactLow[index] = _hasContactGeometry[index] ? Math.Max(_contactLow[index], bounds.Lower) : bounds.Lower;
        _contactHigh[index] = _hasContactGeometry[index] ? Math.Max(_contactHigh[index], bounds.Upper) : bounds.Upper;
        _hasContactGeometry[index] = true;
        return true;
    }

    internal static GeometrySign ProposalHeight(SupportPolygon polygon, in SupportFootprintProposal proposal,
        bool sourceHeight, out GeometryInterval bounds)
    {
        using var height = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.RepresentedProposalHeight);
        return sourceHeight && SupportRectangleContact.TryLowest(polygon, proposal, out var sign, out bounds)
            ? sign : SupportFootprintProposalGeometry.Lowest(polygon, proposal, out bounds, sourceHeight);
    }

    GeometrySign CurvedContactMember(StaticHandle owner, in SupportCurvedLeaf leaf, int part, int index)
    {
        SupportFootprintProposal proposal = index == 0 ? _request.AxisProposal : _request.FootProposal;
        using var phase = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.SupportCurvedContact);
        _contactKernel.Reset(_contactStarts[index], _contactEnds[index],
            GeometryInterval.Exact(proposal.Probe.Radius), _request.ContactBand);
        return _contactKernel.MeasureSign(owner, leaf, part);
    }

    bool CurvedContactHeight(in SupportCurvedLeaf leaf, int part, int index)
    {
        SupportFootprintProposal proposal = index == 0 ? _request.AxisProposal : _request.FootProposal;
        GeometrySign height = _curvedKernel.Lowest(leaf, part, proposal, _request.BandLower, _request.BandUpper, out var bounds);
        if (height == GeometrySign.Unresolved) return false;
        if (height != GeometrySign.Positive) return true;
        _contactLow[index] = _hasContactGeometry[index] ? Math.Max(_contactLow[index], bounds.Lower) : bounds.Lower;
        _contactHigh[index] = _hasContactGeometry[index] ? Math.Max(_contactHigh[index], bounds.Upper) : bounds.Upper;
        _hasContactGeometry[index] = true;
        return true;
    }

    bool RefineContact(in Member member, int index) => member.Polygon is { } polygon ?
        ContactHeight(polygon, index, sourceHeight: true) : CurvedContactHeight(member.Curved, member.Part, index);

    internal void KeepMemberPolygons(int firstPolygon, int firstMember)
    {
        int count = 0;
        for (int i = firstMember; i < _count; i++)
            if (_members[i].Polygon is { } polygon)
                _sourceMembers[count++] = polygon;
        var retained = _sourceMembers.AsSpan(0, count);
        PolygonPool.KeepFrom(firstPolygon, retained);
        retained.Clear();
    }

    internal void TrimOversizedGeometry()
    {
        const int limit = SupportFootprintResult.MaximumElements;
        if (PolygonPool.RetainedCount <= limit) return;
        PolygonPool.Trim(limit);
        Polygons.Clear();
        if (Polygons.Capacity > limit) Polygons.Capacity = limit;
    }

    internal CapsuleFeatureStatus CollectSource(StaticHandle owner)
    {
        CapsuleFeatureStatus polygons = CollectPolygons();
        return polygons != CapsuleFeatureStatus.Complete ? polygons : CollectCurves(owner, CollectionsMarshal.AsSpan(Curves));
    }

    internal SupportFootprintResult Refused(CapsuleFeatureStatus status) =>
        SupportFootprintResult.Refused(status, status == CapsuleFeatureStatus.CapacityExceeded ? _count : 0);

    internal SupportFootprintResult Commit(IPhysicsWorld receiver, IPhysicsQueryLease lease,
        Span<SupportFootprintMember> members, Span<ulong> joins, bool certificationJoins,
        AuthoredSupportOutput authored = default)
    {
        using var phase = _curvedWork.Failed ? default : ContactAllocationDiagnostics.Begin(ContactAllocationPhase.SupportJoins);
        var payload = Evaluate(members.Length, joins.Length, certificationJoins, authored);
        if (payload.Status != CapsuleFeatureStatus.Complete) return payload;
        var result = SupportFootprintResult.Completed(receiver, lease, payload.Members, payload.Witnesses,
            payload.AxisVerdict, payload.FootVerdict);
        CopyTo(members, joins, authored);
        return result;
    }

    /// <summary>Checks capacity and support evidence and computes the requested joins.</summary>
    internal SupportFootprintResult Evaluate(int rowCapacity, int joinCapacity, bool certificationJoins,
        AuthoredSupportOutput authored)
    {
        if (_curvedWork.Failed) return Refused(CapsuleFeatureStatus.Unsupported);
        int stride = SupportFootprintResult.JoinWordsFor(_count);
        if (_count > SupportFootprintResult.MaximumElements || rowCapacity < _count || joinCapacity < _count * stride || !authored.Fits(_count))
            return Refused(CapsuleFeatureStatus.CapacityExceeded);
        for (int index = 0; index < 2; index++)
        {
            if (_verdicts[index].Status != SupportProposalStatus.Contact) continue;
            if (!_authenticated[index] || !_hasContactGeometry[index]) return Refused(CapsuleFeatureStatus.Unsupported);
            double low = _contactLow[index], high = _contactHigh[index];
            if (BandUncertain(low, high))
            {
                _hasContactGeometry[index] = false;
                for (int member = 0; member < _count; member++)
                    if ((_members[member].Value.ProposalMask & (1 << index)) != 0 &&
                        !RefineContact(_members[member], index))
                        return Refused(CapsuleFeatureStatus.Unsupported);
                if (!_hasContactGeometry[index]) return Refused(CapsuleFeatureStatus.Unsupported);
                low = _contactLow[index]; high = _contactHigh[index];
            }
            // An uncertain side of either inclusive band boundary is a refusal, never a rounded sweep sign.
            if (BandUncertain(low, high)) return Refused(CapsuleFeatureStatus.Unsupported);
            _verdicts[index] = new(SupportProposalStatus.Contact, low, high);
        }
        _members.AsSpan(0, _count).Sort(static (a, b) => a.Value.Static != b.Value.Static
            ? a.Value.Static.Value.CompareTo(b.Value.Static.Value) : a.Value.ElementId.CompareTo(b.Value.ElementId));
        Span<ulong> matrix = _matrix.AsSpan(0, _count * stride);
        matrix.Clear();
        bool readPairsOnly = certificationJoins && !SupportReferenceEvaluation.Active;
        for (int i = 0; i < _count; i++)
            _sourceMembers[i] = !readPairsOnly || _members[i].Value.UpwardLower > 0 ? _members[i].Polygon : null;
        _incidence.Build(_sourceMembers.AsSpan(0, _count));
        for (int first = 0; first < _count; first++)
            for (int second = first + 1; second < _count; second++)
            {
                if (readPairsOnly && (_sourceMembers[first] is null || _sourceMembers[second] is null))
                {
                    SupportQueryDiagnostics.Record(SupportQueryCounter.JoinsSkipped);
                    continue;
                }
                SupportQueryDiagnostics.Record(SupportQueryCounter.JoinPairs);
                if (_sourceMembers[first] is not { } a || _sourceMembers[second] is not { } b) continue;
                if (SupportNeighborhoodJoins.Separated(a, b, _request.ContactBand))
                {
                    SupportQueryDiagnostics.Record(SupportQueryCounter.JoinsPruned);
                    continue;
                }
                // The reference proves every meeting geometrically.
                bool topology = !SupportReferenceEvaluation.Active && SupportNeighborhoodJoins.TopologyMeets(a, b);
                GeometrySign joined = SupportNeighborhoodJoins.Joined(a, b, _request.ContactBand, Kernel,
                    _incidence, first, second, topology);
                if (joined == GeometrySign.Unresolved) return Refused(CapsuleFeatureStatus.Unsupported);
                if (joined != GeometrySign.Positive) continue;
                SupportQueryDiagnostics.Record(
                    topology ? SupportQueryCounter.TopologyJoins : SupportQueryCounter.JoinsProved);
                matrix[first * stride + second / 64] |= 1UL << (second % 64);
                matrix[second * stride + first / 64] |= 1UL << (first % 64);
            }
        if (_curvedWork.Failed) return Refused(CapsuleFeatureStatus.Unsupported);
        int witnesses = 0;
        for (int i = 0; i < _count; i++) witnesses += _members[i].Value.WitnessCount;
        return SupportFootprintResult.Unstamped(_count, witnesses, _verdicts[0], _verdicts[1]);
    }

    internal void CopyTo(Span<SupportFootprintMember> members, Span<ulong> joins, AuthoredSupportOutput authored)
    {
        for (int i = 0; i < _count; i++)
        {
            var member = _members[i];
            members[i] = member.Value;
            authored.Write(i, member.Polygon?.AuthoredElementId ?? member.Value.ElementId);
        }
        _matrix.AsSpan(0, _count * SupportFootprintResult.JoinWordsFor(_count)).CopyTo(joins);
    }

    bool BandUncertain(double low, double high) =>
        (low < _request.BandLower && high >= _request.BandLower) ||
        (low <= _request.BandUpper && high > _request.BandUpper);
}
