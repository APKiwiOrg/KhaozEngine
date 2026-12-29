using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapWaterConnectivityTraceTests
{
    const string FileName = "water-connectivity.tsv";

    [Fact]
    public void Hydraulic_connectivity_preserves_aperture_order_and_exact_bottom()
    {
        var rows = new StringBuilder();
        Add("lower-than-level", -99, false, false, false);
        Add("at-level", -100, false, false, false);
        Add("alias-owner", -99, true, false, false);
        Add("missing-aperture", -99, false, true, false);
        Add("open-cave-top", -99, false, false, true);
        Add("first-aperture-by-id", -99, false, false, false, order: true);
        var floor = new MapPatchKey("floor", 0, 0);
        AddCover("covered-floor", new("sea", floor));
        AddCover("covered-no-floor", new("sink", floor));
        AddCover("covered-alias", new("sea-alias", floor));
        AddCover("covered-other-kind", new("sea-footprint", floor));
        AddCover("covered-missing", new("lost", floor));
        AddCover("covered-unloaded", new("lost", floor with { SlotX = 5 }));
        string actual = rows.ToString();
        if (Environment.GetEnvironmentVariable("KE_WATER_CONNECTIVITY_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, FileName), actual);
        else
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", FileName)), actual);

        void AddCover(string name, MapRecordRef cover)
        {
            var view = View(false, false, false);
            var frame = view.Surfaces[0].Frame;
            var doc = new MapWaterDomainDoc(frame, [new(0, 0, 1, 1)], []);
            var body = new MapWaterBodyDoc("basin", -0.99f, "water", "water", doc, [cover]);
            var domain = MapWaterDomain.Compile(doc);
            var meter = new MapWaterWorkMeter(new());
            MapWaterConnectivity? graph = null;
            var prepared = new MapWaterContainment.Prepared(new(-99, 100), domain, Footprints, meter.Pairs, new HashSet<MapPatchKey>());
            var report = MapWaterContainment.ValidateBody(view, body, prepared, ref graph);
            rows.Append(name).Append('\t').Append(report.Complete ? '1' : '0').Append('\t');
            rows.Append(report.Findings.Count == 0 ? "-" : string.Join(",", report.Findings.Select(f => $"{(int)f.Reason}"))).Append('\t');
            rows.Append(meter.Work.FootprintCells).Append('\t').Append(meter.Work.PairChecks).Append('\n');

            IReadOnlyList<MapWaterFootprintRect> Footprints(string space, out bool complete) =>
                MapWaterFootprints.Of(view, space, domain.Min, domain.Max, out complete, out _, out _, meter);
        }

        void Add(string name, int cm, bool alias, bool unavailable, bool cave, bool order = false)
        {
            var view = View(alias, unavailable, cave, order);
            var graph = new MapWaterConnectivity(view);
            var details = new List<string>();
            var findings = new List<MapDocumentFinding>();
            var patches = new HashSet<MapPatchKey>();
            var sources = new HashSet<MapRecordRef>();
            string? unknown = graph.Join("basin", new(cm, 100), ["sea", "sink"], details, findings, out bool connected,
                out var first, patches, sources);
            rows.Append(name).Append('\t').Append(connected ? '1' : '0').Append('\t');
            rows.Append(first is null ? "-" : ((int)first.Reason).ToString()).Append('\t');
            rows.Append(findings.Count == 0 ? "-" : string.Join(",", findings.Select(f => $"{(int)f.Reason}"))).Append('\t');
            rows.Append(unknown is null ? '0' : '1').Append('\t');
            rows.Append(patches.Count).Append('\t').Append(sources.Count).Append('\t');
            rows.Append(unknown ?? details.FirstOrDefault() ?? "-").Append('\n');
        }
    }

    static MapScopedSurfaces View(bool alias, bool unavailable, bool cave, bool order = false)
    {
        var key = new MapPatchKey("floor", 0, 0);
        var set = new MapSurfaceSet();
        var frame = MapLatticeFrame.ImportedMetreCentimetre with { RowDirection = MapRowDirection.PositiveZ };
        set.Refs.Add(new("floor", frame, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, new string('b', 64)));
        var patch = new MapSurfacePatch { Key = key, Width = 1, Depth = 1, Heights = new int[4], Cells = new MapSurfaceCell[1], Presence = [1] };
        var sea = new MapRecordRef("sea", key);
        var sink = new MapRecordRef("sink", key);
        var source = new MapRecordRef("sea-alias", key);
        var lower = new MapRecordRef("lower", key);
        var a = new MapLatticeVertex("floor", MapLatticeAddress.Corner(0, 0));
        var b = new MapLatticeVertex("floor", MapLatticeAddress.Corner(1, 0));
        patch.Records.Add(new MapSpaceDoc("sea", MapSpaceKind.Exterior, null, null, [], [], [], []));
        patch.Records.Add(new MapSpaceDoc("sea-alias", MapSpaceKind.Exterior, null, sea, [], [], [], []));
        patch.Records.Add(new MapSpaceDoc("sink", cave ? MapSpaceKind.Cave : MapSpaceKind.Exterior, null, null, [], [], [], []));
        if (!unavailable)
            patch.Records.Add(new MapBoundaryChain("lower", MapChainKind.Authored, null, [new(a, -100), new(b, -50)]));
        patch.Records.Add(new MapSpaceFootprint("sea-footprint", sea, key, [0],
            new(MapBoundKind.SupportFloor, "floor", null), new(MapBoundKind.OpenTop, null, null)));
        if (order)
        {
            var later = key with { SlotX = 1 };
            var second = new MapSurfacePatch { Key = later, Width = 1, Depth = 1, Heights = new int[4], Cells = new MapSurfaceCell[1], Presence = [1] };
            patch.Records.Add(new MapCavePortal("z-aperture", sea, sink, [a, b], new("lost-z", key), null));
            second.Records.Add(new MapCavePortal("a-aperture", sea, sink, [a, b], new("lost-a", later), null));
            set.Patches.Add(later, second);
        }
        else
            patch.Records.Add(new MapCavePortal("aperture", alias ? source : sea, sink, [a, b], lower, null));
        set.Patches.Add(key, patch);
        return MapScopedSurfaces.CompleteView(set);
    }
}
