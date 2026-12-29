using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapSceneAcquisitionTraceTests
{
    [Fact]
    public void Shared_admission_keeps_work_and_retained_scenes_across_acquisitions()
    {
        string root = File.ReadLines(MapPageTrace.Fixture("effective-products.tsv"))
            .Single(line => line.StartsWith("partial-paint-product\t", StringComparison.Ordinal)).Split('\t')[2];
        string folder = Path.Combine(MapScenesStorage.Fixtures, "cave");
        var document = MapDocumentFile.ReadTextContents(root, new(), "shared scene admission");
        using var source = MapDocumentSource.FromDocument(document);
        var assets = MapAssetClosure.Load(source.Manifest.NativeAssets, new MapDirectoryAssetSource(folder));
        var capture = MapSceneSource.Capture(source, assets);
        var scene = Assert.IsType<MapSceneSource>(capture.Source);
        var first = Scope(40, 40, 41, 41);
        var second = Scope(-1, -1, 7, 7);
        var limits = new MapSceneLimits();

        var baseline = new MapSceneAdmission(limits);
        var initial = MapSceneAcquisition.Run(scene, first, baseline);
        Assert.True(initial.Scene is not null, string.Join(" | ", initial.Findings));
        var prefix = Count(baseline);
        var replacement = MapSceneAcquisition.Run(scene, second, baseline);
        Assert.True(replacement.Scene is not null, string.Join(" | ", replacement.Findings));
        Assert.True(baseline.PreparedFaces > prefix.Faces);
        Assert.True(baseline.AdmittedResources.Count > prefix.Resources);
        var both = Count(baseline);
        initial.Scene!.PreparationOwnership?.Dispose();
        replacement.Scene!.PreparationOwnership?.Dispose();

        var rows = new StringBuilder();
        Row(rows, "baseline-prefix", prefix.Scopes, prefix.Faces, prefix.Resources, prefix.Bytes);
        foreach (var item in Budgets(both))
        {
            foreach (var reduction in new[] { 0, 1 })
            {
                var allowance = item.Demand - reduction;
                var test = item.Apply(limits, allowance);
                var admission = new MapSceneAdmission(test);
                var a = MapSceneAcquisition.Run(scene, first, admission);
                Assert.NotNull(a.Scene);
                Result(rows, item.Field, allowance, 1, a, admission);
                using var admitted = admission.Enter();
                var b = a.Scene!.AcquireDependencies(second);
                try
                {
                    if (reduction == 0)
                        Assert.True(b.Scene is not null, string.Join(" | ", b.Findings));
                    else
                    {
                        Assert.Null(b.Scene);
                        Assert.Equal(new MapSceneCapacity(item.Field, item.Demand, allowance), b.Capacity);
                    }
                    Result(rows, item.Field, allowance, 2, b, admission);
                    if (b.Scene is not null)
                        a.Scene!.PreparationOwnership?.Dispose();
                    var c = MapSceneAcquisition.Run(scene, first, admission);
                    try { Result(rows, item.Field, allowance, 3, c, admission); }
                    finally { c.Scene?.PreparationOwnership?.Dispose(); }
                }
                finally
                {
                    a.Scene!.PreparationOwnership?.Dispose();
                    b.Scene?.PreparationOwnership?.Dispose();
                }
            }
        }
        Compare("scene-shared-admission.tsv", rows);
    }

    static void Result(StringBuilder rows, string field, long allowance, int step, MapScopedSceneResult result,
        MapSceneAdmission admission)
    {
        var now = Count(admission);
        Row(rows, field, allowance, step, result.Status, result.Capacity?.LimitName ?? "-",
            result.Capacity?.Requested.ToString(CultureInfo.InvariantCulture) ?? "-",
            result.Capacity?.Allowance.ToString(CultureInfo.InvariantCulture) ?? "-",
            now.Scopes, now.Faces, now.Resources, now.Bytes, admission.RetainedBytes, admission.WorkspaceBytes);
    }

    static (int Scopes, long Faces, int Resources, long Bytes) Count(MapSceneAdmission admission) =>
        (admission.PatchScopes, admission.PreparedFaces, admission.AdmittedResources.Count, admission.PeakBytes);

    static IEnumerable<(string Field, long Demand, Func<MapSceneLimits, long, MapSceneLimits> Apply)> Budgets(
        (int Scopes, long Faces, int Resources, long Bytes) counts)
    {
        yield return (nameof(MapSceneLimits.MaxPatchScopes), counts.Scopes, (limits, value) => limits with { MaxPatchScopes = checked((int)value) });
        yield return (nameof(MapSceneLimits.MaxPreparedFaces), counts.Faces, (limits, value) => limits with { MaxPreparedFaces = checked((int)value) });
        yield return (nameof(MapSceneLimits.MaxSelectedResources), counts.Resources, (limits, value) => limits with { MaxSelectedResources = checked((int)value) });
        yield return (nameof(MapSceneLimits.MaxPreparedBytes), counts.Bytes, (limits, value) => limits with { MaxPreparedBytes = value });
    }
}
