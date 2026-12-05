using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.ShaderBuild;

[Flags]
internal enum FragmentInterpolation
{
    Default = 0,
    Flat = 1,
    NoPerspective = 2,
    Centroid = 4,
    Sample = 8,
}

internal sealed class FragmentCarrierSignature
{
    internal List<uint> Colors { get; } = [];
    internal Dictionary<uint, FragmentInterpolation> Inputs { get; } = [];

    internal static void RequireAgreement(BundleStage stage)
    {
        var spirv = Read(stage.EntryPoint, "SPIR-V", () => SpirvFragmentSignature.Read(stage.Spirv));
        var metal = Read(stage.EntryPoint, "Metal", () => TextShaderSignature.ReadFragment(stage.EntryPoint, stage.Msl, metal: true));
        var hlsl = Read(stage.EntryPoint, "HLSL", () => TextShaderSignature.ReadFragment(stage.EntryPoint, stage.Hlsl, metal: false));

        RequireColors(stage.EntryPoint, spirv.Colors, metal.Colors, "Metal");
        RequireColors(stage.EntryPoint, spirv.Colors, hlsl.Colors, "HLSL");
        RequireInterpolation(stage.EntryPoint, spirv.Inputs, metal.Inputs, "SPIR-V", "Metal");
        RequireInterpolation(stage.EntryPoint, spirv.Inputs, hlsl.Inputs, "SPIR-V", "HLSL");
        RequireInterpolation(stage.EntryPoint, metal.Inputs, hlsl.Inputs, "Metal", "HLSL");
    }

    private static FragmentCarrierSignature Read(string entryPoint, string target, Func<FragmentCarrierSignature> read)
    {
        try
        {
            var signature = read();
            signature.Colors.Sort();
            return signature;
        }
        catch (FormatException problem)
        {
            throw new ShaderBuildException(ShaderBuildFailure.ManifestInvalid,
                $"Could not read the emitted {target} signature of fragment entry point '{entryPoint}': {problem.Message}", innerException: problem)
            { EntryPoint = entryPoint };
        }
    }

    private static void RequireColors(string entryPoint, List<uint> spirv, List<uint> other, string target)
    {
        int commonCount = Math.Min(spirv.Count, other.Count);
        int index = 0;
        while (index < commonCount && spirv[index] == other[index])
            index++;
        if (index == spirv.Count && index == other.Count)
            return;

        uint unmatched = index == spirv.Count ? other[index]
            : index == other.Count ? spirv[index]
            : Math.Min(spirv[index], other[index]);
        throw Refusal(entryPoint, $"SV_Target{unmatched}", $"has different emitted color attachments in SPIR-V and {target}");
    }

    private static void RequireInterpolation(string entryPoint,
        Dictionary<uint, FragmentInterpolation> first, Dictionary<uint, FragmentInterpolation> second,
        string firstTarget, string secondTarget)
    {
        // A backend can remove an unread input, which then has no effective interpolation on that backend.
        foreach (var location in first.Keys.Order())
            if (second.TryGetValue(location, out var other) && first[location] != other)
                throw Refusal(entryPoint, $"TEXCOORD{location}", $"has different emitted interpolation in {firstTarget} and {secondTarget}");
    }

    private static ShaderBuildException Refusal(string entryPoint, string varying, string reason)
        => new(ShaderBuildFailure.ManifestInvalid, $"Fragment entry point '{entryPoint}' varying '{varying}' {reason}.")
        { EntryPoint = entryPoint, Varying = varying };
}
