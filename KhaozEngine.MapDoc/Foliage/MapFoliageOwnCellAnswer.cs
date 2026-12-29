namespace KhaozEngine.MapDoc.Foliage;

/// <summary>A cell's centre mask outcome and the transient admission it used.</summary>
internal readonly record struct MapFoliageOwnCellAnswer(string? Space, long Admission, long Evictions, long Workspace,
    MapFoliageStatus Status, MapFoliageReason Outcome)
{
    readonly bool _present = true;

    internal bool Matches(string? space, long admission, long evictions) =>
        _present && Space == space && Admission == admission && Evictions == evictions;

    internal MapFoliageReason Reason(MapFoliageWork work) => Status == MapFoliageStatus.Complete
        ? Outcome
        : throw new MapFoliageRefusal(Status, work, "cell clearance refused");
}
