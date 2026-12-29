using System;
using System.Runtime.CompilerServices;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Spaces;

internal static class MapMembershipPreparationRecords
{
    [InlineArray(MapMembershipWorkLimit.Rooms)]
    struct OwnerSlots
    {
        string? _first;
    }

    internal static string? ScaleParts(MapScopedSurfaces view, int prismCount, ref long parts)
    {
        OwnerSlots slots = default;
        Span<string?> owners = slots;
        owners = owners[..prismCount];
        int count = 0;
        var references = view.Witness.Records;
        for (int i = 0; i < references.Count; i++)
        {
            if (!view.TryRecord(references[i], out var record, out _, borrow: true) || record is not MapPrismDomain prism) continue;
            if (prism.PayloadVersion != 1 || !float.IsFinite(prism.LowerY) || !float.IsFinite(prism.UpperY) ||
                prism.LowerY >= prism.UpperY) return "Invalid prepared prism payload.";
            string? owner = Owner(view, prism.Space);
            if (owner is null) return "Invalid prepared prism owner.";
            owners[count++] = owner;
        }

        owners.Sort(static (left, right) => string.CompareOrdinal(left, right));
        for (int first = 0; first < owners.Length;)
        {
            int end = first + 1;
            while (end < owners.Length && owners[first] == owners[end]) end++;
            int ways = end - first;
            // Aliased prisms multiply the possible parent paths once for each distinct owner.
            if (ways > 1) parts = Math.Min(parts * ways, MapMembershipWorkLimit.Parts);
            first = end;
        }
        return null;
    }

    static string? Owner(MapScopedSurfaces view, MapRecordRef reference)
    {
        for (int remaining = view.Witness.Records.Count; remaining > 0; remaining--)
        {
            MapMembershipPreparation.CountParentProbe();
            if (!view.TryRecord(reference, out var record, out _, borrow: true) || record is not MapSpaceDoc space)
                return null;
            if (space.AliasOf is not { } next) return space.Id;
            reference = next;
        }
        return null;
    }
}
