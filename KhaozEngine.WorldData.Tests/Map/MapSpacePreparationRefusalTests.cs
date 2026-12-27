using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapSpacePreparationRefusalTests
{
    [Fact]
    public void PreparationPublishesTheSameRefusalAsNative()
    {
        (int Seed, string Fault)[] cases = [
            (0, "incomplete"), (1, "present-opening"), (2, "missing-space"), (3, "missing-storey"),
            (6, "wrong-parent"), (9, "prism-precision"), (12, "pair-capacity"),
        ];
        var rows = new List<string> { "case\tseed\tstatus" };
        foreach (var (seed, fault) in cases)
        {
            var view = MapPreparedSpaceFixture.Make(seed, fault).View;
            var empty = new MapSurfaceSet();
            var source = MapDocumentSurfaceSource.Capture(new MapDocument());
            var context = view.EffectiveContext ?? new MapEffectiveContext(empty, new Dictionary<string, MapEffectiveTransform>(), new string('0', 64));
            var product = new MapEffectiveResolutionProduct(context, source, [], [], null, new MapBuildingIntent(1, [], [], [], []),
                new Dictionary<string, MapExactPoint>(), new Dictionary<string, IReadOnlyList<MapExactPoint>>(),
                [], [], [], view.Scope.Limits);
            var scope = new MapSceneScope(view.Scope, new(0, 0, 0, 0, 0, 0), MapSceneChannels.All);
            var witness = new MapSceneWitness("", "", "", [], [], [], [], fault != "incomplete", false);
            var scene = new MapScopedScene(null!, scope, witness, product, view, null);
            var status = MapMembershipPreparation.Measure(scene, out var demand, out _);
            if (status == MapSceneStatus.CompleteForScope)
                status = MapMembershipPreflight.Check(scene, demand);
            Assert.NotEqual(MapSceneStatus.CompleteForScope, status);
            rows.Add(FormattableString.Invariant($"{fault}\t{seed}\t{status}"));
        }
        const string name = "space-prepared-refusals.tsv";
        string? update = Environment.GetEnvironmentVariable("KE_MAP_SPACES_UPDATE");
        if (update is not null)
            File.WriteAllText(Path.Combine(update, name), string.Join('\n', rows) + "\n");
        else
            Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", name)), rows);
    }
}
