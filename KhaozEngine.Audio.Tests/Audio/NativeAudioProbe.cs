using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using KhaozEngine.Audio;
using KhaozEngine.Diagnostics;
using KhaozEngine.Tests.Native;
using Silk.NET.OpenAL;
using Xunit;
using AudioTestFiles = KhaozEngine.Tests.NativePcmDecoderTests.AudioTestFiles;

namespace KhaozEngine.Tests.Audio;

internal sealed unsafe class NativeAudioProbe : IDisposable
{
    private const string Provider = "KE_AUDIO_PROVIDER";
    private const string NoDevice = "KE_AUDIO_FIXTURE_NO_DEVICE";
    private const int Block = 256;
    private const int Unavailable = 1;
    private const int Replacement = 4;
    private readonly nint _library;

    private NativeAudioProbe()
    {
        string file = NativeTestProcess.LibraryFile("khaoz_native");
        string path = Path.Combine(AppContext.BaseDirectory, "runtimes", RuntimeInformation.RuntimeIdentifier, "native", file);
        _library = NativeLibrary.Load(path);
    }

    internal static Task<string> Run(string scenario, string? provider = "native")
    {
        bool badAbi = scenario == "abi";
        string fixture = NativeTestProcess.LibraryFile(badAbi ? "khaoz_native_stale_abi_fixture" : "khaoz_native_audio_fixture");
        return NativeTestProcess.Run(typeof(NativeAudioProbe).Assembly, new Dictionary<string, string?>
        {
            [Provider] = provider,
            [NoDevice] = scenario == "missing" ? "1" : null,
            ["ALSOFT_DRIVERS"] = "null",
        }, Path.Combine(AppContext.BaseDirectory, "AudioTestAssets", fixture), scenario);
    }

    public static int Main(string[] args)
    {
        if (args.Length != 1) return 2;
        string rid = RuntimeInformation.RuntimeIdentifier;
        bool expectNative = Environment.GetEnvironmentVariable(Provider) switch
        {
            "native" => true,
            "openal" => false,
            _ => AudioBackendSelection.UsesNativeByDefault(rid),
        };
        if (args[0] == "abi")
        {
            if (!expectNative)
            {
                using var openal = new AudioSystem();
                AssertOpenAlContext(active: true);
                return 0;
            }
            var failure = Assert.Throws<NativeAudioException>(() => new AudioSystem());
            Assert.Equal(NativeAudioFailureReason.AbiMismatch, failure.Reason);
            Assert.Equal(rid, failure.RuntimeIdentifier);
            Assert.Equal(5u, failure.ExpectedAbi);
            Assert.Equal(4u, failure.ActualAbi);
            return 0;
        }
        if (args[0] == "frozen")
        {
            CheckFrozenProvider(expectNative);
            return 0;
        }

        using var fixture = new NativeAudioProbe();
        using var files = new AudioTestFiles(prefix: "");
        switch (args[0])
        {
            case "priority": fixture.Priority(files); break;
            case "capacity": fixture.Capacity(files); break;
            case "release": fixture.Release(files); break;
            case "restart": fixture.Restart(files); break;
            case "same-backend": fixture.SameBackendRecovery(); break;
            case "gain": fixture.BusGain(files); break;
            case "prime": Prime(files); break;
            case "missing": MissingDevice(files, expectNative); break;
            case "thread": OwnerThread(files); break;
            default: return 2;
        }
        return 0;
    }

    private static void CheckFrozenProvider(bool expectNative)
    {
        using var injected = new AudioSystem(new FakeMusicBackend());
        Environment.SetEnvironmentVariable(Provider, expectNative ? "openal" : "native");
        using var files = new AudioTestFiles(prefix: "");
        WriteWave(files, "shot.wav", _ => 4096);
        using var stock = Create(files, ["shot"]);
        AssertOpenAlContext(active: !expectNative);
        if (expectNative)
        {
            using var fixture = new NativeAudioProbe();
            stock.PlaySfx("shot");
            Assert.Equal(0.125f, fixture.Step()[0]);
        }
    }

    private static void AssertOpenAlContext(bool active)
    {
        using var alc = ALContext.GetApi(soft: true);
        Assert.Equal(active, alc.GetCurrentContext() != null);
    }

