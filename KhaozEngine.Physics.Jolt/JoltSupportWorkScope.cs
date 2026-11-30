using System;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal readonly record struct PhysicsSupportWork(int Footprints, int CandidateScans, int SourceWalks, int ProposalWalks,
    int ProposalHeightEvaluations, int NativeProposalCasts, int BroadphaseTraversals, int FormBinds,
    long SharedFaceFacts, int IndexedLeafVisits, long BroadphaseCandidates);

internal sealed class JoltSupportWorkScope : IDisposable
{
    private readonly Action<ContactAllocationPhase, bool>? _observer;
    private readonly SupportQueryDiagnostics.ThreadState _prior;
    private readonly int? _priorLeafVisits;
    private int _footprints, _scans, _sources, _proposals, _heights, _casts, _traversals, _binds;

    internal JoltSupportWorkScope()
    {
        _priorLeafVisits = PhysicsCandidateIndex.ExchangeLeafVisits(0);
        _prior = SupportQueryDiagnostics.Exchange(SupportQueryDiagnostics.ThreadState.Fresh(true));
        _observer = ContactAllocationDiagnostics.Exchange(Observe);
    }

    internal PhysicsSupportWork Work
    {
        get
        {
            var query = SupportQueryDiagnostics.Snapshot();
            return new(_footprints, _scans, _sources, _proposals, _heights, _casts, _traversals, _binds,
                query.SharedMemberFacts, PhysicsCandidateIndex.LeafVisits, query.SelectedStatics);
        }
    }

    internal void Reset()
    {
        _footprints = _scans = _sources = _proposals = _heights = _casts = _traversals = _binds = 0;
        SupportQueryDiagnostics.Reset();
        PhysicsCandidateIndex.ExchangeLeafVisits(0);
    }

    private void Observe(ContactAllocationPhase phase, bool entering)
    {
        _observer?.Invoke(phase, entering);
        if (!entering) return;
        switch (phase)
        {
            case ContactAllocationPhase.SupportColumnSetup: _footprints++; break;
            case ContactAllocationPhase.RepresentedCandidateScan: _scans++; break;
            case ContactAllocationPhase.RepresentedSourceWalk: _sources++; break;
            case ContactAllocationPhase.RepresentedProposalWalk: _proposals++; break;
            case ContactAllocationPhase.RepresentedProposalHeight: _heights++; break;
            case ContactAllocationPhase.SupportProposals: _casts++; break;
            case ContactAllocationPhase.SupportTraversal: _traversals++; break;
            case ContactAllocationPhase.SupportMaterialization: _binds++; break;
        }
    }

    public void Dispose()
    {
        ContactAllocationDiagnostics.SetObserver(_observer);
        SupportQueryDiagnostics.Exchange(_prior);
        PhysicsCandidateIndex.ExchangeLeafVisits(_priorLeafVisits);
    }
}
