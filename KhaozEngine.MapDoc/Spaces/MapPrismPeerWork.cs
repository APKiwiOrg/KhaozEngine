using KhaozEngine.Diagnostics;

namespace KhaozEngine.MapDoc.Spaces;

/// <summary>Bounds all distinct overlapping candidates in one strict peer pass.</summary>
internal sealed class MapPrismPeerWork
{
    internal const int Limit = 262_144;
    internal const string Budget = "MaxPrismPeerChecks";
    internal int Charged { get; private set; }

    internal void Charge()
    {
        int next = Charged + 1;
        if (CapacityDemandDiagnostics.Check(this, "MapPrismPeerWork.Charge", Budget, Charged, 1, Limit,
            next > Limit, CapacityDemandLifetime.Cumulative))
            throw MapMembershipWorkLimit.Refusal(Budget, next, Limit);
        Charged = next;
    }
}
