using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using static KhaozEngine.Tests.Gpu.TemporalActiveDxbc;
using static KhaozEngine.Tests.Gpu.TemporalVisibilityDxbc;

namespace KhaozEngine.Tests.Gpu;

internal static class TemporalActiveDxbcChains
{
    internal const string Decision = "temporalVisibilityProbe.decision";
    internal const string Slow = "temporalVisibilityProbe.decisionSlow";

    internal static bool Covers(GpuShaderProgram program) => program.Id is Decision or Slow
        || program.Variant == "checked" && program.Id is "temporal.resolve" or "temporal.accumulate" or "temporal.accumulate-display";

    internal static HashSet<Failure> Inspect(GpuShaderProgram program, string listing, string slowWitness, string? certified)
    {
        var failures = new HashSet<Failure>();
        var inputs = new TemporalDxbcCoordinateInputs(program, listing);
        var chains = Found(listing, inputs.Normalize);
        var inside = chains.Where(chain => chain.LoopDepth > 0).Select(chain => chain.Signature).ToArray();
        var outside = chains.Where(chain => chain.LoopDepth == 0).Select(chain => chain.Signature).ToArray();
        string[] expectedIndexable = certified is null ? [] : Declarations(certified).IndexableTemps;
        if (!Declarations(listing).IndexableTemps.SequenceEqual(expectedIndexable, StringComparer.Ordinal))
            failures.Add(Failure.IndexedStorage);
        bool slowOnly = program.Id == Slow;
        if (inside.Length != 2 || outside.Length != (slowOnly ? 0 : 6)) failures.Add(Failure.ChainCount);
        HeadForm[] expectedForms = slowOnly ? [HeadForm.Reassociated, HeadForm.Reassociated]
            : Found(slowWitness).Where(chain => chain.LoopDepth > 0).Select(chain => Form(chain.Signature)).Order().ToArray();
        if (chains.Any(chain => Form(chain.Signature) == HeadForm.Other)
            || inside.Length == 2 && !inside.Select(Form).Order().SequenceEqual(expectedForms))
            failures.Add(Failure.ChainForm);
        if (chains.Any(chain => chain.Signature.Contains("[precise]", StringComparison.Ordinal)))
            failures.Add(Failure.Precision);

        var witness = TemporalDxbcCapture.Program(Slow, "");
        var witnessInputs = new TemporalDxbcCoordinateInputs(witness, slowWitness);
        var slowRemainders = Found(slowWitness, witnessInputs.Normalize).Where(chain => chain.LoopDepth > 0)
            .Select(chain => CoordinateTail(chain.Signature, witness)).ToHashSet(StringComparer.Ordinal);
        if (slowRemainders.Contains(null) || slowRemainders.Count != 2
            || inside.Concat(outside).Where(chain => Form(chain) != HeadForm.Other)
                .Select(chain => CoordinateTail(chain, program)).Any(tail => tail == null || !slowRemainders.Contains(tail)))
            failures.Add(Failure.CoordinateOperands);
        if (inside.Length == 2 && !Axes(inside).SequenceEqual(['x', 'y'])
            || outside.Length == 6 && !Axes(outside).SequenceEqual(['x', 'x', 'x', 'y', 'y', 'y']))
            failures.Add(Failure.AxisBalance);
        return failures;
    }

    static IEnumerable<char> Axes(IEnumerable<string> chains) => chains.Select(chain => Jitter(chain)?[^1] ?? '?').Order();

    static (string Sizes, string Jitter, string PreviousJitter) CoordinateConstants(GpuShaderProgram program)
    {
        if (program.Id is Decision or Slow)
        {
            int slot = Register("Probe");
            return ($"cb{slot}[1]", $"cb{slot}[2]", $"cb{slot}[3]");
        }
        int resolve = Register("Resolve"), visibility = Register("VisibilityHistory");
        return ($"cb{resolve}[{UniformLane(nameof(TemporalResolveUniforms.Sizes))}]",
            $"cb{resolve}[{UniformLane(nameof(TemporalResolveUniforms.Jitter))}]", $"cb{visibility}[0]");

        int Register(string name) => program.Bindings.Single(binding => binding.Name == name).HlslRegister;
        static int UniformLane(string name) => Marshal.OffsetOf<TemporalResolveUniforms>(name).ToInt32() / 16;
    }

    static string? CoordinateTail(string chain, GpuShaderProgram program)
    {
        var (sizes, jitter, previousJitter) = CoordinateConstants(program);
        string? shift = Jitter(chain);
        if (shift is null || shift[^1] is not ('x' or 'y')) return null;
        char axis = shift[^1];
        string scale = $"{sizes}.{axis}";
        string[] tail = Remainder(chain).Split(" > ", StringSplitOptions.None);
        if (shift != $"-{jitter}.{axis}" || tail.Length != 5
            || tail[0] != $"div +{scale}"
            || tail[1] != $"add +r(previousUv.{axis})"
            || tail[2] != $"add -r(uv.{axis})"
            || tail[3] != $"add +r(div +{previousJitter}.{axis} +{scale})"
            || tail[4] != $"mad +{scale} l(-0.500000)")
            return null;
        return Remainder(chain).Replace(previousJitter, "previousJitter", StringComparison.Ordinal)
            .Replace(sizes, "sizes", StringComparison.Ordinal);
    }
}
