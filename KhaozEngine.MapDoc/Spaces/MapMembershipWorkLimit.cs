using System;

namespace KhaozEngine.MapDoc.Spaces;

internal static class MapMembershipWorkLimit
{
    internal const int Parts = 4096;
    internal const string PartsBudget = "MaxMembershipParts";

    internal static void CheckPart(int existing)
    {
        if (existing >= Parts) throw Refusal(PartsBudget, (long)existing + 1, Parts);
    }

    internal static MapDocumentException Refusal(string budget, long actual, long limit) =>
        new(MapDocumentRefusal.WorkCapacityExceeded, FormattableString.Invariant($"capacity exceeded: {budget} ({actual} > {limit})"))
        { Budget = budget, ActualCount = actual, Limit = limit };
}
