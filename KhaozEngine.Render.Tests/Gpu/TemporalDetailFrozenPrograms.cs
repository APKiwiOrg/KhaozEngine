using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Tests.Gpu;

/// <summary>The fine history's programs as shipped at ee9b7037c, frozen in Fixtures/taa-fine-frozen as the exactness oracle.</summary>
internal static class TemporalDetailFrozenPrograms
{
    /// <summary>A fragment program a Fine frame compiles, by the pass it serves.</summary>
    internal enum Role { Classify, Resolve, Update, DepthStore }

    /// <summary>SHA-256 over each composed program's LF UTF-8 text at ee9b7037c. Never edit the fixtures or these pins.</summary>
    internal static readonly (Role Role, TemporalResolvePrecision Precision, string Sha256)[] Pins =
    [
        (Role.Classify, TemporalResolvePrecision.Full, "5240b7e3c6435e6b45bf685b5b438a1d0193e2e627c23059eb68ac577408c152"),
        (Role.Classify, TemporalResolvePrecision.Half, "30fd4288544d2e02d7e575f04b8afa50de4f1ebf3040da3ba0ef06eb41bc7b01"),
        (Role.Resolve, TemporalResolvePrecision.Full, "b49c1472bd599a99bf1bffee5c76c417e4d81d3e1864d30948ec65a7d7abb6aa"),
        (Role.Resolve, TemporalResolvePrecision.Half, "0724a41700a8c82b0931d7e0aa2a0b322d51b4ffa381d147110921b3164687d7"),
        (Role.Update, TemporalResolvePrecision.Full, "f00ddf16d3fd5cc40f582170cc643b68962ea95d7973fc91a2420a93587b4586"),
        (Role.Update, TemporalResolvePrecision.Half, "f00ddf16d3fd5cc40f582170cc643b68962ea95d7973fc91a2420a93587b4586"),
        (Role.DepthStore, TemporalResolvePrecision.Full, "9a6ae3c990f3c3982aa036c679fecd7a078aae2316b8c61f86f5149d7a75969e"),
        (Role.DepthStore, TemporalResolvePrecision.Half, "9a6ae3c990f3c3982aa036c679fecd7a078aae2316b8c61f86f5149d7a75969e"),
    ];

    internal static string Program(Role role, TemporalResolvePrecision precision) => role switch
    {
        Role.Classify => Composed(precision, "classify"),
        Role.Resolve => Composed(precision, "resolve"),
        Role.Update => Read("update"),
        Role.DepthStore => Read("depth-store"),
        _ => throw new ArgumentOutOfRangeException(nameof(role)),
    };

    internal static string MetalProgram(Role role, string fragment)
    {
        if (role is not (Role.Classify or Role.Resolve)) return fragment;
        string gather = Read("current-gather");
        int start = fragment.IndexOf(gather, StringComparison.Ordinal);
        if (gather.Length == 0 || start < 0 || fragment.IndexOf(gather, start + gather.Length, StringComparison.Ordinal) >= 0)
            throw new InvalidDataException("A frozen Fine fragment must contain exactly one current visibility gather block.");
        return fragment[..start] + Read("current-load") + fragment[(start + gather.Length)..];
    }

    /// <summary>The program production composes for <paramref name="role"/> today, which the frozen rewrite replaces.</summary>
    internal static string Shipped(Role role, TemporalResolvePrecision precision) => role switch
    {
        Role.Classify => ShaderSources.TemporalDetailClassifyFragment(precision),
        Role.Resolve => ShaderSources.TemporalDetailResolveFragment(precision),
        Role.Update => ShaderSources.TemporalDetailUpdateFrag,
        Role.DepthStore => ShaderSources.TemporalDepthStoreFrag,
        _ => throw new ArgumentOutOfRangeException(nameof(role)),
    };

    internal static string Sha256(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    internal static TemporalProgramResolver Resolve(TemporalResolvePrecision precision) => (role, usesVisibility) =>
    {
        Role? frozen = role switch
        {
            TemporalProgramRole.DetailClassify => Role.Classify,
            TemporalProgramRole.DetailResolve => Role.Resolve,
            TemporalProgramRole.DetailUpdate => Role.Update,
            TemporalProgramRole.DepthStore => Role.DepthStore,
            _ => null,
        };
        return frozen is { } selected
            ? new TemporalProgramChoice(TemporalFrozenOraclePrograms.Detail(selected, precision).Program, usesVisibility)
            : null;
    };

    // Production prefixes both composed fine programs with the version and the precision block alone.
    static string Composed(TemporalResolvePrecision precision, string body) => "#version 450\n"
        + Read(precision == TemporalResolvePrecision.Half ? "precision-half" : "precision-full") + Read(body);

    static string Read(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "taa-fine-frozen", name + ".glsl"));
}

/// <summary>A renderer rewrite that swaps in each frozen fine program, recording replacements and fine pass-throughs.</summary>
internal sealed class TemporalDetailFrozenRewrite(TemporalResolvePrecision precision, GpuBackendKind backend)
{
    // What a fine program is: it binds the fine store or its children, or writes the previous depth store.
    static readonly string[] FineMarks =
    [
        "uniform texture2D DetailColor;", "uniform texture2D Child0;", "uniform texture2D Child1;",
        "uniform texture2D Child2;", "uniform texture2D Child3;", "out vec4 oDepth;",
    ];

    readonly HashSet<TemporalDetailFrozenPrograms.Role> _replaced = [];
    readonly List<string> _passedThrough = [];

    internal TemporalDetailFrozenPrograms.Role[] Replaced => _replaced.Order().ToArray();

    /// <summary>Each fine program compiled unreplaced over the rewrite's life, by its marks and SHA-256.</summary>
    internal IReadOnlyList<string> FinePassedThrough => _passedThrough;

    /// <summary>Forget the passes a row recompiles, keeping the depth store a renderer compiles once.</summary>
    internal void BeginRow() => _replaced.RemoveWhere(role => role != TemporalDetailFrozenPrograms.Role.DepthStore);

    internal string Rewrite(string source)
    {
        foreach (TemporalDetailFrozenPrograms.Role role in Enum.GetValues<TemporalDetailFrozenPrograms.Role>())
        {
            if (!string.Equals(source, TemporalDetailFrozenPrograms.Shipped(role, precision), StringComparison.Ordinal)) continue;
            _replaced.Add(role);
            string frozen = TemporalDetailFrozenPrograms.Program(role, precision);
            return backend == GpuBackendKind.MetalNative ? TemporalDetailFrozenPrograms.MetalProgram(role, frozen) : frozen;
        }
        string[] marks = FineMarks.Where(mark => source.Contains(mark, StringComparison.Ordinal)).ToArray();
        if (marks.Length > 0)
            _passedThrough.Add($"{string.Join(" ", marks)} sha256 {TemporalDetailFrozenPrograms.Sha256(source)}");
        return source;
    }
}