    private void Priority(AudioTestFiles files)
    {
        WriteWave(files, "shot.wav", _ => 256);
        using var audio = Create(files, ["shot"]);
        for (int i = 0; i < 16; ++i)
            audio.PlaySfx("shot", i is 2 or 5 ? SfxPriority.Low : SfxPriority.High, volume: i == 5 ? 0.5f : 1f);
        Assert.Equal(15.5f / 128, Step()[0]);
        audio.PlaySfx("shot", SfxPriority.Low, volume: 0.25f);
        Assert.Equal(14.75f / 128, Step()[0]);
        audio.PlaySfx("shot", SfxPriority.Low, volume: 0.125f);
        Assert.Equal(14.375f / 128, Step()[0]);
        audio.StopAllSfx();
        Assert.Equal(0f, Step()[0]);
    }

    private void Capacity(AudioTestFiles files)
    {
        WriteWave(files, "wind.wav", _ => 2048);
        using var audio = Create(files, ["wind"]);
        var handles = new SfxLoopHandle[audio.LoopCapacity];
        Assert.Equal(4, handles.Length);
        for (int i = 0; i < handles.Length; ++i)
        {
            var started = audio.TryPlayLoop(new("wind"));
            Assert.Equal(SfxLoopStartStatus.Started, started.Status);
            handles[i] = started.Handle;
        }
        Assert.Equal(SfxLoopStartStatus.Capacity, audio.TryPlayLoop(new("wind")).Status);
        for (int i = 0; i < 17; ++i) audio.PlaySfx("wind");
        Assert.All(handles, handle => Assert.True(audio.IsLoopActive(handle)));
        Assert.True(audio.StopLoop(handles[0]));
        var next = audio.TryPlayLoop(new("wind"));
        Assert.Equal(SfxLoopStartStatus.Started, next.Status);
        Assert.NotEqual(handles[0], next.Handle);
        Assert.False(audio.IsLoopActive(handles[0]));
    }

    private void Release(AudioTestFiles files)
    {
        WriteWave(files, "wind.wav", _ => 2048);
        using var audio = Create(files, ["wind"]);
        var loop = audio.TryPlayLoop(new("wind")).Handle;
        Assert.True(audio.IsLoopActive(loop));
        Output(Unavailable);
        for (int i = 0; i < 4; ++i) Step(0);
        Detach(false);
        Assert.False(audio.StopLoop(loop));
        Assert.False(audio.UnregisterSfx("wind"));
        Assert.True(audio.IsLoopActive(loop));
        Detach(true);
        Assert.True(audio.UnregisterSfx("wind"));
        Assert.False(audio.IsLoopActive(loop));
        Assert.Equal(SfxLoopStartStatus.NotLoaded, audio.TryPlayLoop(new("wind")).Status);
    }

    private void Restart(AudioTestFiles files)
    {
        WriteWave(files, "music.wav", i => (short)(i * 8));
        WriteWave(files, "wind.wav", _ => 4096);
        var logger = new AudioLoopLogger();
        using var audio = Create(files, ["wind"], ["music"], logger);
        audio.PlayTrack("music");
        Assert.Equal("music", audio.CurrentTrack);
        var loop = audio.TryPlayLoop(new("wind", Volume: 0.5f)).Handle;
        Assert.Equal(0.0625f, Step(1)[0]);
        Output(Unavailable);
        Assert.True(audio.IsLoopActive(loop));
        Assert.True(audio.SetLoopVolume(loop, 0.25f));
        Output(Replacement);
        Assert.Equal("music", audio.CurrentTrack);
        Assert.True(audio.IsLoopActive(loop));
        Assert.Equal(0.0625f + 1f / 4096, Step()[0]);
        Assert.Equal(0.03125f + 257f / 4096, Step()[0]);
        Console.WriteLine($"{RuntimeInformation.RuntimeIdentifier} modeled output. {string.Join(" ", logger.Entries.Select(entry => entry.Message))}");
    }

    private void SameBackendRecovery()
    {
        var logger = new AudioLoopLogger();
        using var audio = new AudioSystem(logger: logger);
        uint backend = OperatingSystem.IsWindows() ? 2u : OperatingSystem.IsMacOS() ? 3u : 4u;
        int InfoReports() => logger.Entries.Count(entry => entry.Level == LogLevel.Info);
        int initial = InfoReports();
        Assert.True(initial > 0);
        Output(backend);
        audio.Update();
        Assert.Equal(initial + 1, InfoReports());
        audio.Update();
        Assert.Equal(initial + 1, InfoReports());
    }

