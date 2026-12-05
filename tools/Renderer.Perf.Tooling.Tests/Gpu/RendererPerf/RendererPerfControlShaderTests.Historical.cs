using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

public sealed partial class RendererPerfControlShaderTests
{
    [Theory]
    [InlineData("linux-vulkan-full-linux")]
    [InlineData("windows-d3d11-full-windows")]
    [InlineData("linux-vulkan-full-linux-t4-baseline")]
    [InlineData("windows-d3d11-full-windows-t4-baseline")]
    public void Published_authorizations_verify_the_recorded_control_work(string summary)
    {
        string path = Path.Combine(RendererPerfRepositoryPaths.Root, "docs", "performance", "renderer", summary + ".md");
        using var provenance = JsonDocument.Parse(File.ReadLines(path).Single(line => line.StartsWith('{')));
        var root = provenance.RootElement;
        var manifest = root.GetProperty("manifest").Deserialize<RendererPerfManifest>(RendererPerfManifest.JsonOptions)!;
        var identity = root.GetProperty("identity").Deserialize<RendererPerfRunIdentity>(RendererPerfManifest.JsonOptions)!;
        var sidecars = root.GetProperty("sidecars").Deserialize<RendererPerfExpectedSidecar[]>(RendererPerfManifest.JsonOptions)!;
        var report = RendererPerfAnalysisFixture.Report() with { Manifest = manifest, Identity = identity, Sidecars = [.. sidecars] };
        using var stream = RendererPerfToolPrograms.OpenResource("controls.published-authority.zip");
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        using var blob = archive.GetEntry(manifest.UnitId + ".json")!.Open();
        using var bytes = new MemoryStream();
        blob.CopyTo(bytes);
        var expected = Assert.Single(sidecars, row => row.Path == "manifest.json");
        byte[] authority = bytes.ToArray();
        Assert.Equal(identity.ManifestSha256, RendererPerfRecipe.Hash(authority));
        RendererPerfArtifactProducers.Verify(expected, authority, report);
        byte[] corpus = RendererPerfHistoricalControls.Read("control-corpus.json");
        byte[] definitions = RendererPerfHistoricalControls.Read("controls.json");
        VerifySidecar("control-corpus.json", corpus);
        VerifySidecar("control-definitions.json", definitions);

        string changedHash = new('f', 64);
        var altered = manifest with
        {
            Controls = manifest.Controls.SetItem(0, manifest.Controls[0] with { WorkSha256 = changedHash })
        };
        var changedDefinitions = RendererPerfManifest.ReadJson<RendererPerfControlFacts[]>(definitions, 65536);
        changedDefinitions[0] = changedDefinitions[0] with { WorkSha256 = changedHash };
        byte[] changedBytes = JsonSerializer.SerializeToUtf8Bytes(changedDefinitions, RendererPerfManifest.JsonOptions);
        var changedSidecar = Assert.Single(sidecars, row => row.Path == "control-definitions.json") with
        {
            ByteLength = changedBytes.Length,
            Sha256 = RendererPerfRecipe.Hash(changedBytes)
        };
        Assert.Throws<InvalidOperationException>(() => RendererPerfArtifactProducers.Verify(
            changedSidecar, changedBytes, report with { Manifest = altered }));

        void VerifySidecar(string name, byte[] data)
        {
            var row = Assert.Single(sidecars, row => row.Path == name);
            Assert.Equal(row.Sha256, RendererPerfRecipe.Hash(data));
            RendererPerfArtifactProducers.Verify(row, data, report);
        }
    }

    [Fact]
    public void Frozen_stage_bytes_match_the_published_control_corpus()
    {
        var corpus = RendererPerfManifest.ReadJson<RendererPerfControlShaderArtifact[]>(
            RendererPerfHistoricalControls.Read("control-corpus.json"), 65536);
        foreach (var row in corpus)
        {
            string[] names = row.LocalX > 0 ? [row.Name] : ["fullscreen.vert", row.Name + ".frag"];
            Assert.Equal(row.SourceSha256, Hash(names, "glsl", ReadSource));
            Assert.Equal(row.SpirvSha256, Hash(names, "spv", RendererPerfHistoricalControls.Read));
            Assert.Equal(row.HlslSha256, Hash(names, "hlsl", RendererPerfHistoricalControls.Read));
            Assert.Equal(row.MslSha256, Hash(names, "msl", RendererPerfHistoricalControls.Read));
        }

        static string Hash(string[] names, string extension, Func<string, byte[]> read)
            => RendererPerfRecipe.Hash(names.SelectMany(name => read(name + "." + extension)).ToArray());

        static byte[] ReadSource(string name)
        {
            using var stream = RendererPerfToolPrograms.OpenResource("controls." + name);
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }
    }

    [Fact]
    public void Published_control_series_cannot_compare_with_live_bundle_work()
    {
        string path = Path.Combine(RendererPerfRepositoryPaths.Root, "docs", "performance", "renderer",
            "linux-vulkan-full-linux-t4-baseline.md");
        using var provenance = JsonDocument.Parse(File.ReadLines(path).Single(line => line.StartsWith('{')));
        var historical = provenance.RootElement.GetProperty("manifest").Deserialize<RendererPerfManifest>(RendererPerfManifest.JsonOptions)!;
        var template = RendererPerfAnalysisFixture.Report();

        RendererPerfReport WithControlHashes(Func<int, string> hash)
        {
            var controls = template.Manifest.Controls.Select(c => c with { WorkSha256 = hash(c.Id) }).ToArray();
            return template with
            {
                Manifest = template.Manifest with { Controls = [.. controls] },
                Controls = [.. template.Controls.Select((report, index) => report with { Control = controls[index] })]
            };
        }

        var baseline = WithControlHashes(id => historical.Controls.Single(control => control.Id == id).WorkSha256);
        var current = WithControlHashes(id => RendererPerfControls.Definition(id).WorkSha256);
        var comparison = RendererPerfComparison.CompareRaw(baseline, current, null, null);
        Assert.False(comparison.Compatible);
        Assert.Contains(comparison.Differences, change => change.Incompatible && change.Path == "manifest.controls[0].workSha256");
    }
}
