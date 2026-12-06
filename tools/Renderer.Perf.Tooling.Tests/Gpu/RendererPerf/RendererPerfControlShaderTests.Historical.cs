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
        byte[] authority = ReadAuthority(manifest.UnitId);
        var expected = Assert.Single(sidecars, row => row.Path == "manifest.json");
        Assert.Equal(identity.ManifestSha256, RendererPerfRecipe.Hash(authority));
        RendererPerfArtifactProducers.Verify(expected, authority, report);
        byte[] corpus = RendererPerfHistoricalControls.Read("control-corpus.json");
        byte[] definitions = RendererPerfHistoricalControls.Read("controls.json");
        VerifySidecar("control-corpus.json", corpus);
        VerifySidecar("control-definitions.json", definitions);

        void VerifySidecar(string name, byte[] data)
        {
            var row = Assert.Single(sidecars, row => row.Path == name);
            Assert.Equal(row.Sha256, RendererPerfRecipe.Hash(data));
            RendererPerfArtifactProducers.Verify(row, data, report);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Historical_directory_checks_control_work_and_below_resolution_samples(bool substitute)
    {
        const string unit = "full-linux-t4-baseline";
        string summary = Path.Combine(RendererPerfRepositoryPaths.Root, "docs", "performance", "renderer",
            "linux-vulkan-" + unit + ".md");
        using var provenance = JsonDocument.Parse(File.ReadLines(summary).Single(line => line.StartsWith('{')));
        var historicalIdentity = provenance.RootElement.GetProperty("identity")
            .Deserialize<RendererPerfRunIdentity>(RendererPerfManifest.JsonOptions)!;
        byte[] authority = ReadAuthority(unit);
        byte[] corpus = RendererPerfHistoricalControls.Read("control-corpus.json");
        byte[] definitions = RendererPerfHistoricalControls.Read("controls.json");
        var manifest = RendererPerfManifest.Parse(authority);
        if (substitute)
        {
            string changedHash = new('f', 64);
            manifest = manifest with
            {
                Controls = [.. manifest.Controls.Select(control => control.Id == 4 ? control with { WorkSha256 = changedHash } : control)]
            };
            authority = JsonSerializer.SerializeToUtf8Bytes(manifest, RendererPerfManifest.JsonOptions);
            var facts = RendererPerfManifest.ReadJson<RendererPerfControlFacts[]>(definitions, 65536);
            definitions = JsonSerializer.SerializeToUtf8Bytes(
                facts.Select(control => control.Id == 4 ? control with { WorkSha256 = changedHash } : control), RendererPerfManifest.JsonOptions);
        }

        string manifestHash = RendererPerfRecipe.Hash(authority);
        var template = RendererPerfAnalysisFixture.Report(full: true);
        var report = RendererPerfControlTimingFixture.Execute(template with
        {
            Manifest = manifest,
            Identity = historicalIdentity with { ManifestSha256 = manifestHash },
            Recipes = [.. template.Recipes.Select((recipe, i) => recipe with { Identity = manifest.Recipes[i] })],
            Controls = [.. template.Controls.Select((control, i) => control with { Control = manifest.Controls[i] })]
        });
        using var fixture = new RendererPerfCompilerPublicationFixture(report);
        Directory.CreateDirectory(fixture.Directory);
        var files = new RendererPerfPublicationFiles(fixture.Directory);
        RendererPerfReport? attempted = null;
        var writer = new RendererPerfPublicationWriter((candidate, final) =>
        {
            if (final && candidate.Publication.FinalUnitPublished) attempted = candidate;
            files.Write(candidate, final);
        }, files.RecordCompletion, directory: fixture.Directory);
        var authorization = new RendererPerfAuthorization(manifestHash, manifest.WorkloadSha, historicalIdentity.AuthorizationSha,
            manifest.WorkloadSha, 1, [$"tools/Renderer.Perf.Tests/authorized/{unit}.json"], 1,
            manifest.Execution.Leg, manifest.Execution.Runner, manifest.Execution.Workflow);
        writer.Produce("manifest.json", RendererPerfArtifactProducers.Schema("manifest.json"), authority);
        writer.Produce("authorization.json", RendererPerfArtifactProducers.Schema("authorization.json"),
            JsonSerializer.SerializeToUtf8Bytes(authorization, RendererPerfManifest.JsonOptions));
        writer.Produce("control-corpus.json", RendererPerfArtifactProducers.Schema("control-corpus.json"), corpus);
        writer.Produce("control-definitions.json", RendererPerfArtifactProducers.Schema("control-definitions.json"), definitions);

        var publication = fixture.Publish(writer);
        string reportName = unit + ".json";
        if (substitute)
        {
            files.Write(Assert.IsType<RendererPerfReport>(attempted), true);
            Assert.Throws<InvalidOperationException>(() => RendererPerfArtifactVerification.Verify(fixture.Directory, reportName));
            return;
        }

        Assert.Empty(publication.Failures);
        var verified = RendererPerfArtifactVerification.Verify(fixture.Directory, reportName);
        Assert.Equal(historicalIdentity.ManifestSha256, verified.Report.Identity.ManifestSha256);
        Assert.True(verified.Report.Assessment.ValidForPromotion);
        Assert.Contains(verified.Report.Controls.Single(control => control.Control.Id == 1).Measured,
            sample => sample.GpuFrame.Status == RendererPerfMetricStatus.BelowResolution);
        Assert.Equal(verified.Inventory.Recipes.Length, verified.Report.Compiler.Counts.UniqueRecipes);
    }

    static byte[] ReadAuthority(string unit)
    {
        using var stream = RendererPerfToolPrograms.OpenResource("controls.published-authority.zip");
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        using var blob = archive.GetEntry(unit + ".json")!.Open();
        using var bytes = new MemoryStream();
        blob.CopyTo(bytes);
        return bytes.ToArray();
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
