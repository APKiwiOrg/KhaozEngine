using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Water;

public sealed class MapWaterNativeDependencyTraceTests
{
    [Fact]
    public void Native_dependency_cases_keep_shared_queries_and_consecutive_resolutions()
    {
        var rows = new StringBuilder();
        var payloads = new SortedDictionary<string, SortedDictionary<string, string>>(StringComparer.Ordinal);
        using var portal = MapWaterReferenceCases.All["patch-scopes-spared-by-sharing"]();
        Trace("patch-scopes", portal, MapSceneStatus.CompleteForScope);
        using var border = MapWaterReferenceCases.RepeatedBorder();
        Trace("returning-border", border, MapSceneStatus.CompleteForScope);
        Check("water-dependency-scenarios.tsv", rows.ToString());
        Check("water-dependency-files.json", JsonSerializer.Serialize(payloads) + "\n");

        void Trace(string label, WaterCase fixture, MapSceneStatus expectedStatus)
        {
            var limits = fixture.Preparing ?? new MapSceneLimits();
            var direct = new MapSceneAdmission(limits);
            var directDiagnostics = direct.ObserveAcquisition();
            int directResolutions = 0;
            directDiagnostics.Boundary = b =>
            {
                if (b is { Stage: MapAcquisitionStage.ResolverGeometry, Entering: true }) directResolutions++;
            };
            using var unshared = fixture.Compile(reuseDependencies: false, admission: direct);
            var admission = new MapSceneAdmission(limits);
            var diagnostics = admission.ObserveAcquisition();
            int resolved = 0;
            diagnostics.Boundary = b =>
            {
                if (b is { Stage: MapAcquisitionStage.ResolverGeometry, Entering: true }) resolved++;
            };
            using var actual = fixture.Compile(admission: admission);
            Assert.Equal(expectedStatus, actual.Status);
            if (label == "patch-scopes")
                Assert.Equal(nameof(MapSceneLimits.MaxPatchScopes), unshared.Capacity?.LimitName);
            else
            {
                Assert.Equal(3, MapWaterDependencyReuseTests.NativeReads(diagnostics));
                Assert.Equal(4, resolved);
            }

            var caseName = "packed-" + label;
            payloads.Add(caseName, AssetBytes(fixture));
            string rootText = DocumentText(fixture);
            var result = Assert.IsType<KhaozEngine.MapDoc.Water.MapScopedWaterResult>(actual.Water);
            Row(caseName, fixture.MinX, fixture.MinZ, fixture.MaxX, fixture.MaxZ, fixture.CellMetres,
                limits.MaxPatchScopes, rootText, actual.Status, unshared.Status, result.CandidateCells,
                result.AcquiredCells.Count, admission.PatchScopes, admission.PreparedFaces,
                admission.AdmittedResources.Count, MapWaterDependencyReuseTests.NativeReads(diagnostics), resolved,
                MapWaterDependencyReuseTests.NativeReads(directDiagnostics), directResolutions);
        }

        void Row(params object[] values) => rows.AppendJoin('\t',
            Array.ConvertAll(values, value => Convert.ToString(value, CultureInfo.InvariantCulture))).Append('\n');
    }

    internal static SortedDictionary<string, string> AssetBytes(WaterCase fixture)
    {
        var bundle = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var resource in fixture.World.Assets.CapturedResources)
            bundle[resource.Reference.Path] = Convert.ToHexString(
                fixture.World.Assets.BorrowVerifiedResourceBytes(resource.Reference.Id).Span).ToLowerInvariant();
        foreach (var root in fixture.World.Assets.Roots)
            bundle[root.Path] = Convert.ToHexString(
                fixture.World.Assets.BorrowVerifiedResourceBytes(root.Id).Span).ToLowerInvariant();
        return bundle;
    }

    internal static string DocumentText(WaterCase fixture)
    {
        using var document = JsonDocument.Parse(MapDocumentFile.SaveText(fixture.World.Document));
        return JsonSerializer.Serialize(document.RootElement);
    }

    static void Check(string name, string text)
    {
        if (Environment.GetEnvironmentVariable("KE_WATER_STORE_OUTPUT") is { } output)
            File.WriteAllText(Path.Combine(output, name), text);
        else
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name)).ReplaceLineEndings("\n"), text);
    }
}
