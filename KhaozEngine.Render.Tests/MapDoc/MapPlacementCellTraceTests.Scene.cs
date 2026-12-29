using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Terrain;
using KhaozEngine.Tests.MapDoc.Scene;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed partial class MapPlacementCellTraceTests
{
    [Fact]
    public void CompleteCellAcquisitionMatchesTheManagedRoofClosure()
    {
        var rows = new List<string> { "map\twindow\tx\tz\tcohort\tscope-limit\tstatus\titerations\tframe\tlocal\trequired\tpresent\trecords\tcapacity" };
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
                    rows.Add(FormattableString.Invariant($"{name}\t{(border ? "border" : "full")}\t{key.X}\t{key.Z}\t{key.Cohort}\t-\t{status}\t{answer}"));
                }
            }
        }
        AddPolicyChain(rows);
        Compare("placement-cell-scenes.tsv", rows);
    }

    static void AddPolicyChain(List<string> rows)
    {
        using var fixture = NativeSceneFixtures.PolicyChain();
        var document = fixture.Document;
        document.TileSize = 1;
        document.TerrainOverrides = new(1.0f / TerrainSculpt.TileSize);
        document.NativeAssets.Clear();
        if (Environment.GetEnvironmentVariable("KE_MAP_SPACES_UPDATE") is { } directory)
            MapDocumentFile.Save(document, Path.Combine(directory, "placement-cell-chain.json"));
        using var documents = MapDocumentSource.FromDocument(document);
        var source = MapScenesWindow.Open(documents, MapAssetClosure.Load(document.NativeAssets,
            new MapDirectoryAssetSource(AppContext.BaseDirectory)));
        var draw = new MapBox3(0, -64, 0, 1, 32, 1);
        var scope = MapScenesWindow.Full with { DrawBounds = draw, Surfaces = MapRoofPolicyAcquisition.Scope(draw, MapScenesWindow.Full.Surfaces.Limits) };
        var window = MapScenesWindow.Require("chain", source.Acquire(scope));
        using var release = window.PreparationOwnership;
        var key = new PropClusterKey("props", 0, 0, 0) { Cohort = 1 };
        int secondLimit = -1;
        var complete = Read(window, key, source, out string answer, onSecond: limit => secondLimit = limit);
        Assert.Equal(MapSceneStatus.CompleteForScope, complete);
        Assert.StartsWith("3\t", answer);
        Assert.True(secondLimit > 0);
        rows.Add(FormattableString.Invariant($"chain\tfull\t0\t0\t1\t-\t{complete}\t{answer}"));
        var refused = Read(window, key, source, out answer, secondLimit);
        Assert.Equal(MapSceneStatus.CapacityExceeded, refused);
        Assert.StartsWith("2\t", answer);
        rows.Add(FormattableString.Invariant($"chain\tfull\t0\t0\t1\t{secondLimit}\t{refused}\t{answer}"));
    }

    static MapSceneStatus Read(MapScopedScene window, PropClusterKey key, MapSceneSource source, out string answer,
        int? patchScopes = null, Action<int>? onSecond = null)
    {
        var admission = new MapSceneAdmission(patchScopes is null ? source.Data.Limits :
            source.Data.Limits with { MaxPatchScopes = patchScopes.Value });
        var diagnostics = admission.ObserveAcquisition();
        int attempts = 0;
        diagnostics.Boundary = boundary =>
        {
            if (boundary.Stage == MapAcquisitionStage.Policy && boundary.Entering && ++attempts == 2)
                onSecond?.Invoke(admission.PatchScopes);
        };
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
