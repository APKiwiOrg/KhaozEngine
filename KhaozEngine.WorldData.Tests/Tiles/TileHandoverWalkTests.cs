using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileHandoverWalkTests
{
    [NativeTheory]
    [InlineData(106)]
    [InlineData(2209)]
    public void ADeltaReconstructsTheWholeVersionAcrossWritesDeparturesAndRefusedCalls(int seed)
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        RegionCoord[] coords = [.. Enumerable.Range(0, 5).Select(i => new RegionCoord(i, -1))];
        var original = new TileWorldDocument { Id = "walk", PlaneCount = 1 };
        foreach (var key in coords) original.GetOrCreateRegion(key);
        TileWorldFile.Save(original, files.Directory);

        var source = TileWorldSource.Open(files.Directory);
        var doc = source.Document;
        var model = new Image();
        var disk = coords.ToDictionary(key => key, _ => default(Body));
        foreach (var key in coords) model.Known.Add(key, Hash(key));
        TileVersion? basis = null;
        TileVersion? shown = null;
        var previous = new Image();
        var shownImage = new Image();
        var writer = new TileRowWriter();
        var random = new Random(seed);
        int loads = 0, unloads = 0, removals = 0, writes = 0, abandoned = 0;

        for (int step = 0; step < 160; step++)
        {
            RegionCoord key = coords[random.Next(coords.Length)];
            switch (random.Next(8))
            {
                case 0 when model.Known.Remove(key):
                    Assert.NotNull(source.EnsureLoaded(key));
                    model.Resident.Add(key, disk[key]);
                    model.Order.Add(key);
                    loads++;
                    break;
                case 1 when model.Resident.ContainsKey(key):
                    Save();
                    Assert.True(source.Unload(key));
                    model.Resident.Remove(key);
                    model.Order.Remove(key);
                    model.Known.Add(key, Hash(key));
                    unloads++;
                    break;
                case 2 when model.Resident.Remove(key) || model.Known.Remove(key):
                    Assert.True(doc.DeleteRegion(key));
                    model.Order.Remove(key);
                    disk.Remove(key);
                    removals++;
                    break;
                case 3 when !model.Resident.ContainsKey(key) && !model.Known.ContainsKey(key):
                    doc.GetOrCreateRegion(key);
                    model.Resident.Add(key, default);
                    model.Order.Add(key);
                    break;
                case 4:
                case 5:
                    if (model.Resident.TryGetValue(key, out Body old))
                    {
                        model.Resident[key] = Write(key, old, step);
                        writes++;
                    }
                    break;
                case 6:
                    doc.DisplayName = model.Header = $"walk {step}";
                    break;
            }

            if (step % 3 != 0) continue;
            var change = doc.Collect(basis, shown, writer);
            Assert.Equal(doc.Now, change.At);
            var rebuilt = previous.Apply(change, doc.DisplayName);
            Check(rebuilt);

            // Four calls: one that C++ refuses, one that stays hidden, one that is forgotten with it, one that is shown.
            int turn = step / 3 % 4;
            if (turn == 0) continue;
            if (turn == 2)
            {
                if (basis!.At > (shown?.At ?? 0)) abandoned++;
                basis = shown;
                previous = shownImage;
                Check(previous.Apply(doc.Collect(basis, shown, writer), doc.DisplayName));
                continue;
            }
            basis = new TileVersion(change.At);
            previous = rebuilt;
            if (turn != 3) continue;
            shown = basis;
            shownImage = rebuilt;
            TileNativeWorld.Of(doc).Publish();
        }

        Assert.True(loads > 0 && unloads > 0 && removals > 0 && writes > 0 && abandoned > 0);

        void Check(Image rebuilt)
        {
            Assert.Equal(model.Order, rebuilt.Order);
            Assert.Equal(model.Header, rebuilt.Header);
            foreach (var coord in coords)
            {
                CheckRow(model.Resident, rebuilt.Resident, coord);
                CheckRow(model.Known, rebuilt.Known, coord);
            }
        }

        void Save()
        {
            TileWorldFile.Save(doc, files.Directory);
            foreach (var (key, body) in model.Resident) disk[key] = body;
        }

        string Hash(RegionCoord key) => TileWorldHash.OfRegionBytes(File.ReadAllBytes(TileWorldFile.RegionPath(files.Directory, key)));

        Body Write(RegionCoord key, Body body, int step)
        {
            var region = doc.GetRegion(key)!;
            ushort underlay = (ushort)(step + 1);
            if (step % 3 == 0)
            {
                doc.SetUnderlay(key.OriginX, key.OriginZ, 0, underlay);
                return body with { Underlay = underlay };
            }
            region.Dirty = true;
            if (step % 3 == 1)
            {
                if (body.Rotation is null)
                    region.Objects.Add(new TileObject { Id = key.Rx + 1, X = key.OriginX, Z = key.OriginZ, ArchetypeId = "tree", Rotation = step % 4 });
                else if (step % 2 == 0) region.Objects[0].Rotation = step % 4;
                else region.Objects.Clear();
                return body with { Rotation = body.Rotation is null || step % 2 == 0 ? step % 4 : null };
            }
            string name = $"marker-{key.Rx}-{step}";
            if (body.Marker is null) region.Markers.Add(new TileMarker { Name = name, X = key.OriginX, Z = key.OriginZ });
            else if (step % 2 == 0) region.Markers[0].Name = name;
            else region.Markers.Clear();
            return body with { Marker = body.Marker is null || step % 2 == 0 ? name : null };
        }
    }

    private static void CheckRow<T>(Dictionary<RegionCoord, T> model, Dictionary<RegionCoord, T> rebuilt, RegionCoord key)
    {
        Assert.Equal(model.TryGetValue(key, out T? expected), rebuilt.TryGetValue(key, out T? actual));
        Assert.Equal(expected, actual);
    }

    private readonly record struct Body(ushort Underlay, int? Rotation, string? Marker)
    {
        internal static unsafe Body Read(TileHandedRegion row)
        {
            var underlay = row.Layers.Span[1];
            ushort value = underlay is null ? (ushort)0 : *(ushort*)underlay.Data;
            int? rotation = row.Objects is { } objects ? TilePackedRowReader.Object(objects, 0).Rotation : null;
            string? marker = row.Markers is { } markers ? TilePackedRowReader.Marker(markers, 0).Name : null;
            GC.KeepAlive(underlay);
            return new(value, rotation, marker);
        }
    }

    private sealed class Image
    {
        internal string Header = "";
        internal List<RegionCoord> Order = [];
        internal Dictionary<RegionCoord, Body> Resident = [];
        internal Dictionary<RegionCoord, string> Known = [];

        internal Image Apply(TileHandover handover, string header)
        {
            var next = new Image
            {
                Header = (handover.Parts & 1) != 0 ? header : Header,
                Order = [.. Order],
                Resident = new(Resident),
                Known = new(Known),
            };
            foreach (var (key, departure) in handover.Departed)
            {
                next.Order.Remove(key);
                next.Resident.Remove(key);
                if (departure.Known) next.Known[key] = departure.FileHash!;
                else next.Known.Remove(key);
            }
            foreach (var row in handover.Loaded)
            {
                var key = row.Region.Coord;
                next.Known.Remove(key);
                if (row.Arrived)
                {
                    next.Order.Remove(key);
                    next.Order.Add(key);
                }
                next.Resident[key] = Body.Read(row);
            }
            return next;
        }
    }
}
