using System;
using System.Runtime.CompilerServices;
using KhaozEngine.Physics;

namespace KhaozEngine.Physics.Geometry;

internal partial class SupportFootprintProof
{
    // The two geometry families have large, mutually exclusive value temporaries.
    // Keep their frames separate from capture and from each other.
    [MethodImpl(MethodImplOptions.NoInlining)]
    CapsuleFeatureStatus CollectPolygons()
    {
        foreach (SupportPolygon polygon in Polygons)
        {
            var status = CollectPolygon(polygon);
            if (status != CapsuleFeatureStatus.Complete) return status;
        }
        return CapsuleFeatureStatus.Complete;
    }

    internal CapsuleFeatureStatus CollectRepresentedSource(StaticHandle owner, RepresentedSupportForm form,
        ReadOnlySpan<double> low, ReadOnlySpan<double> high)
    {
        foreach (var face in form.FacesIn(low, high))
        {
            var polygon = PolygonPool.Probe;
            polygon.BindRepresented(owner, face);
            int first = _count;
            var status = CollectPolygon(polygon);
            if (status != CapsuleFeatureStatus.Complete) return status;
            if (_count == first) continue;
            var retained = PolygonPool.Rent();
            retained.BindRepresented(owner, face);
            _members[first] = _members[first] with { Polygon = retained };
        }
        return CollectCurves(owner, form.Curves);
    }

    internal CapsuleFeatureStatus CollectUncachedFaces(scoped in UncachedFootprintFaces faces)
    {
        for (int i = 0; i < faces.Count; i++)
        {
            var polygon = PolygonPool.Probe;
            faces.Read(i, polygon);
            int first = _count;
            var status = CollectPolygon(polygon);
            if (status != CapsuleFeatureStatus.Complete) return status;
            if (_count == first) continue;
            var retained = PolygonPool.Rent();
            faces.Read(i, retained);
            _members[first] = _members[first] with { Polygon = retained };
        }
        return CapsuleFeatureStatus.Complete;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private CapsuleFeatureStatus CollectPolygon(SupportPolygon polygon)
    {
        GeometrySign admitted;
        SupportFootprintMember value;
        using (ContactAllocationDiagnostics.Begin(ContactAllocationPhase.SupportExtrema))
            admitted = SupportFootprintPolygon.Measure(polygon, _request, Bounds,
                _columnBottom, _columnTop, out value);
        if (admitted == GeometrySign.Unresolved) return CapsuleFeatureStatus.Unsupported;
        if (admitted == GeometrySign.Negative) return CapsuleFeatureStatus.Complete;
        byte mask = 0;
        using (ContactAllocationDiagnostics.Begin(ContactAllocationPhase.SupportContacts))
        {
            for (int proposal = 0; proposal < 2; proposal++)
            {
                if (_verdicts[proposal].Status != SupportProposalStatus.Contact) continue;
                GeometrySign member = ContactMember(polygon, proposal);
                if (member == GeometrySign.Unresolved) return CapsuleFeatureStatus.Unsupported;
                if (member != GeometrySign.Positive) continue;
                mask |= (byte)(1 << proposal);
                if (!_belowBandPass && !ContactHeight(polygon, proposal, sourceHeight: true))
                    return CapsuleFeatureStatus.Unsupported;
            }
        }
        return Retain(new(polygon, default, 0, value with { ProposalMask = mask }));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    CapsuleFeatureStatus CollectCurves(StaticHandle owner, ReadOnlySpan<SupportCurvedLeaf> curves)
    {
        using var phase = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.SupportCurved);
        foreach (ref readonly SupportCurvedLeaf leaf in curves)
            for (int part = 0; part < leaf.Parts; part++)
            {
                GeometrySign admitted = _curvedKernel.Measure(owner, leaf, part, _request, out SupportFootprintMember value);
                if (admitted == GeometrySign.Unresolved) return CapsuleFeatureStatus.Unsupported;
                if (admitted == GeometrySign.Negative) continue;
                byte mask = 0;
                for (int proposal = 0; proposal < 2; proposal++)
                {
                    if (_verdicts[proposal].Status != SupportProposalStatus.Contact) continue;
                    GeometrySign context = CurvedContactMember(owner, leaf, part, proposal);
                    if (context == GeometrySign.Unresolved) return CapsuleFeatureStatus.Unsupported;
                    if (context != GeometrySign.Positive) continue;
                    mask |= (byte)(1 << proposal);
                    if (!_belowBandPass && !CurvedContactHeight(leaf, part, proposal)) return CapsuleFeatureStatus.Unsupported;
                }
                CapsuleFeatureStatus retained = Retain(new(null, leaf, part, value with { ProposalMask = mask }));
                if (retained != CapsuleFeatureStatus.Complete) return retained;
            }
        return _curvedWork.Failed ? CapsuleFeatureStatus.Unsupported : CapsuleFeatureStatus.Complete;
    }
}
