using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Storage;

/// <summary>Engine-owned reservation set that can only grow during a live acquisition.</summary>
internal interface IMapAppendOnlyPatchReservations
{
    IReadOnlySet<MapPatchKey> Reservations { get; }
}

internal static class MapAcquisitionReservations
{
    internal static bool MatchesDelta(IMapSurfaceAcquisitionSession session, int count, MapPatchKey? added, MapAcquisitionWork? work)
    {
        if (work is { FullReservationChecksForTests: true } || session is not IMapAppendOnlyPatchReservations known)
            return false;
        var reservations = known.Reservations;
        // The sets matched at the previous check. Old keys cannot disappear, so only the new key can differ.
        if (reservations.Count != count || added is { } key && !reservations.Contains(key)) return false;
        if (added is { } addedKey) MapAcquiredFacts.ValidateKey(addedKey);
        return true;
    }

    internal static MapPatchKey[] Copy(IMapSurfaceAcquisitionSession session, MapAcquisitionWork? work)
    {
        var keys = session.ReservedPatchKeys.ToArray();
        if (work is not null) work.ReservationKeysCopied += keys.Length;
        if (Scene.MapSceneAdmission.Current?.AcquisitionDiagnostics is { } diagnostics)
            diagnostics.ReservationKeysCopied += keys.Length;
        return keys;
    }
}
