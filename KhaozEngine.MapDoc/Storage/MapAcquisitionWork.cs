namespace KhaozEngine.MapDoc.Storage;

/// <summary>Observations, and the full walk that tests compare with. Acquisition authority stays in the request and producer session.</summary>
internal sealed class MapAcquisitionWork
{
    internal long LargestBoundSlotRange;
    internal long BoundSlotVisits;
    internal long FootprintCellVisits;
    internal long ReservationKeysCopied;
    internal bool FullReservationChecksForTests { get; init; }
    /// <summary>Walks every footprint cell, the reference answer for the near range.</summary>
    internal bool EveryFootprintCellForTests { get; init; }
}
