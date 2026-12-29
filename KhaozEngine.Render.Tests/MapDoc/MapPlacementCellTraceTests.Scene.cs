using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Terrain;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed partial class MapPlacementCellTraceTests
{
    [Fact]
    public void CompleteCellAcquisitionMatchesTheManagedRoofClosure()
    {
        var rows = new List<string> { "map\twindow\tx\tz\tcohort\tstatus\titerations\tframe\tlocal\trequired\tpresent\trecords\tcapacity" };
        foreach (string name in new[] { "rooms", "cave" })
        {
            string folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", "maps", name);
            var doc = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
            var assets = MapAssetClosure.Load(doc.NativeAssets, new MapDirectoryAssetSource(folder));
            using var documents = MapDocumentSource.OpenTiled(Path.Combine(folder, "tiled"), new() { VerifyTileHashes = true });
            var source = MapScenesWindow.Open(documents, assets);
            foreach (bool border in new[] { false, true })
            {
                var scope = border ? MapScenesWindow.Border(name) : MapScenesWindow.Full;
                var window = MapScenesWindow.Require(name, source.Acquire(scope));
                using var releaseWindow = window.PreparationOwnership;
                foreach (var key in new PropClusterKey[] { new("props", 0, 0, 0), new("props", 0, 0, 0) { Cohort = 1 },
                    new("props", -1, -1, 0) { Cohort = 1 } })
                {
                    var status = Read(window, key, source, out var answer);
                    rows.Add(FormattableString.Invariant($"{name}\t{(border ? "border" : "full")}\t{key.X}\t{key.Z}\t{key.Cohort}\t{status}\t{answer}"));
                }
            }
        }
        Compare("placement-cell-scenes.tsv", rows);
    }

    static MapSceneStatus Read(MapScopedScene window, PropClusterKey key, MapSceneSource source, out string answer)
    {
        var admission = new MapSceneAdmission(source.Data.Limits);
        var diagnostics = admission.ObserveAcquisition();
        using var active = admission.Enter();
        var bounds = MapPlacementCells.Coverage(key, source.Data.TileSize);
        var taken = window.AcquireDependencies(window.Scope with
        {
            DrawBounds = bounds,
            Surfaces = key.Cohort == 1 ? MapRoofPolicyAcquisition.Scope(bounds, window.Scope.Surfaces.Limits) : window.Scope.Surfaces,
            Channels = MapSceneChannels.Placements | MapSceneChannels.Annotations | (key.Cohort == 1 ? MapSceneChannels.Rooms : 0),
            MotionPaddingMetres = 0
        });
        answer = Refused(taken.Capacity);
        if (taken.Scene is not { } initial)
            return taken.Status;
        using var releaseInitial = initial.PreparationOwnership;
        MapScopedScene cell;
        try { cell = key.Cohort == 1 ? MapRoofPolicyAcquisition.Complete(initial) : initial; }
        catch (MapSceneSourceException error)
        {
            answer = Refused(error.Capacity);
            return error.Status;
        }
        using var releaseFinal = ReferenceEquals(cell, initial) ? null : cell.PreparationOwnership;
        var scope = cell.Scope.Surfaces;
        string required = Keys(cell.Witness.Required), present = Keys(cell.Witness.Present);
        string records = string.Join(',', cell.SurfaceView.Witness.Records.Select(r => r.Id));
        answer = FormattableString.Invariant($"{Queries()}\t{scope.Frame.X},{scope.Frame.Z}\t{Bits(scope.LocalMin.X)},{Bits(scope.LocalMin.Y)},{Bits(scope.LocalMax.X)},{Bits(scope.LocalMax.Y)}\t{required}\t{present}\t{records}\t-");
        return cell.Witness.WholeWorldComplete ? MapSceneStatus.WholeWorldComplete : MapSceneStatus.CompleteForScope;

        long Queries() => diagnostics.Callers.TryGetValue(MapAcquisitionCaller.PolicyReacquisition, out var use) ? use.Scenes : 0;
        string Refused(MapSceneCapacity? refusal) => FormattableString.Invariant($"{Queries()}\t-\t-\t-\t-\t-\t") +
            (refusal is null ? "-" : FormattableString.Invariant($"{refusal.LimitName},{refusal.Requested},{refusal.Allowance}"));
    }

    static string Keys(IReadOnlyList<MapSceneResourceKey> rows) => string.Join(',', rows.Select(k => k.Kind + "/" + k.Id));
    static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);
}
