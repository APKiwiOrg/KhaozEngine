using System;
using System.Collections.Immutable;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

internal static class RendererPerfHistoricalControls
{
    static readonly Lazy<ImmutableArray<RendererPerfControlFacts>> RecordedDefinitions = new(() =>
        RendererPerfManifest.ReadJson<ImmutableArray<RendererPerfControlFacts>>(Read("controls.json"), 65536));

    static readonly Lazy<string> RecordedCorpusDigest = new(() => RendererPerfRecipe.Hash(Read("control-corpus.json")));

    internal static bool UsesRecordedCorpus(RendererPerfReport report) => report.Sidecars.Any(sidecar =>
        sidecar.Path == "control-corpus.json" && sidecar.Sha256 == RecordedCorpusDigest.Value);

    internal static RendererPerfControlFacts Definition(int id)
    {
        var definitions = RecordedDefinitions.Value;
        if (id < 1 || id > definitions.Length) throw new ArgumentOutOfRangeException(nameof(id));
        return definitions[id - 1];
    }

    internal static RendererPerfControlFacts RecordedOrLive(RendererPerfControl control)
    {
        var historical = Definition(control.Id);
        return historical.WorkSha256 == control.WorkSha256 ? historical : RendererPerfControls.Definition(control.Id);
    }

    internal static byte[] Read(string name)
    {
        using var stream = RendererPerfToolPrograms.OpenResource("controls.glsl-emissions.zip");
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        using var entry = (archive.GetEntry(name) ?? throw new InvalidOperationException("Missing historical control payload " + name)).Open();
        using var bytes = new MemoryStream();
        entry.CopyTo(bytes);
        return bytes.ToArray();
    }
}
