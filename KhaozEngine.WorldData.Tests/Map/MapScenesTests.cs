using System;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.Native;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.WorldData.MapScenes;

public sealed class MapScenesTests(ITestOutputHelper output)
{
    [NativeFact]
    public void AnswersMatchTheRecordedOracle()
    {
        string? renew = Environment.GetEnvironmentVariable("KE_MAP_SCENES_RENEW");
        string? print = Environment.GetEnvironmentVariable("KE_MAP_SCENES_PRINT");
        if (renew is not null) MapScenesStorage.Renew(renew);
        string root = renew ?? MapScenesStorage.Fixtures;
        string[] expected = File.ReadLines(Path.Combine(root, MapScenesStorage.Answers))
            .Where(line => !line.StartsWith('#')).ToArray();
        Assert.Equal(expected, MapScenesStorage.Parts(root).Select(row =>
        {
            if (print == $"{row.Map}|{row.Part.Product}|{row.Part.Part}") output.WriteLine(row.Part.Rows ?? row.Part.Value);
            return row.Part.Record(row.Map);
        }));
    }

    [NativeFact]
    public void MemoryWholeFileAndPagedDirectoryGiveTheSameAnswers()
    {
        foreach (string name in MapScenesBuilder.Names)
        {
            string directory = Path.Combine(MapScenesStorage.Fixtures, name);
            var (memory, memoryAssets, _) = MapScenesBuilder.Build(name);
            using var memorySource = MapDocumentSource.FromDocument(memory);
            var expected = MapScenesOracle.Measure(name, memory, memoryAssets, memorySource).Select(part => part.Record(name)).ToArray();

            MapDocument single = MapDocumentFile.Load(Path.Combine(directory, MapScenesStorage.Monolithic));
            using var singleSource = MapDocumentSource.FromDocument(single);
            var actual = MapScenesOracle.Measure(name, single, MapScenesStorage.ReadAssets(directory, single), singleSource);
            Assert.Equal(expected, actual.Select(part => part.Record(name)));
            Assert.Equal(expected, MapScenesOracle.Stored(name, directory).Select(part => part.Record(name)));
        }
    }

    [NativeFact]
    public void PublicFilesMatchTheBuilderByteForByte()
    {
        DirectoryInfo temporary = Directory.CreateTempSubdirectory("map-scenes-files-");
        try
        {
            foreach (string name in MapScenesBuilder.Names)
            {
                var (document, assets, source) = MapScenesBuilder.Build(name);
                MapScenesStorage.Write(Path.Combine(temporary.FullName, name), document, assets, source);
            }
            MapScenesRefusals.Write(temporary.FullName);
            string[] files = MapScenesStorage.Files(MapScenesStorage.Fixtures);
            string[] expected = files.Where(path => path is not (MapScenesStorage.Answers or "render-answers.tsv")).ToArray();
            Assert.Equal(expected, MapScenesStorage.Files(temporary.FullName));
            foreach (string path in expected)
            {
                byte[] saved = File.ReadAllBytes(Path.Combine(MapScenesStorage.Fixtures, path));
                byte[] rebuilt = File.ReadAllBytes(Path.Combine(temporary.FullName, path));
                Assert.True(saved.AsSpan().SequenceEqual(rebuilt), $"Public fixture changed at {path}.");
            }
            long bytes = files.Sum(path => new FileInfo(Path.Combine(MapScenesStorage.Fixtures, path)).Length);
            Assert.True(bytes < 600_000, $"Public fixture files total {bytes} bytes.");
        }
        finally { temporary.Delete(recursive: true); }
    }

    /// <summary>The ground of the yard ends at x = 40. A view of the whole map without a window refuses such points, as documented, so it is not the measure here.</summary>
    [Fact]
    public void PastTheGround_ASmallWindowAnswersLikeTheWholeMapAsOneWindow()
    {
        var (document, assets, _) = MapScenesBuilder.Build("yard");
        var source = MapScenesWindow.Open(MapDocumentSource.FromDocument(document), assets);
        MapSpaceMembership Window(MapSceneScope scope) => new(MapScenesWindow.Require("yard", source.Acquire(scope)).SurfaceView);
        var whole = Window(MapScenesWindow.Whole("yard"));
        foreach (float x in new[] { 44, 45.5f, 52, 60, 66 })
            foreach (float z in new[] { -30, -20, -18.5f, -14 })
            {
                var point = new MapExactPoint(MapExactValue.FromSingle(x), MapExactValue.FromSingle(.5f), MapExactValue.FromSingle(z));
                var near = Window(MapScenesWindow.Create(x - .5f, z - .5f, x + .5f, z + .5f)).QueryExact(point);
                Assert.Equal((MapMembershipStatus.Outside, MapMembershipStatus.Outside), (whole.QueryExact(point).Status, near.Status));
            }
    }
}
