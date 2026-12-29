using KhaozEngine.Diagnostics;
using KhaozEngine.MapDoc.Storage;

namespace KhaozEngine.MapDoc.Spaces;

internal sealed class MapPrismFragmentWork(long limit = MapPrismFragmentWork.Limit)
{
    internal const long Limit = 1_048_576;
    internal const string Budget = "MaxPrismFragmentWork";
    internal long Charged { get; private set; }
    internal long Clips { get; private set; }

    internal void CheckBounds() => Charge(1);

    internal void Clip(int vertices, int edges)
    {
        Charge((long)edges * (vertices + (long)edges - 1));
        Clips++;
    }

    void Charge(long steps)
    {
        long next = checked(Charged + steps);
        if (CapacityDemandDiagnostics.Check(this, "MapPrismFragmentWork.Charge", Budget, Charged, steps, limit,
            next > limit, CapacityDemandLifetime.Cumulative))
            throw MapMembershipWorkLimit.Refusal(Budget, next, limit);
        Charged = next;
    }
}