    private void BusGain(AudioTestFiles files)
    {
        WriteWave(files, "wind.wav", _ => 4096);
        File.WriteAllText(files.PathFor("wind.ogg"), "Invalid fallback.");
        using var audio = Create(files, ["wind"]);
        audio.DefineBus("weather");
        var loop = audio.TryPlayLoop(new("wind", Bus: "weather")).Handle;
        Assert.True(audio.IsLoopActive(loop));
        Assert.Equal(0.125f, Step()[0]);
        audio.SetBusVolume("weather", 0.25f);
        audio.Update();
        Assert.Equal(0.03125f, Step()[0]);
    }

    private static void Prime(AudioTestFiles files)
    {
        WriteWave(files, "mūsic.wav", _ => 4096);
        using (var playable = Create(files, [], ["mūsic"]))
        {
            playable.PlayTrack("mūsic");
            Assert.Equal("mūsic", playable.CurrentTrack);
        }
        File.WriteAllText(files.PathFor("mūsic.ogg"), "Invalid preferred track.");
        using (var unusable = Create(files, [], ["mūsic"]))
        {
            unusable.PlayTrack("mūsic");
            Assert.Null(unusable.CurrentTrack);
        }
        WriteWave(files, "empty.wav", _ => 0, frames: 0);
        using var empty = Create(files, [], ["empty"]);
        empty.PlayTrack("empty");
        Assert.Null(empty.CurrentTrack);
    }

    private static void MissingDevice(AudioTestFiles files, bool expectNative)
    {
        WriteWave(files, "music.wav", _ => 4096);
        var logger = new AudioLoopLogger();
        using var audio = Create(files, [], ["music"], logger);
        audio.PlayTrack("music");
        AssertOpenAlContext(active: !expectNative);
        if (!expectNative)
        {
            Assert.Equal("music", audio.CurrentTrack);
            Assert.Empty(logger.Warnings.OfType<NativeAudioException>());
            return;
        }
        Assert.Null(audio.CurrentTrack);
        var refusal = Assert.Single(logger.Warnings.OfType<NativeAudioException>());
        Assert.Equal(NativeAudioFailureReason.DeviceUnavailable, refusal.Reason);
        Assert.Equal(RuntimeInformation.RuntimeIdentifier, refusal.RuntimeIdentifier);
        Assert.Equal(5u, refusal.ExpectedAbi);
        Assert.Equal(5u, refusal.ActualAbi);
        Console.WriteLine($"{refusal.RuntimeIdentifier} modeled unavailable output selected silent audio.");
    }

    private static void OwnerThread(AudioTestFiles files)
    {
        WriteWave(files, "wind.wav", _ => 2048);
        using var audio = Create(files, ["wind"]);
        AudioSystemThreadAffinityTests.AssertThrowsOffThread(nameof(AudioSystem.TryPlayLoop),
            () => audio.TryPlayLoop(new("wind")));
        Assert.Equal(SfxLoopStartStatus.Started, audio.TryPlayLoop(new("wind")).Status);
    }

    private static AudioSystem Create(AudioTestFiles files, string[] effects, string[]? tracks = null, ILogger? logger = null)
    {
        var audio = new AudioSystem(tracks, logger) { MasterVolume = 1, MusicVolume = 1, SfxVolume = 1 };
        try
        {
            audio.RegisterSfxes(effects);
            audio.LoadContent(Path.GetDirectoryName(files.PathFor("unused"))!);
            return audio;
        }
        catch
        {
            audio.Dispose();
            throw;
        }
    }

    private static void WriteWave(AudioTestFiles files, string name, Func<int, short> sample, int frames = 2048)
    {
        short[] pcm = new short[frames * 2];
        for (int i = 0; i < frames; ++i)
            pcm[i * 2] = pcm[i * 2 + 1] = sample(i);
        File.WriteAllBytes(files.PathFor(name), WavDecoderTests.BuildWavWithLeadingChunk(
            "LIST", [1, 2, 3, 4, 5], 2, 48000, pcm));
    }

    private float[] Step(int frames = Block)
    {
        float[] pcm = new float[Math.Max(1, frames) * 2];
        var render = (delegate* unmanaged[Cdecl]<float*, uint, uint>)NativeLibrary.GetExport(_library, "khaoz_audio_fixture_step");
        fixed (float* samples = pcm)
            Assert.Equal(1u, render(samples, (uint)frames));
        return pcm;
    }

    private void Output(uint backend)
        => ((delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(_library, "khaoz_audio_fixture_output"))(backend);

    private void Detach(bool allowed)
        => ((delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(_library, "khaoz_audio_fixture_detach"))(allowed ? 1u : 0u);

    public void Dispose() => NativeLibrary.Free(_library);
}
