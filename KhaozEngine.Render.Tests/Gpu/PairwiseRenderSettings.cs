using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Gpu;

internal sealed class PairwiseRenderSettings
{
    internal const int Width = 72, Height = 48;

    sealed record Level(string Label, Action<PairwiseRenderSettings> Apply);
    readonly record struct Pair(int LeftAxis, int LeftValue, int RightAxis, int RightValue);

    static readonly bool[] Toggles = [false, true];

    static readonly Level[][] Axes =
    [
        Levels("AA", Enum.GetValues<AntiAliasingMode>(), (s, v) => s.aa = v),
        Levels("HDR", Toggles, (s, v) => s.hdr = v),
        Levels("AO", Toggles, (s, v) => s.occlusion = v),
        Levels("History", Enum.GetValues<TemporalHistoryDetail>(), (s, v) => s.history = v),
        Levels("Scale", Enum.GetValues<RenderScale>(), (s, v) => s.scale = v),
        Levels("Shadows", Enum.GetValues<ShadowMode>(), (s, v) => s.shadows = v),
        Levels("Shadow detail", Enum.GetValues<ShadowMapDetail>(), (s, v) => s.shadowDetail = v),
        Levels("Background", Enum.GetValues<BackgroundMode>(), (s, v) => s.background = v),
        Levels("Indirect light", Enum.GetValues<IndirectDiffuseMode>(), (s, v) => s.indirect = v),
        Levels("Point shadows", new PointShadowFilter?[] { null, PointShadowFilter.Hard, PointShadowFilter.Soft },
            (s, v) => s.pointShadowFilter = v),
        Levels("Bloom", Toggles, (s, v) => s.bloom = v),
        Levels("Debug view", Enum.GetValues<SceneDebugView>(), (s, v) => s.debug = v),
    ];

    internal static IReadOnlyList<PairwiseRenderSettings> Cases { get; } = BuildCases();

    AntiAliasingMode aa;
    bool hdr, occlusion, bloom;
    TemporalHistoryDetail history;
    RenderScale scale;
    ShadowMode shadows;
    ShadowMapDetail shadowDetail;
    BackgroundMode background;
    IndirectDiffuseMode indirect;
    PointShadowFilter? pointShadowFilter;
    SceneDebugView debug;

    internal string Label { get; private set; } = "";

    internal ShadowSettings MakeShadows()
    {
        var result = ShadowSettings.ForDetail(shadowDetail);
        result.Mode = shadows;
        result.PointShadows.Enabled = pointShadowFilter.HasValue;
        if (pointShadowFilter is { } filter) result.PointShadows.Filter = filter;
        result.PointShadows.FaceResolution = 64;
        result.PointShadows.MaxShadowedLights = 1;
        return result;
    }

    internal void Configure(Scene3D scene)
    {
        var post = scene.Post;
        post.Quality.AntiAliasing = aa switch
        {
            AntiAliasingMode.Fxaa => AntiAliasing.Fxaa,
            AntiAliasingMode.Msaa => AntiAliasing.Msaa(4),
            AntiAliasingMode.Ssaa => AntiAliasing.Ssaa(2f),
            AntiAliasingMode.Temporal => AntiAliasing.Temporal,
            _ => AntiAliasing.Off,
        };
        post.Hdr.Enabled = hdr;
        post.AmbientOcclusion.Enabled = occlusion;
        post.Temporal.HistoryDetail = history;
        post.Temporal.UpscaleRatio = .67f;
        post.RenderScale = scale;
        post.RenderWidth = Width / 2;
        post.RenderHeight = Height / 2;
        post.Background = background;
        post.IndirectDiffuse = indirect;
        post.Bloom.Enabled = bloom;
        post.Bloom.Threshold = .5f;
        post.Pixelated = false;
        post.Outline = false;
        scene.DebugView = debug;
    }

    static Level[] Levels<T>(string axis, IEnumerable<T> values, Action<PairwiseRenderSettings, T> apply)
        => values.Select(value => new Level($"{axis}={value?.ToString() ?? "Off"}", s => apply(s, value))).ToArray();

    static IReadOnlyList<PairwiseRenderSettings> BuildCases()
    {
        var pairs = new List<Pair>();
        for (int left = 0; left < Axes.Length; left++)
            for (int right = left + 1; right < Axes.Length; right++)
                for (int a = 0; a < Axes[left].Length; a++)
                    for (int b = 0; b < Axes[right].Length; b++)
                        pairs.Add(new(left, a, right, b));

        var uncovered = new HashSet<Pair>(pairs);
        var cases = new List<PairwiseRenderSettings>();
        while (uncovered.Count > 0)
        {
            var seed = pairs.First(uncovered.Contains);
            var values = Enumerable.Repeat(-1, Axes.Length).ToArray();
            values[seed.LeftAxis] = seed.LeftValue;
            values[seed.RightAxis] = seed.RightValue;

            for (int axis = 0; axis < Axes.Length; axis++)
                if (values[axis] < 0)
                    values[axis] = Enumerable.Range(0, Axes[axis].Length)
                        .MaxBy(candidate => Score(axis, candidate));

            var settings = new PairwiseRenderSettings();
            Level[] levels = values.Select((choice, axis) => Axes[axis][choice]).ToArray();
            foreach (var level in levels) level.Apply(settings);
            settings.Label = string.Join(", ", levels.Select(level => level.Label));
            cases.Add(settings);
            uncovered.RemoveWhere(pair => values[pair.LeftAxis] == pair.LeftValue && values[pair.RightAxis] == pair.RightValue);

            int Score(int axis, int candidate)
            {
                int score = 0;
                for (int other = 0; other < values.Length; other++)
                {
                    if (values[other] < 0) continue;
                    Pair pair = axis < other ? new(axis, candidate, other, values[other]) : new(other, values[other], axis, candidate);
                    if (uncovered.Contains(pair)) score++;
                }
                return score;
            }
        }
        return cases;
    }
}
