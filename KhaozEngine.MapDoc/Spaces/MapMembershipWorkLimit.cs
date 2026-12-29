using System;
using KhaozEngine.MapDoc.Storage;

namespace KhaozEngine.MapDoc.Spaces;

internal static class MapMembershipWorkLimit
{
    internal const int Rooms = 256;
    internal const string RoomsBudget = "MaxMembershipRooms";
    internal const int Parts = 4096;
    internal const string PartsBudget = "MaxMembershipParts";
    internal const int CellTests = 8_388_608;
    internal const string CellTestsBudget = "MaxMembershipCellTests";

    internal static void ChargeCellTest(ref long tested)
    {
        if (++tested > CellTests) throw Refusal(CellTestsBudget, tested, CellTests);
    }

    internal static void CheckPart(int existing)
    {
        if (existing >= Parts) throw Refusal(PartsBudget, (long)existing + 1, Parts);
    }

    internal static MapDocumentFinding? PrismRefusal(int prisms, long corners, MapQueryLimits limits)
    {
        if (prisms > Rooms) return Finding(RoomsBudget, prisms, Rooms);
        if (corners > limits.MaxInspectedFaces) return Finding("MaxInspectedFaces", corners, limits.MaxInspectedFaces);
        return null;
    }

    static MapDocumentFinding Finding(string budget, long actual, long limit) =>
        new(MapDocumentRefusal.WorkCapacityExceeded, FormattableString.Invariant($"capacity exceeded: {budget} ({actual} > {limit})"))
        { Budget = budget, ActualCount = actual, Limit = limit };

    internal static MapDocumentException Refusal(string budget, long actual, long limit) =>
        new(MapDocumentRefusal.WorkCapacityExceeded, FormattableString.Invariant($"capacity exceeded: {budget} ({actual} > {limit})"))
        { Budget = budget, ActualCount = actual, Limit = limit };
}
