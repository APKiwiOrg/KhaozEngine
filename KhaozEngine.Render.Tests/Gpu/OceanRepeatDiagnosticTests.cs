using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
public sealed class OceanRepeatDiagnosticTests(ITestOutputHelper output)
{
    [GpuFact]
    [Trait("Category", "Diagnostic")]
    [Trait("Issue", "2391")]
    public void CompareOceanShots()
    {
        if (Environment.GetEnvironmentVariable("KE_OCEAN_CAPTURE") is not { Length: > 0 } directory) return;
        Assert.Equal(GpuBackendKind.MetalNative, GpuBackendSelector.Select());
        int shot = Setting("KE_OCEAN_SHOT", 3, 0, 3);
        int repeats = Setting("KE_OCEAN_REPEATS", 2, 1, 50);
        string? reference = Environment.GetEnvironmentVariable("KE_OCEAN_REFERENCE");
        bool untapped = Environment.GetEnvironmentVariable("KE_OCEAN_UNTAPPED") == "1";
        bool control = Environment.GetEnvironmentVariable("KE_METAL_TEST_PROVIDER") == "control";
        RunRenderer(directory, reference, RendererKind.Managed, shot, repeats, untapped);
        if (!control)
            RunRenderer(directory, reference, RendererKind.Native, shot, repeats, untapped);
    }

    void RunRenderer(string root, string? reference, RendererKind renderer, int shot, int repeats, bool untapped)
    {
        string name = renderer.ToString().ToLowerInvariant();
        string folder = Path.Combine(root, $"shot-{shot}", name);
        string first = Path.Combine(folder, "baseline");
        Directory.CreateDirectory(folder);
        using var log = new StreamWriter(Path.Combine(folder, "stages.tsv"));
        log.WriteLine($"process {Environment.ProcessId}\trenderer {renderer}\tshot {shot}\trepeats {repeats}\tstarted {DateTimeOffset.UtcNow:O}");
        log.WriteLine("comparison\tstage\tresult");
        SkinnedFixturePreview.Shot? control = untapped ? Draw(renderer, shot, null) : null;
        IReadOnlyList<OceanRepeatStage> baseline = [];
        bool saved = false;
        int divergences = 0;
        for (int repeat = 0; repeat < repeats; repeat++)
        {
            var capture = new OceanRepeatCapture(hasOcean: shot != 1);
            var frame = Draw(renderer, shot, capture);
            Assert.Equal("metal-native", frame.Backend);
            Assert.Equal(frame.Digest, capture.Digests[^1]);
            var stages = capture.Stages;
            Assert.Contains(stages, stage => stage.Name == "hardware-depth");
            log.WriteLine($"{repeat}\tpacket-digests\t{string.Join(",", capture.Digests.Select(digest => $"{digest:X16}"))}");
            if (repeat == 0)
            {
                log.WriteLine($"baseline\tadapter\t{capture.Adapter}");
                baseline = stages;
                Save(first, baseline);
                if (control is { } withoutTaps)
                {
                    var final = stages[^1];
                    var without = final with { Bytes = withoutTaps.Pixels };
                    Compare([without], [final], "untapped vs tapped", log, Path.Combine(folder, "tap-control"), true);
                    log.WriteLine($"untapped\tpacket-digest\t{withoutTaps.Digest:X16}");
                }
                if (reference is not null)
                {
                    string from = Path.Combine(reference, $"shot-{shot}", name, "baseline");
                    var prior = baseline.Select(stage => stage.Load(from)).ToArray();
                    Compare(prior, baseline, "different process", log, Path.Combine(folder, "process-difference"), true);
                }
            }
            else if (Compare(baseline, stages, $"repeat {repeat}", log, Path.Combine(folder, "repeat-difference"), !saved))
            {
                divergences++;
                saved = true;
            }
            log.Flush();
        }
        log.WriteLine($"completed\t{repeats}\t{divergences} self-divergent repeats\t{DateTimeOffset.UtcNow:O}");
        output.WriteLine($"{renderer}, shot {shot}: completed {repeats}, with {divergences} self-divergent repeats.");
    }

    static SkinnedFixturePreview.Shot Draw(RendererKind renderer, int shot, OceanRepeatCapture? capture)
    {
        Assert.Null(OceanSnapshotDiagnostics.Current);
        OceanSnapshotDiagnostics.Current = capture;
        try
        {
            return Assert.Single(SkinnedFixturePreview.Trace(renderer, () =>
                PerPlaneWaterLookGpuTests.Render(PerPlaneWaterLookGpuTests.W, PerPlaneWaterLookGpuTests.H,
                    shot == 3 ? PerPlaneWaterLookGpuTests.StillLake() : null,
                    water: shot != 1, only: shot == 0 ? 0 : shot == 2 ? 1 : -1)));
        }
        finally { OceanSnapshotDiagnostics.Current = null; }
    }

    static bool Compare(IReadOnlyList<OceanRepeatStage> baseline, IReadOnlyList<OceanRepeatStage> current,
        string comparison, StreamWriter log, string folder, bool save)
    {
        Assert.Equal(baseline.Count, current.Count);
        var differences = new OceanRepeatStage.Difference[current.Count];
        string? first = null;
        for (int i = 0; i < current.Count; i++)
        {
            differences[i] = baseline[i].Compare(current[i]);
            log.WriteLine($"{comparison}\t{current[i].Name}\t{differences[i]}");
            if (differences[i].Texels != 0) first ??= current[i].Name;
        }
        if (first is null) return false;
        log.WriteLine($"{comparison}\tfirst-difference\t{first}");
        if (save)
        {
            Save(Path.Combine(folder, "before"), baseline);
            Save(Path.Combine(folder, "after"), current);
            for (int i = 0; i < current.Count; i++)
                baseline[i].WriteDifference(folder, current[i], differences[i]);
        }
        return true;
    }

    static void Save(string path, IReadOnlyList<OceanRepeatStage> stages)
    {
        Directory.CreateDirectory(path);
        foreach (var stage in stages) stage.Write(path);
    }

    static int Setting(string key, int fallback, int minimum, int maximum)
    {
        if (Environment.GetEnvironmentVariable(key) is not { } value) return fallback;
        int result = int.Parse(value, CultureInfo.InvariantCulture);
        Assert.InRange(result, minimum, maximum);
        return result;
    }
}
