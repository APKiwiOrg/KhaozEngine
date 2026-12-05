using System;
using System.Text.Json;

namespace KhaozEngine.ShaderBuild;

/// <summary>The stages a manifest program compiles.</summary>
public abstract record ManifestProgramStages
{
    internal static ManifestProgramStages Read(JsonElement element)
    {
        if (element.TryGetProperty("compute", out _))
        {
            if (element.TryGetProperty("vertex", out _) || element.TryGetProperty("fragment", out _)
                || element.TryGetProperty("vertexPreciseMath", out _))
                throw new FormatException("'compute' cannot be combined with graphics stage fields.");
            return new ManifestComputeStage(ShaderManifest.RequiredIdentifier(element, "compute"),
                ShaderManifest.OptionalBoolean(element, "computePreciseMath"));
        }

        if (element.TryGetProperty("computePreciseMath", out _))
            throw new FormatException("'computePreciseMath' is only supported for compute programs.");
        var vertex = ShaderManifest.RequiredIdentifier(element, "vertex");
        var fragment = ShaderManifest.RequiredIdentifier(element, "fragment");
        bool precise = ShaderManifest.OptionalBoolean(element, "vertexPreciseMath");
        return new ManifestGraphicsStages(vertex, fragment, precise);
    }
}

/// <summary>A manifest graphics pair and its vertex arithmetic policy.</summary>
public sealed record ManifestGraphicsStages(string Vertex, string Fragment, bool VertexPreciseMath) : ManifestProgramStages;

/// <summary>A manifest compute entry and its arithmetic policy.</summary>
public sealed record ManifestComputeStage(string Compute, bool ComputePreciseMath) : ManifestProgramStages;
